using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>Creates real audio files for tests: tones encoded with Windows' MP3 encoder, tagged with TagLib#.</summary>
internal static class TestAudio
{
    /// <summary>A valid 1x1 PNG.</summary>
    public static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static readonly object EncoderGate = new();

    public static void WriteMp3(string path, TimeSpan duration, double frequency = 440, int bitrate = 128000)
    {
        lock (EncoderGate)
        {
            MediaFoundationApi.Startup();
            MediaFoundationEncoder.EncodeToMp3(Tone(frequency).Take(duration).ToWaveProvider16(), path, bitrate);
        }
    }

    /// <summary>Writes a short tone in the format the extension names: .mp3, .m4a (AAC), .flac, .wav, .aiff or .wma.</summary>
    public static void Write(string path, TimeSpan duration)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".mp3")
        {
            WriteMp3(path, duration);
            return;
        }

        if (extension == ".wav")
        {
            WaveFileWriter.CreateWaveFile16(path, Tone().Take(duration));
            return;
        }

        if (extension == ".flac")
        {
            WriteFlacHeader(path, duration);
            return;
        }

        if (extension is ".aif" or ".aiff")
        {
            WriteAiff(path, duration);
            return;
        }

        lock (EncoderGate)
        {
            MediaFoundationApi.Startup();
            if (extension == ".wma")
            {
                MediaFoundationEncoder.EncodeToWma(Tone().Take(duration).ToWaveProvider16(), path, 128000);
            }
            else
            {
                MediaFoundationEncoder.EncodeToAac(Tone().Take(duration).ToWaveProvider16(), path, 128000);
            }
        }
    }

    /// <summary>A 16-bit stereo 44.1 kHz AIFF of a 440 Hz tone: FORM header, COMM chunk, SSND chunk (big-endian).</summary>
    private static void WriteAiff(string path, TimeSpan duration)
    {
        const int rate = 44100;
        var frames = (int)(duration.TotalSeconds * rate);
        var sound = new byte[frames * 4];
        for (var f = 0; f < frames; f++)
        {
            var value = (short)(0.2 * short.MaxValue * Math.Sin(2 * Math.PI * 440 * f / rate));
            BinaryPrimitives.WriteInt16BigEndian(sound.AsSpan(f * 4), value);
            BinaryPrimitives.WriteInt16BigEndian(sound.AsSpan(f * 4 + 2), value);
        }

        using var file = new BinaryWriter(File.Create(path));
        void Write32(int value) => file.Write(BinaryPrimitives.ReverseEndianness(value));
        void Write16(short value) => file.Write(BinaryPrimitives.ReverseEndianness(value));
        file.Write("FORM"u8);
        Write32(4 + (8 + 18) + (8 + 8 + sound.Length));
        file.Write("AIFF"u8);
        file.Write("COMM"u8);
        Write32(18);
        Write16(2); // channels
        Write32(frames);
        Write16(16); // bits per sample
        file.Write([0x40, 0x0E, 0xAC, 0x44, 0, 0, 0, 0, 0, 0]); // 44100 as an 80-bit float
        file.Write("SSND"u8);
        Write32(8 + sound.Length);
        Write32(0); // offset
        Write32(0); // block size
        file.Write(sound);
    }

    /// <summary>
    /// A FLAC header (STREAMINFO for 44.1 kHz stereo, 16-bit) followed by filler instead of real audio frames: enough
    /// for tag tests, since tags live in the header. (Windows' FLAC encoder can't be driven through NAudio's encoder.)
    /// </summary>
    private static void WriteFlacHeader(string path, TimeSpan duration)
    {
        const int sampleRate = 44100;
        var samples = (ulong)(duration.TotalSeconds * sampleRate);
        var info = new byte[34];
        info[0] = 0x10; // min/max block size 4096
        info[2] = 0x10;

        // 20 bits sample rate, 3 bits channels - 1, 5 bits bits-per-sample - 1, 36 bits total samples (big-endian).
        var packed = ((ulong)sampleRate << 44) | (1UL << 41) | (15UL << 36) | samples;
        for (var i = 0; i < 8; i++)
        {
            info[10 + i] = (byte)(packed >> (56 - 8 * i));
        }

        using var file = File.Create(path);
        file.Write("fLaC"u8);
        file.Write([0x80, 0x00, 0x00, (byte)info.Length]); // last metadata block, type 0 (STREAMINFO)
        file.Write(info);
        file.Write(new byte[8192]); // TagLib# reports no duration for a stream with no audio bytes
    }

    /// <summary>Bytes that start like a JPEG: enough for tag storage tests. Different seeds give different images.</summary>
    public static byte[] FakeJpeg(byte seed) => [0xFF, 0xD8, 0xFF, 0xE0, .. Enumerable.Repeat(seed, 64), 0xFF, 0xD9];

    private static SignalGenerator Tone(double frequency = 440) =>
        new(44100, 2) { Frequency = frequency, Gain = 0.2, Type = SignalGeneratorType.Sin };

    public static void Tag(string path, string? title = null, string? artist = null, string? album = null, uint track = 0, byte[]? cover = null, string? albumArtist = null)
    {
        using var file = TagLib.File.Create(path);
        if (title is not null)
        {
            file.Tag.Title = title;
        }

        if (artist is not null)
        {
            file.Tag.Performers = [artist];
        }

        if (album is not null)
        {
            file.Tag.Album = album;
        }

        if (albumArtist is not null)
        {
            file.Tag.AlbumArtists = [albumArtist];
        }

        if (track > 0)
        {
            file.Tag.Track = track;
        }

        if (cover is not null)
        {
            file.Tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(cover)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/png" }];
        }

        file.Save();
    }

    public static List<Track> Tracks(int count) =>
        Enumerable.Range(1, count)
            .Select(i => new Track { FilePath = $@"C:\Music\{i}.mp3", Title = $"T{i}", Duration = TimeSpan.FromMinutes(3) })
            .ToList();
}

