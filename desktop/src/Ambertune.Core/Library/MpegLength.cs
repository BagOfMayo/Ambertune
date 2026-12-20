namespace Ambertune.Core.Library;

/// <summary>
/// The real length of an MP3 (MPEG audio) file. Neither TagLib nor Windows' decoder can be trusted with it: TagLib reads
/// a "Xing" header but not an "Info" one (which FFmpeg and LAME also write), and otherwise works the length out from the
/// first frame's bitrate, minutes off for a variable-bitrate file (the header frame itself is often 64 kbps); Windows'
/// decoder estimates from the bitrate too (seconds off). Here the frame count in a Xing, Info or VBRI header is used when
/// it fits the file, and otherwise a variable-bitrate file's frames are counted, which reads the whole file. A
/// constant-bitrate file without a header is left to the others (its first frame tells its length).
/// </summary>
internal static class MpegLength
{
    // Frames looked at to tell constant from variable bitrate when there's no header: at the start, and a few at each
    // of several places through the file.
    private const int FramesToSample = 100;
    private const int SamplePlaces = 8;
    private const int FramesPerPlace = 10;

    // How far past a damaged spot the next frame is looked for.
    private const int ResyncLimit = 64 * 1024;

    private static readonly int[] Mpeg1Layer1 = [0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448];
    private static readonly int[] Mpeg1Layer2 = [0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384];
    private static readonly int[] Mpeg1Layer3 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] Mpeg2Layer1 = [0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256];
    private static readonly int[] Mpeg2Layer23 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];

    /// <summary>
    /// An MP3's length from its header, or counted; null for a constant-bitrate file without a header (TagLib's length
    /// is right then) or a file that isn't MPEG audio. The file is only read, shared for writing and deleting.
    /// </summary>
    public static TimeSpan? CheckFile(string path)
    {
        using var stream = Open(path);
        var (start, end) = AudioHash.MpegRegion(stream);
        return Check(stream, start, end);
    }

    /// <summary>The length of an MP3 file counted frame by frame; null when it isn't MPEG audio.</summary>
    public static TimeSpan? MeasureFile(string path)
    {
        using var stream = Open(path);
        var (start, end) = AudioHash.MpegRegion(stream);
        var reader = new FrameReader(stream, start, end);
        return reader.First() is { } first ? Count(reader, first) : null;
    }

    /// <summary>
    /// Where each frame of an MP3 file starts, the Xing/Info/VBRI frame left out (it holds no sound), so the player
    /// can start decoding at an exact time; Windows' decoder jumps by an estimate (seconds off). Null when it isn't
    /// MPEG audio. Reads the whole file.
    /// </summary>
    public static Frames? IndexFile(string path)
    {
        using var stream = Open(path);
        var (start, end) = AudioHash.MpegRegion(stream);
        var reader = new FrameReader(stream, start, end);
        if (reader.First() is not { } first)
        {
            return null;
        }

        var positions = new List<long>();
        if (reader.VbrHeader(first) is null)
        {
            positions.Add(first.Position);
        }

        var frame = first;
        while (reader.Next(frame) is { } next)
        {
            positions.Add(next.Position);
            frame = next;
        }

        return positions.Count == 0 ? null : new Frames([.. positions], first.Samples, first.SampleRate, end);
    }

    /// <summary>
    /// Between <paramref name="start"/> and <paramref name="end"/> (the audio, without tags): the length a header gives
    /// when it fits the file, else the counted length of a variable-bitrate file; null for a constant bitrate.
    /// </summary>
    internal static TimeSpan? Check(Stream stream, long start, long end)
    {
        var reader = new FrameReader(stream, start, end);
        if (reader.First() is not { } first)
        {
            return null;
        }

        if (reader.VbrHeader(first) is { Frames: > 0 } header)
        {
            // Trusted when the bytes it counts match the file (a cut or joined file keeps the old header). Its frame
            // count leaves out the header frame.
            var audio = end - first.Position;
            return header.Bytes <= 0 || Math.Abs(header.Bytes - audio) <= audio / 20
                ? TimeSpan.FromSeconds((double)header.Frames * first.Samples / first.SampleRate)
                : Count(reader, first);
        }

        // No header: one bitrate throughout means the first frame tells the length. A variable-bitrate file often
        // starts with seconds of silence at one low bitrate, so the frames are looked at in several places.
        if (Varies(reader, first, first, FramesToSample))
        {
            return Count(reader, first);
        }

        for (var part = 1; part < SamplePlaces; part++)
        {
            var place = first.Position + (end - first.Position) * part / SamplePlaces;
            if (reader.FrameNear(place, first.Kind) is { } frame && Varies(reader, first, frame, FramesPerPlace))
            {
                return Count(reader, first);
            }
        }

        return null;
    }

    // Whether this frame or the next ones have another bitrate than the first frame.
    private static bool Varies(FrameReader reader, Frame first, Frame from, int frames)
    {
        var frame = from;
        for (var i = 0; i <= frames; i++)
        {
            if (frame.Bitrate != first.Bitrate)
            {
                return true;
            }

            if (reader.Next(frame) is not { } next)
            {
                return false;
            }

            frame = next;
        }

        return false;
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    // Every frame's samples, leaving out a Xing/Info/VBRI frame (it holds no sound).
    private static TimeSpan? Count(FrameReader reader, Frame first)
    {
        long samples = reader.VbrHeader(first) is null ? first.Samples : 0;
        long frames = 1;
        var frame = first;
        while (reader.Next(frame) is { } next)
        {
            samples += next.Samples;
            frames++;
            frame = next;
        }

        return frames < 2 && samples == 0 ? null : TimeSpan.FromSeconds((double)samples / first.SampleRate);
    }

    /// <summary>
    /// The frames of a file with sound: where each starts (frame n begins n × <paramref name="SamplesPerFrame"/>
    /// samples into the song) and where the audio ends.
    /// </summary>
    internal sealed record Frames(long[] Positions, int SamplesPerFrame, int SampleRate, long End);

    /// <summary>One MPEG audio frame: where it starts, how long it is and what it holds.</summary>
    internal readonly record struct Frame(long Position, int Length, int Samples, int SampleRate, int Bitrate, uint Header)
    {
        // The parts every frame of a stream shares: version, layer and sample rate.
        public uint Kind => Header & 0xFFFE0C00;

        public bool IsMpeg1 => (Header >> 19 & 3) == 3;

        public bool IsMono => (Header >> 6 & 3) == 3;
    }

    /// <summary>Reads frame headers through a window of the file, moving forward.</summary>
    private sealed class FrameReader(Stream stream, long start, long end)
    {
        private readonly byte[] _buffer = new byte[1 << 17];
        private long _bufferStart = -1;
        private int _bufferLength;

        // The first frame: the first header followed by another of the same kind where it says (so a stray 0xFF in
        // leftover bytes isn't taken for one).
        public Frame? First()
        {
            for (var position = start; position + 4 <= end && position - start <= ResyncLimit; position++)
            {
                if (Parse(position) is { } frame && (frame.Position + frame.Length >= end || Parse(frame.Position + frame.Length) is { } next && next.Kind == frame.Kind))
                {
                    return frame;
                }
            }

            return null;
        }

        // A frame of this kind at or after a place in the file (with another of the kind where it says the next one is).
        public Frame? FrameNear(long position, uint kind)
        {
            for (var at = position; at + 4 <= end && at - position <= ResyncLimit; at++)
            {
                if (Parse(at) is { } frame && frame.Kind == kind
                    && (frame.Position + frame.Length >= end || Parse(frame.Position + frame.Length) is { } next && next.Kind == kind))
                {
                    return frame;
                }
            }

            return null;
        }

        // The frame after this one; past a damaged spot, the next one of the same kind.
        public Frame? Next(Frame frame)
        {
            var position = frame.Position + frame.Length;
            for (var limit = position + ResyncLimit; position + 4 <= end && position <= limit; position++)
            {
                if (Parse(position) is { } next && next.Kind == frame.Kind)
                {
                    return next;
                }
            }

            return null;
        }

        // A Xing or Info header (LAME and most encoders) or a VBRI header (Fraunhofer) in the first frame.
        public (long Frames, long Bytes)? VbrHeader(Frame first)
        {
            var sideInfo = first.IsMpeg1 ? (first.IsMono ? 17 : 32) : (first.IsMono ? 9 : 17);
            var xing = first.Position + 4 + sideInfo;
            var tag = Bytes(xing, 16);
            if (tag.Length == 16 && (Is(tag, "Xing") || Is(tag, "Info")))
            {
                var flags = BigEndian(tag, 4);
                var offset = 8;
                long frames = 0, bytes = 0;
                if ((flags & 1) != 0)
                {
                    frames = BigEndian(tag, offset);
                    offset += 4;
                }

                if ((flags & 2) != 0)
                {
                    bytes = BigEndian(tag, offset);
                }

                return (frames, bytes);
            }

            var vbri = Bytes(first.Position + 36, 18);
            return vbri.Length == 18 && Is(vbri, "VBRI") ? (BigEndian(vbri, 14), BigEndian(vbri, 10)) : null;
        }

        private Frame? Parse(long position)
        {
            var bytes = Bytes(position, 4);
            if (bytes.Length < 4)
            {
                return null;
            }

            var header = (uint)(bytes[0] << 24 | bytes[1] << 16 | bytes[2] << 8 | bytes[3]);
            if ((header & 0xFFE00000) != 0xFFE00000)
            {
                return null;
            }

            var version = (int)(header >> 19 & 3); // 0: MPEG 2.5, 2: MPEG 2, 3: MPEG 1
            var layer = (int)(header >> 17 & 3); // 1: layer III, 2: layer II, 3: layer I
            var bitrateIndex = (int)(header >> 12 & 15);
            var rateIndex = (int)(header >> 10 & 3);
            if (version == 1 || layer == 0 || bitrateIndex is 0 or 15 || rateIndex == 3)
            {
                return null; // reserved values, or "free" bitrate (no length to go by)
            }

            var rate = new[] { 44100, 48000, 32000 }[rateIndex] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
            var kbps = (version == 3 ? layer switch { 3 => Mpeg1Layer1, 2 => Mpeg1Layer2, _ => Mpeg1Layer3 }
                : layer == 3 ? Mpeg2Layer1 : Mpeg2Layer23)[bitrateIndex];
            var padding = (int)(header >> 9 & 1);
            var samples = layer == 3 ? 384 : layer == 1 && version != 3 ? 576 : 1152;
            var length = layer == 3 ? (12 * kbps * 1000 / rate + padding) * 4 : samples / 8 * kbps * 1000 / rate + padding;
            return new Frame(position, length, samples, rate, kbps, header);
        }

        private ReadOnlySpan<byte> Bytes(long position, int count)
        {
            if (position < start || position + count > end)
            {
                count = (int)Math.Max(0, Math.Min(count, end - position));
                if (count == 0 || position < start)
                {
                    return [];
                }
            }

            if (_bufferStart < 0 || position < _bufferStart || position + count > _bufferStart + _bufferLength)
            {
                stream.Position = position;
                _bufferStart = position;
                _bufferLength = 0;
                int read;
                while (_bufferLength < _buffer.Length && (read = stream.Read(_buffer, _bufferLength, _buffer.Length - _bufferLength)) > 0)
                {
                    _bufferLength += read;
                }
            }

            var offset = (int)(position - _bufferStart);
            return _buffer.AsSpan(offset, Math.Min(count, _bufferLength - offset));
        }

        private static bool Is(ReadOnlySpan<byte> bytes, string ascii) =>
            bytes[0] == ascii[0] && bytes[1] == ascii[1] && bytes[2] == ascii[2] && bytes[3] == ascii[3];

        private static long BigEndian(ReadOnlySpan<byte> bytes, int offset) =>
            (long)bytes[offset] << 24 | (long)bytes[offset + 1] << 16 | (long)bytes[offset + 2] << 8 | bytes[offset + 3];
    }
}
