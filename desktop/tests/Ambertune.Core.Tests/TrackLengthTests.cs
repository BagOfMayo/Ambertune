using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>Songs' lengths: MP3s whose header-less variable bitrate makes TagLib guess are counted frame by frame.</summary>
public sealed class TrackLengthTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;
    private readonly string _music;

    public TrackLengthTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
        _music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AVariableBitrateMp3WithoutAHeader_IsCounted_NotGuessedFromItsFirstFrame()
    {
        // A quiet first frame at 32 kbps, then 128 and 320 kbps: TagLib takes the whole file for 32 kbps.
        var path = Mp3("vbr.mp3", [32, .. Repeat([128, 320], 300)]);
        TestAudio.Tag(path, title: "Song", artist: "Artist");
        var exact = Seconds(601, 1152, 44100);

        using (var file = TagLib.File.Create(path))
        {
            Assert.True(file.Properties.Duration > exact * 4, $"TagLib guesses {file.Properties.Duration}");
        }

        Assert.Equal(exact.TotalSeconds, TagReader.Read(path).Duration.TotalSeconds, 2);
    }

    [Fact]
    public void AConstantBitrateMp3_KeepsTheQuickLength_WithOneSmallRead()
    {
        var path = Mp3("cbr.mp3", Repeat([128], 500));

        Assert.Null(MpegLength.CheckFile(path));
        Near(Seconds(500, 1152, 44100), TagReader.Read(path).Duration);
    }

    [Fact]
    public void AXingHeader_IsTrusted_UnlessItCountsOtherBytesThanTheFile()
    {
        int[] frames = Repeat([128, 192, 256], 200);
        var right = Mp3("right.mp3", frames, xing: (frames.Length, null));
        var cut = Mp3("cut.mp3", frames, xing: (frames.Length * 3, 3)); // a file cut short keeps its old header

        Assert.Equal(Seconds(frames.Length, 1152, 44100).TotalSeconds, MpegLength.CheckFile(right)!.Value.TotalSeconds, 3);
        Assert.Equal(Seconds(frames.Length, 1152, 44100).TotalSeconds, MpegLength.CheckFile(cut)!.Value.TotalSeconds, 3); // the header frame isn't sound
    }

    [Fact]
    public void AnInfoHeader_WhichTagLibDoesntRead_GivesTheLength()
    {
        // As FFmpeg writes them: the header frame at 64 kbps, then the music at higher bitrates.
        int[] frames = Repeat([128, 192, 320], 200);
        var path = Mp3("info.mp3", frames, xing: (frames.Length, null), tag: "Info", headerKbps: 64);
        var exact = Seconds(frames.Length, 1152, 44100);

        using (var file = TagLib.File.Create(path))
        {
            Assert.True(file.Properties.Duration > exact * 2, $"TagLib guesses {file.Properties.Duration}");
        }

        Assert.Equal(exact.TotalSeconds, TagReader.Read(path).Duration.TotalSeconds, 3);
    }

    [Fact]
    public void ThePlayer_TakesAVariableBitrateMp3sLengthFromItsFrames_NotWindowsEstimate()
    {
        // Real sound, its bitrate changing halfway and no header saying how long it is.
        var low = Path.Combine(_music, "low.mp3");
        var high = Path.Combine(_music, "high.mp3");
        TestAudio.WriteMp3(low, TimeSpan.FromSeconds(3), bitrate: 64000);
        TestAudio.WriteMp3(high, TimeSpan.FromSeconds(5), bitrate: 192000);
        var path = Path.Combine(_music, "joined.mp3");
        File.WriteAllBytes(path, [.. AudioOnly(low), .. AudioOnly(high)]);

        using var source = TrackSampleSource.Open(path);
        var decoded = 0L;
        var buffer = new float[source.WaveFormat.SampleRate * source.WaveFormat.Channels];
        int read;
        while ((read = source.Read(buffer.AsSpan())) > 0)
        {
            decoded += read;
        }

        var heard = TimeSpan.FromSeconds((double)decoded / source.WaveFormat.Channels / source.WaveFormat.SampleRate);
        Assert.InRange(source.Duration.TotalSeconds, heard.TotalSeconds - 0.15, heard.TotalSeconds + 0.15);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(4.0)]
    [InlineData(7.9)]
    public void ThePlayer_JumpsToTheExactTimeInAVariableBitrateMp3(double seconds)
    {
        // Windows' decoder jumps by its estimate of the bitrate: in this file it lands seconds away from the time asked
        // for, so the position ran ahead of the sound and stopped at the end while the song still played.
        var low = Path.Combine(_music, "low.mp3");
        var high = Path.Combine(_music, "high.mp3");
        TestAudio.WriteMp3(low, TimeSpan.FromSeconds(3), bitrate: 64000);
        TestAudio.WriteMp3(high, TimeSpan.FromSeconds(5), bitrate: 192000);
        var path = Path.Combine(_music, "joined.mp3");
        File.WriteAllBytes(path, [.. AudioOnly(low), .. AudioOnly(high)]);

        using var source = TrackSampleSource.Open(path);
        var format = source.WaveFormat;
        var buffer = new float[format.SampleRate / 10 * format.Channels];
        source.Read(buffer.AsSpan()); // playing
        var target = TimeSpan.FromSeconds(seconds);
        source.Seek(target);
        Assert.Equal(target, source.Position);

        var left = 0L;
        int read;
        var first = true;
        while ((read = source.Read(buffer.AsSpan())) > 0)
        {
            if (first)
            {
                Assert.InRange(source.Position.TotalSeconds, seconds + 0.09, seconds + 0.11);
                first = false;
            }

            left += read;
        }

        var heardAfter = (double)left / format.Channels / format.SampleRate;
        Assert.InRange(heardAfter, source.Duration.TotalSeconds - seconds - 0.05, source.Duration.TotalSeconds - seconds + 0.05);
        Assert.InRange(source.Position.TotalSeconds, source.Duration.TotalSeconds - 0.05, source.Duration.TotalSeconds + 0.05);
    }

    [Fact]
    public void Mpeg2Frames_HoldHalfAsManySamples()
    {
        var path = Mp3("mpeg2.mp3", [8, .. Repeat([64, 96], 100)], mpeg2: true);

        Assert.Equal(Seconds(201, 576, 22050).TotalSeconds, MpegLength.CheckFile(path)!.Value.TotalSeconds, 3);
    }

    [Fact]
    public async Task SongsReadBefore_AreCheckedOnce_AndTheirStoredLengthsFixed()
    {
        var vbr = Mp3("vbr.mp3", [32, .. Repeat([128, 320], 300)]);
        var cbr = Mp3("cbr.mp3", Repeat([128], 300));
        var library = await OpenAsync();
        var wrong = TimeSpan.FromMinutes(7.9);
        var song = library.FindTrack(vbr)!;
        _tracks.SaveDuration(vbr, song.FileSize, song.ModifiedUtcTicks, wrong); // as read by an older Ambertune
        library = await OpenAsync();
        Assert.Equal(wrong, library.FindTrack(vbr)!.Duration);
        var changed = new List<Track>();
        library.Changed += (_, e) => changed.AddRange(e.Updated);
        SynchronizationContext.SetSynchronizationContext(null); // fixes are applied at once, not posted
        var lengths = new TrackLengthService(library, _tracks, _database, new PlayerService(new FakeAudioEngine()));

        Assert.Equal(1, lengths.CheckAll(CancellationToken.None));

        var exact = Seconds(601, 1152, 44100).TotalSeconds;
        Assert.Equal(exact, library.FindTrack(vbr)!.Duration.TotalSeconds, 1);
        Assert.Equal(exact, _tracks.GetAll().Single(t => t.FilePath == vbr).Duration.TotalSeconds, 1);
        Assert.Same(library.FindTrack(vbr), Assert.Single(changed));
        Near(Seconds(300, 1152, 44100), library.FindTrack(cbr)!.Duration);
        Assert.Equal(0, lengths.CheckAll(CancellationToken.None)); // nothing left to fix
    }

    [Fact]
    public async Task ALengthThePlayerFinds_ReplacesTheLibrarysWhenTheFileAgrees()
    {
        var wav = Path.Combine(_music, "song.wav");
        TestAudio.Write(wav, TimeSpan.FromSeconds(3));
        var mp3 = Mp3("song.mp3", Repeat([128], 300));
        var library = await OpenAsync();
        var player = new PlayerService(new FakeAudioEngine { Duration = TimeSpan.FromSeconds(30) });
        var found = new List<PlayedLength>();
        player.LengthDiffers += (_, e) => found.Add(e);

        await player.PlayAsync([library.FindTrack(wav)!]);
        Assert.Equal(TimeSpan.FromSeconds(30), Assert.Single(found).Length);

        // Another file goes by the player; an MP3 by its own frames, which here say the library was right.
        SynchronizationContext.SetSynchronizationContext(null);
        var lengths = new TrackLengthService(library, _tracks, _database, new PlayerService(new FakeAudioEngine()));
        await lengths.CheckPlayed(library.FindTrack(wav)!, TimeSpan.FromSeconds(30));
        await lengths.CheckPlayed(library.FindTrack(mp3)!, TimeSpan.FromSeconds(30));

        Assert.Equal(TimeSpan.FromSeconds(30), library.FindTrack(wav)!.Duration);
        Assert.Equal(TimeSpan.FromSeconds(30), _tracks.GetAll().Single(t => t.FilePath == wav).Duration);
        Near(Seconds(300, 1152, 44100), library.FindTrack(mp3)!.Duration);
    }

    // ---------- Helpers

    private async Task<LibraryService> OpenAsync()
    {
        var scanner = new LibraryScanner(_tracks, new CoverStore(_temp.Combine("covers")));
        scanner.Scan(_music, _tracks.GetAll().Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks)).ToList());
        var library = new LibraryService(_tracks, scanner);
        await library.LoadCacheAsync();
        return library;
    }

    // A file's MPEG frames without tags or a header frame (the encoder may write one).
    private static byte[] AudioOnly(string path)
    {
        using var stream = File.OpenRead(path);
        var (start, end) = AudioHash.MpegRegion(stream);
        var bytes = File.ReadAllBytes(path)[(int)start..(int)end];
        var text = System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 200));
        if (text.Contains("Xing") || text.Contains("Info"))
        {
            var length = 144 * ((bytes[2] >> 4) switch { 5 => 64, 9 => 128, 11 => 192, var i => throw new InvalidOperationException($"bitrate index {i}") }) * 1000 / 44100
                         + (bytes[2] >> 1 & 1);
            bytes = bytes[length..];
        }

        return bytes;
    }

    // The quick length of a constant-bitrate file goes by bytes, so it's a little off for these unpadded frames.
    private static void Near(TimeSpan expected, TimeSpan actual) =>
        Assert.InRange(actual.TotalSeconds, expected.TotalSeconds - 0.1, expected.TotalSeconds + 0.1);

    private static TimeSpan Seconds(int frames, int samples, int rate) => TimeSpan.FromSeconds((double)frames * samples / rate);

    private static int[] Repeat(int[] bitrates, int times) => Enumerable.Range(0, times).SelectMany(_ => bitrates).ToArray();

    // MPEG audio frames of the given bitrates (kbps; silent, all zero after the header): MPEG-1 layer III at 44.1 kHz,
    // or MPEG-2 layer III at 22.05 kHz. Optionally a Xing header frame first, with its frame count and (a multiple of)
    // the real byte count.
    private string Mp3(string name, int[] bitrates, (int Frames, int? BytesTimes)? xing = null, bool mpeg2 = false, string tag = "Xing", int headerKbps = 128)
    {
        int[] mpeg1Rates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        int[] mpeg2Rates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        var rate = mpeg2 ? 22050 : 44100;
        var perFrame = mpeg2 ? 72 : 144;

        byte[] Frame(int kbps)
        {
            var index = Array.IndexOf(mpeg2 ? mpeg2Rates : mpeg1Rates, kbps);
            var frame = new byte[perFrame * kbps * 1000 / rate];
            frame[0] = 0xFF;
            frame[1] = (byte)(mpeg2 ? 0xF3 : 0xFB); // MPEG-1 (or 2), layer III, no CRC
            frame[2] = (byte)(index << 4); // sample rate index 0, no padding
            frame[3] = 0x00; // stereo
            return frame;
        }

        var stream = new MemoryStream();
        foreach (var kbps in bitrates)
        {
            stream.Write(Frame(kbps));
        }

        var audio = stream.ToArray();
        var path = Path.Combine(_music, name);
        using var file = File.Create(path);
        if (xing is { } header)
        {
            var first = Frame(headerKbps);
            var bytes = (first.Length + audio.Length) * (header.BytesTimes ?? 1);
            System.Text.Encoding.ASCII.GetBytes(tag).CopyTo(first.AsSpan(4 + 32));
            first[4 + 32 + 7] = 3; // frames and bytes follow
            BitConverter.TryWriteBytes(first.AsSpan(4 + 32 + 8), System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(header.Frames));
            BitConverter.TryWriteBytes(first.AsSpan(4 + 32 + 12), System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(bytes));
            file.Write(first);
        }

        file.Write(audio);
        return path;
    }
}
