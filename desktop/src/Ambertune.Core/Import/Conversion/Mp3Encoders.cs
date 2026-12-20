using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Ambertune.Core.Import.Tools;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Import.Conversion;

/// <summary>Turns the sound of a video or audio file into an MP3 file.</summary>
public interface IMp3Encoder
{
    /// <summary>"Windows" or "FFmpeg", for messages.</summary>
    string Name { get; }

    /// <summary>
    /// Encodes the first sound track of <paramref name="input"/> as a stereo MP3 at <paramref name="kbps"/>. Reports
    /// progress from 0 to 1. Returns the sound's loudness when it was measured along the way (else null). Throws
    /// <see cref="ImportException"/> (with a message for the user) when it can't.
    /// </summary>
    Task<LoudnessInfo?> EncodeAsync(string input, string output, int kbps, IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>MP3 bitrates both encoders support.</summary>
public static class Mp3Quality
{
    public static IReadOnlyList<int> Bitrates { get; } = [128, 160, 192, 224, 256, 320];

    public const int Default = 256;

    /// <summary>The nearest supported bitrate.</summary>
    public static int Normalize(int kbps) => Bitrates.MinBy(b => Math.Abs(b - kbps));
}

/// <summary>
/// Windows' own decoders and MP3 encoder (Media Foundation): no download needed, works offline. Reads MP4, M4V, MOV,
/// WMV, M4A and most AVI and MKV files. More than two channels are mixed down to stereo.
/// </summary>
public sealed class MediaFoundationMp3Encoder : IMp3Encoder
{
    public string Name => "Windows";

    public Task<LoudnessInfo?> EncodeAsync(string input, string output, int kbps, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => Encode(input, output, Mp3Quality.Normalize(kbps), progress, cancellationToken), cancellationToken);

    private static LoudnessInfo? Encode(string input, string output, int kbps, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        MediaFoundationReader reader;
        try
        {
            reader = new MediaFoundationReader(input);
        }
        catch (Exception ex) when (ex is COMException or MediaFoundationException or IOException or UnauthorizedAccessException)
        {
            throw Classify(ex);
        }

        using (reader)
        {
            // Windows' MP3 encoder takes 16-bit stereo at 32, 44.1 or 48 kHz.
            ISampleProvider samples = reader.ToSampleProvider();
            samples = samples.WaveFormat.Channels switch
            {
                1 => new MonoToStereoSampleProvider(samples),
                2 => samples,
                _ => new StereoDownmixSampleProvider(samples),
            };
            var rate = samples.WaveFormat.SampleRate;
            if (rate is not (32000 or 44100 or 48000))
            {
                samples = new WdlResamplingSampleProvider(samples, rate % 11025 == 0 ? 44100 : 48000);
            }

            var measured = new MeasuringSampleProvider(samples); // loudness for evening out the volume, for free
            var pcm = new SampleToWaveProvider16(measured);
            var type = MediaFoundationEncoder.SelectMediaType(AudioSubtypes.MFAudioFormat_MP3, pcm.WaveFormat, kbps * 1000)
                       ?? throw new ImportException(ImportFailure.Unreadable, "Windows' MP3 encoder isn't available on this PC.");
            using var encoder = new MediaFoundationEncoder(type);
            try
            {
                encoder.Encode(output, new ProgressWaveProvider(pcm, reader, progress, cancellationToken));
            }
            catch (Exception ex) when (ex is COMException or MediaFoundationException)
            {
                throw Classify(ex);
            }

            progress?.Report(1);
            return measured.Result;
        }
    }

    /// <summary>A plain-language reason for a Media Foundation error.</summary>
    internal static ImportException Classify(Exception ex) => (uint)ex.HResult switch
    {
        0xC00D36B3 => new ImportException(ImportFailure.NoAudio, "This video has no sound to convert.", ex), // MF_E_INVALIDSTREAMNUMBER
        0x80070002 or 0x80070003 => new ImportException(ImportFailure.SourceMissing, "The file isn't there any more.", ex),
        0x80070005 => new ImportException(ImportFailure.Unreadable, "Windows denied access to the file.", ex),
        0x80070020 or 0x80070021 => new ImportException(ImportFailure.Unreadable, "The file is in use by another program.", ex),
        _ when ex is UnauthorizedAccessException => new ImportException(ImportFailure.Unreadable, "Windows denied access to the file.", ex),
        _ when ex is FileNotFoundException or DirectoryNotFoundException => new ImportException(ImportFailure.SourceMissing, "The file isn't there any more.", ex),
        _ => new ImportException(ImportFailure.Unreadable,
            "Windows can't read the sound in this file. It may be damaged or copy-protected, or use a format Windows doesn't know.", ex),
    };

    // Reports how far the reader got, and stops the encoder when cancelled.
    private sealed class ProgressWaveProvider(IWaveProvider source, WaveStream position, IProgress<double>? progress, CancellationToken cancellationToken)
        : IWaveProvider
    {
        private double _reported = -1;

        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(Span<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = source.Read(buffer);
            if (progress is not null && position.Length > 0)
            {
                var fraction = Math.Clamp((double)position.Position / position.Length, 0, 1);
                if (fraction - _reported >= 0.01)
                {
                    _reported = fraction;
                    progress.Report(fraction);
                }
            }

            return read;
        }
    }
}

/// <summary>
/// FFmpeg (when installed): reads nearly every format, and its LAME encoder makes slightly better MP3s.
/// </summary>
public sealed partial class FfmpegMp3Encoder(string ffmpegPath, IToolRunner runner) : IMp3Encoder
{
    public string Name => "FFmpeg";

    public async Task<LoudnessInfo?> EncodeAsync(string input, string output, int kbps, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        TimeSpan? duration = null;
        var errors = new List<string>();
        var command = new ToolCommand(ffmpegPath,
        [
            "-hide_banner", "-nostdin", "-y", "-i", input,
            "-map", "0:a:0", "-vn", "-sn", "-dn",
            "-c:a", "libmp3lame", "-b:a", $"{Mp3Quality.Normalize(kbps)}k", "-ac", "2",
            "-map_metadata", "-1", "-id3v2_version", "3", "-write_id3v1", "0",
            "-progress", "pipe:1", "-nostats", output,
        ]);

        int exitCode;
        try
        {
            exitCode = await runner.RunAsync(command,
                line =>
                {
                    if (duration is { TotalSeconds: > 0 } total && ParseProgressTime(line) is { } done)
                    {
                        progress?.Report(Math.Clamp(done / total, 0, 1));
                    }
                },
                line =>
                {
                    duration ??= ParseDuration(line);
                    lock (errors)
                    {
                        errors.Add(line);
                    }
                },
                cancellationToken);
        }
        catch (Win32Exception ex)
        {
            throw new ImportException(ImportFailure.ToolMissing, "FFmpeg couldn't be started. Install it again, or remove it to use Windows' converter.", ex);
        }

        if (exitCode != 0)
        {
            lock (errors)
            {
                throw Classify(errors);
            }
        }

        progress?.Report(1);
        return null; // measured later, in the background
    }

    /// <summary>"  Duration: 00:03:21.45, start: ..." → 3:21.45.</summary>
    internal static TimeSpan? ParseDuration(string line)
    {
        var match = DurationLine().Match(line);
        return match.Success && TimeSpan.TryParse(match.Groups["t"].Value, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>"out_time_us=12345678" (FFmpeg's -progress output) → 12.35 s.</summary>
    internal static TimeSpan? ParseProgressTime(string line) =>
        line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), out var microseconds) && microseconds >= 0
            ? TimeSpan.FromMicroseconds(microseconds)
            : null;

    internal static ImportException Classify(IReadOnlyList<string> errors)
    {
        var text = string.Join('\n', errors);
        if (text.Contains("No such file or directory", StringComparison.OrdinalIgnoreCase))
        {
            return new ImportException(ImportFailure.SourceMissing, "The file isn't there any more.");
        }

        if (text.Contains("matches no streams", StringComparison.OrdinalIgnoreCase)
            || text.Contains("does not contain any stream", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Output file does not contain any stream", StringComparison.OrdinalIgnoreCase))
        {
            return new ImportException(ImportFailure.NoAudio, "This video has no sound to convert.");
        }

        if (text.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
        {
            return new ImportException(ImportFailure.Unreadable, "Windows denied access to the file.");
        }

        if (text.Contains("No space left", StringComparison.OrdinalIgnoreCase))
        {
            return new ImportException(ImportFailure.SaveFailed, "The disk is full.");
        }

        var last = errors.LastOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim();
        return new ImportException(ImportFailure.Unreadable,
            $"FFmpeg couldn't read the sound in this file (it may be damaged){(last is null ? "." : $": {last}")}");
    }

    [GeneratedRegex(@"^\s*Duration:\s*(?<t>\d+:\d{2}:\d{2}(\.\d+)?)")]
    private static partial Regex DurationLine();
}

/// <summary>
/// Mixes surround sound (5.1, 7.1...) down to stereo: front left/right as they are, centre and surrounds at -3 dB into
/// both sides, the low-frequency channel left out, scaled so loud passages can't clip.
/// </summary>
public sealed class StereoDownmixSampleProvider : ISampleProvider
{
    private const float Minus3Db = 0.7071f;
    private readonly ISampleProvider _source;
    private readonly int _channels;
    private readonly float[] _left;
    private readonly float[] _right;
    private float[] _buffer = [];

    public StereoDownmixSampleProvider(ISampleProvider source)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        (_left, _right) = Weights(_channels);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(Span<float> buffer)
    {
        var frames = buffer.Length / 2;
        var needed = frames * _channels;
        if (_buffer.Length < needed)
        {
            _buffer = new float[needed];
        }

        var read = _source.Read(_buffer.AsSpan(0, needed));
        var framesRead = read / _channels;
        for (var f = 0; f < framesRead; f++)
        {
            float l = 0, r = 0;
            var offset = f * _channels;
            for (var c = 0; c < _channels; c++)
            {
                var sample = _buffer[offset + c];
                l += sample * _left[c];
                r += sample * _right[c];
            }

            buffer[f * 2] = l;
            buffer[f * 2 + 1] = r;
        }

        return framesRead * 2;
    }

    /// <summary>Weights per input channel for the left and right output, in Windows' standard channel order.</summary>
    internal static (float[] Left, float[] Right) Weights(int channels)
    {
        // Roles of the channels in WAVE_FORMAT_EXTENSIBLE order for the common layouts.
        var roles = channels switch
        {
            3 => "L R C",
            4 => "L R SL SR",
            5 => "L R C SL SR",
            6 => "L R C LFE SL SR",
            7 => "L R C LFE BC SL SR",
            8 => "L R C LFE SL SR SL SR",
            _ => null,
        };
        var left = new float[channels];
        var right = new float[channels];
        if (roles is null)
        {
            Array.Fill(left, 1f / channels); // unknown layout: every channel equally into both sides
            Array.Fill(right, 1f / channels);
            return (left, right);
        }

        var names = roles.Split(' ');
        for (var c = 0; c < channels; c++)
        {
            (left[c], right[c]) = names[c] switch
            {
                "L" => (1f, 0f),
                "R" => (0f, 1f),
                "C" => (Minus3Db, Minus3Db),
                "SL" => (Minus3Db, 0f),
                "SR" => (0f, Minus3Db),
                "BC" => (0.5f, 0.5f),
                _ => (0f, 0f), // LFE
            };
        }

        var loudest = Math.Max(left.Sum(), right.Sum());
        for (var c = 0; c < channels; c++)
        {
            left[c] /= loudest;
            right[c] /= loudest;
        }

        return (left, right);
    }
}
