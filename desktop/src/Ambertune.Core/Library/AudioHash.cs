using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ambertune.Core.Library;

/// <summary>
/// A fingerprint of a song file's sound: SHA-256 of its audio data only, leaving out the tags (title, artist, cover...),
/// so editing them doesn't change it, while another recording or encoding does. It's how another device can tell it
/// already has a song (sending between the PC and the phone skips those), whatever the file is called there.
/// </summary>
/// <remarks>
/// The bytes hashed, by container (recognised from the file's content, not its extension):
/// <list type="bullet">
/// <item>MP3 and ADTS AAC: everything between the ID3v2 tags at the start (and any zero bytes around them) and the
/// ID3v1, APEv2, Lyrics3v2 and appended ID3v2 tags at the end;</item>
/// <item>FLAC: the audio frames after the metadata blocks (ID3 tags around the stream are left out as for MP3);</item>
/// <item>WAV: the body of the "data" chunk; AIFF: the body of the "SSND" chunk;</item>
/// <item>MP4 (.m4a): the bodies of the "mdat" boxes, in file order;</item>
/// <item>WMA (ASF): the Data Object after its 24-byte object header.</item>
/// </list>
/// A file whose layout isn't recognised, or that has no audio bytes, is hashed whole. The result is lowercase hex.
/// Another app (the phone app) must follow exactly these rules; when they change, <see cref="Version"/> goes up and
/// stored fingerprints are worked out again.
/// </remarks>
public static class AudioHash
{
    /// <summary>The version of the rules above, stored with the library.</summary>
    public const int Version = 1;

    private static readonly byte[] AsfHeaderObject =
        [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C];

    private static readonly byte[] AsfDataObject =
        [0x36, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C];