/// <summary>A unique temp folder, deleted on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "AmbertuneTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Combine(params string[] parts) => Path.Combine([Root, .. parts]);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // pooled connections keep the database file open
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort.
        }
    }
}

/// <summary>IProgress that reports synchronously (Progress&lt;T&gt; would post to the thread pool).</summary>
internal sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}

/// <summary>Audio engine stand-in that records what the player asks it to do.</summary>
internal sealed class FakeAudioEngine : IAudioEngine
{
    public event EventHandler? TrackEnded;

    public event EventHandler<Exception>? PlaybackFailed;

    public event EventHandler<string>? ContinuedToNext;

    public bool SkipSilence { get; set; }

    public int SilenceLevelDb { get; set; } = SilenceLevel.Default;

    public bool SilenceFollowsVolume { get; set; }

    /// <summary>The song the player asked to have ready next (null: none).</summary>
    public string? PreparedNext { get; private set; }

    public float PreparedGain { get; private set; }

    public TimeSpan NextCrossfade { get; set; }

    public List<string> Loaded { get; } = [];

    public HashSet<string> Broken { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsLoaded { get; private set; }

    public bool IsPlaying { get; private set; }

    public float Gain { get; set; } = 1f;

    public TimeSpan Position { get; set; }

    public TimeSpan Duration { get; set; } = TimeSpan.FromMinutes(3);

    public float Volume { get; set; }

    public Task<bool> LoadAsync(string filePath)
    {
        Loaded.Add(filePath);
        if (Broken.Contains(filePath))
        {
            IsLoaded = false;
            throw new IOException($"Cannot decode {filePath}");
        }

        IsLoaded = true;
        Position = TimeSpan.Zero;
        PreparedNext = null;
        return Task.FromResult(true);
    }

    public void PrepareNext(string? filePath, float gain)
    {
        PreparedNext = filePath;
        PreparedGain = gain;
    }

    /// <summary>The loaded song ends and the prepared one goes on without a gap, as the real engine does.</summary>
    public void ContinueToNext()
    {
        var path = PreparedNext ?? throw new InvalidOperationException("No song was prepared.");
        PreparedNext = null;
        Position = TimeSpan.Zero;
        ContinuedToNext?.Invoke(this, path);
    }

    public void Play() => IsPlaying = true;

    public void Pause() => IsPlaying = false;

    public void Seek(TimeSpan position) => Position = position;

    public void Unload()
    {
        IsLoaded = false;
        IsPlaying = false;
        PreparedNext = null;
    }

    public void FinishTrack() => TrackEnded?.Invoke(this, EventArgs.Empty);

    public void Fail(Exception error) => PlaybackFailed?.Invoke(this, error);

    public void Dispose()
    {
    }
}