    /// <summary>The fingerprint of a file. The file is only read, shared for writing and deleting.</summary>
    /// <exception cref="IOException">The file can't be read, or got shorter while it was read.</exception>
    public static string Compute(string path, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1 << 16, FileOptions.SequentialScan);
        return Compute(stream, cancellationToken);
    }

    /// <summary>The fingerprint of a whole file's content (a seekable stream).</summary>
    public static string Compute(Stream stream, CancellationToken cancellationToken = default)
    {
        var regions = AudioRegions(stream);
        if (regions is null || regions.Sum(r => r.Length) == 0)
        {
            regions = [(0, stream.Length)];
        }

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        foreach (var (start, length) in regions)
        {
            stream.Position = start;
            var left = length;
            while (left > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (read <= 0)
                {
                    throw new EndOfStreamException("The file got shorter while it was read.");
                }

                sha.AppendData(buffer, 0, read);
                left -= read;
            }
        }

        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    /// <summary>For MPEG audio (MP3): where its frames are, between the tags at the start and those at the end.</summary>
    internal static (long Start, long End) MpegRegion(Stream stream)
    {
        var start = SkipLeadingTags(stream, stream.Length);
        return (start, TrailingTagsStart(stream, start, stream.Length));
    }

    /// <summary>Where the sound is: (start, length) ranges in file order; null when the layout isn't recognised.</summary>
    internal static List<(long Start, long Length)>? AudioRegions(Stream stream)
    {
        var end = stream.Length;
        var head = ReadAt(stream, 0, 16);
        if (Is(head, 0, "RIFF") && Is(head, 8, "WAVE"))
        {
            return Chunk(stream, 12, end, bigEndian: false, "data");
        }

        if (Is(head, 0, "FORM") && (Is(head, 8, "AIFF") || Is(head, 8, "AIFC")))
        {
            return Chunk(stream, 12, end, bigEndian: true, "SSND");
        }

        if (Is(head, 4, "ftyp"))
        {
            return Mp4(stream, end);
        }

        if (head.AsSpan().SequenceEqual(AsfHeaderObject))
        {
            return Asf(stream, end);
        }

        var start = SkipLeadingTags(stream, end);
        end = TrailingTagsStart(stream, start, end);
        if (Is(ReadAt(stream, start, 4), 0, "fLaC"))
        {
            return Flac(stream, start + 4, end);
        }

        return end > start ? [(start, end - start)] : null;
    }

    // RIFF (little-endian sizes) and AIFF (big-endian) files: a list of chunks, each padded to an even length.
    private static List<(long, long)>? Chunk(Stream stream, long position, long end, bool bigEndian, string wanted)
    {
        while (position + 8 <= end)
        {
            var header = ReadAt(stream, position, 8);
            long size = bigEndian
                ? BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4))
                : BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
            var body = position + 8;
            if (Is(header, 0, wanted))
            {
                return [(body, Math.Min(size, end - body))]; // a stream that was never finished may claim more
            }

            position = body + size + (size & 1);
        }

        return null;
    }

    // MP4: boxes of [32-bit size][type], where size 1 means a 64-bit size follows and 0 means "to the end of the file".
    private static List<(long, long)>? Mp4(Stream stream, long end)
    {
        var regions = new List<(long, long)>();
        long position = 0;
        while (position + 8 <= end)
        {
            var header = ReadAt(stream, position, 16);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var headerSize = 8;
            if (size == 1)
            {
                if (header.Length < 16)
                {
                    return null;
                }

                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (size < headerSize)
            {
                return null;
            }

            var boxEnd = size > end - position ? end : position + size;
            if (Is(header, 4, "mdat"))
            {
                regions.Add((position + headerSize, boxEnd - position - headerSize));
            }

            position = boxEnd;
        }

        return regions.Count > 0 ? regions : null;
    }

    // ASF (WMA): top-level objects of [16-byte GUID][64-bit little-endian size].
    private static List<(long, long)>? Asf(Stream stream, long end)
    {
        long position = 0;
        while (position + 24 <= end)
        {
            var header = ReadAt(stream, position, 24);
            var size = (long)BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(16));
            var objectEnd = size < 24 || size > end - position ? end : position + size;
            if (header.AsSpan(0, 16).SequenceEqual(AsfDataObject))
            {
                return [(position + 24, objectEnd - position - 24)];
            }

            if (size < 24)
            {
                return null;
            }

            position = objectEnd;
        }

        return null;
    }

    // FLAC: metadata blocks of [last flag + type][24-bit size], then the audio frames.
    private static List<(long, long)>? Flac(Stream stream, long position, long end)
    {
        while (true)
        {
            var header = ReadAt(stream, position, 4);
            if (header.Length < 4)
            {
                return null;
            }

            position += 4 + ((header[1] << 16) | (header[2] << 8) | header[3]);
            if (position > end)
            {
                return null;
            }

            if ((header[0] & 0x80) != 0)
            {
                return [(position, end - position)];
            }
        }
    }

    // ID3v2 tags at the start, and zero bytes before, between or after them (a tag editor may take those into a tag's
    // padding, or leave padding behind).
    private static long SkipLeadingTags(Stream stream, long end)
    {
        long position = 0;
        while (true)
        {
            var next = SkipZeros(stream, SkipId3v2(stream, position, end), end);
            if (next == position)
            {
                return position;
            }

            position = next;
        }
    }

    // ID3v2 tags: "ID3", version, flags, then a 28-bit "syncsafe" size (+10 for a footer).
    private static long SkipId3v2(Stream stream, long position, long end)
    {
        while (position + 10 <= end)
        {
            var header = ReadAt(stream, position, 10);
            if (!Is(header, 0, "ID3") || header[3] == 0xFF || header[4] == 0xFF || !IsSyncsafe(header, 6))
            {
                break;
            }

            var next = position + 10 + Syncsafe(header, 6) + ((header[5] & 0x10) != 0 ? 10 : 0);
            if (next > end)
            {
                break;
            }

            position = next;
        }

        return position;
    }

    private static long SkipZeros(Stream stream, long position, long end)
    {
        var limit = Math.Min(end, position + (1 << 20));
        while (position < limit)
        {
            var chunk = ReadAt(stream, position, (int)Math.Min(4096, limit - position));
            if (chunk.Length == 0)
            {
                break;
            }

            var firstNonZero = chunk.AsSpan().IndexOfAnyExcept((byte)0);
            if (firstNonZero >= 0)
            {
                return position + firstNonZero;
            }

            position += chunk.Length;
        }

        return position;
    }

    // Tags at the end, in any order: ID3v1 (128 bytes, with an optional 227-byte "TAG+" before it), APEv2 (its footer
    // gives its size), Lyrics3v2 (a 6-digit size before "LYRICS200") and an appended ID3v2 tag (a "3DI" footer).
    private static long TrailingTagsStart(Stream stream, long start, long end)
    {
        while (end > start)
        {
            var room = end - start;
            if (room >= 128 && Is(ReadAt(stream, end - 128, 3), 0, "TAG"))
            {
                end -= 128;
                if (end - start >= 227 && Is(ReadAt(stream, end - 227, 4), 0, "TAG+"))
                {
                    end -= 227;
                }

                continue;
            }

            if (room >= 32)
            {
                var footer = ReadAt(stream, end - 32, 32);
                if (Is(footer, 0, "APETAGEX"))
                {
                    long size = BinaryPrimitives.ReadUInt32LittleEndian(footer.AsSpan(12)); // with the footer, without the header
                    var hasHeader = (BinaryPrimitives.ReadUInt32LittleEndian(footer.AsSpan(20)) & 0x80000000) != 0;
                    var total = size + (hasHeader ? 32 : 0);
                    if (total < 32 || total > room)
                    {
                        break;
                    }

                    end -= total;
                    continue;
                }
            }

            if (room >= 15)
            {
                var tail = ReadAt(stream, end - 15, 15);
                if (Is(tail, 6, "LYRICS200")
                    && long.TryParse(Encoding.ASCII.GetString(tail, 0, 6), NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                    && size + 15 <= room)
                {
                    end -= size + 15;
                    continue;
                }
            }

            if (room >= 20)
            {
                var footer = ReadAt(stream, end - 10, 10);
                if (Is(footer, 0, "3DI") && IsSyncsafe(footer, 6) && Syncsafe(footer, 6) + 20 <= room)
                {
                    end -= Syncsafe(footer, 6) + 20;
                    continue;
                }
            }

            break;
        }

        return end;
    }

    private static bool IsSyncsafe(byte[] bytes, int offset) =>
        ((bytes[offset] | bytes[offset + 1] | bytes[offset + 2] | bytes[offset + 3]) & 0x80) == 0;

    private static long Syncsafe(byte[] bytes, int offset) =>
        (bytes[offset] << 21) | (bytes[offset + 1] << 14) | (bytes[offset + 2] << 7) | bytes[offset + 3];

    private static bool Is(byte[] bytes, int offset, string ascii)
    {
        if (bytes.Length < offset + ascii.Length)
        {
            return false;
        }

        for (var i = 0; i < ascii.Length; i++)
        {
            if (bytes[offset + i] != ascii[i])
            {
                return false;
            }
        }

        return true;
    }

    // Up to `count` bytes from `position` (fewer at the end of the file).
    private static byte[] ReadAt(Stream stream, long position, int count)
    {
        if (position < 0 || position >= stream.Length)
        {
            return [];
        }

        stream.Position = position;
        var buffer = new byte[count];
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, total, count - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total == count ? buffer : buffer[..total];
    }
}
