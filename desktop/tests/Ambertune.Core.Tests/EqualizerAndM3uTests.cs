using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Tests;

public sealed class EqualizerTests
{
    private const int Rate = 44100;

    // A stereo sine, a second long, at a quarter of full scale.
    private static float[] Sine(double frequency)
    {
        var samples = new float[Rate * 2];
        for (var i = 0; i < Rate; i++)
        {
            var value = (float)(0.25 * Math.Sin(2 * Math.PI * frequency * i / Rate));
            samples[2 * i] = value;
            samples[2 * i + 1] = value;
        }

        return samples;
    }

    // The level of the second half (after the filters settle), in dB relative to the input's.
    private static double LevelChange(float[] input, float[] output)
    {
        double Rms(float[] s) => Math.Sqrt(s.Skip(s.Length / 2).Average(v => (double)v * v));
        return 20 * Math.Log10(Rms(output) / Rms(input));
    }

    private static float[] Through(Equalizer equalizer, float[] input)
    {
        var output = (float[])input.Clone();
        new EqualizerFilter(equalizer).Process(output, Rate, 2);
        return output;
    }

    [Fact]
    public void ABoostedBand_RaisesThatFrequency_AndLeavesFarOnesAlone()
    {
        var equalizer = new Equalizer { Enabled = true };
        equalizer.SetGain(5, 9); // 1 kHz, +9 dB (the whole sound first goes down by half the boost: 4.5 dB)

        Assert.InRange(LevelChange(Sine(1000), Through(equalizer, Sine(1000))), 4.0, 5.0);
        Assert.InRange(LevelChange(Sine(60), Through(equalizer, Sine(60))), -5.0, -4.0); // only the lowered level
    }

    [Fact]
    public void ACutBand_LowersThatFrequency()
    {
        var equalizer = new Equalizer { Enabled = true };
        equalizer.SetGain(1, -10); // 64 Hz
        Assert.InRange(LevelChange(Sine(64), Through(equalizer, Sine(64))), -11, -9);
        Assert.InRange(LevelChange(Sine(4000), Through(equalizer, Sine(4000))), -0.3, 0.3);
    }

    [Fact]
    public void OffOrFlat_LeavesTheSoundExactlyAsItIs()
    {
        var off = new Equalizer();
        off.SetGains(EqualizerPresets.All.Single(p => p.Name == "Rock").Gains);
        var flat = new Equalizer { Enabled = true };
        var sine = Sine(440);
        Assert.Equal(sine, Through(off, sine));
        Assert.Equal(sine, Through(flat, sine));
    }

    [Fact]
    public void AChangeWhilePlaying_IsHeardInTheNextBuffer()
    {
        var equalizer = new Equalizer { Enabled = true };
        var filter = new EqualizerFilter(equalizer);
        var first = Sine(1000);
        filter.Process(first, Rate, 2);
        Assert.Equal(Sine(1000), first);

        equalizer.SetGain(5, -12);
        var second = Sine(1000);
        filter.Process(second, Rate, 2);
        Assert.True(LevelChange(Sine(1000), second) < -9, $"{LevelChange(Sine(1000), second):0.0} dB");
    }

    [Fact]
    public void Gains_StayBetweenMinus12And12_AndPresetsAreRecognised()
    {
        var equalizer = new Equalizer();
        equalizer.SetGains([20, -30, double.NaN, 3.04]);
        Assert.Equal([12, -12, 0, 3, 0, 0, 0, 0, 0, 0], equalizer.Gains);

        var rock = EqualizerPresets.All.Single(p => p.Name == "Rock").Gains;
        Assert.Equal("Rock", EqualizerPresets.NameOf(rock));
        Assert.Equal("Flat", EqualizerPresets.NameOf(new double[10]));
        Assert.Equal(EqualizerPresets.Custom, EqualizerPresets.NameOf([1, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Equal(EqualizerPresets.All.Count, EqualizerPresets.All.Select(p => p.Name).Distinct().Count());
        Assert.All(EqualizerPresets.All, p => Assert.Equal(10, p.Gains.Length));
    }

    [Fact]
    public void ThePlayer_PlaysThroughTheEqualizer_AndTheLimiterCatchesABoost()
    {
        using var temp = new TempDirectory();
        string Bass(string name, double gain)
        {
            var path = temp.Combine(name);
            var tone = new SignalGenerator(Rate, 2) { Frequency = 64, Gain = gain, Type = SignalGeneratorType.Sin };
            WaveFileWriter.CreateWaveFile16(path, tone.Take(TimeSpan.FromSeconds(2)));
            return path;
        }

        var quiet = Bass("quiet.wav", 0.1);
        var loudSong = Bass("loud.wav", 0.9);

        static (double Rms, float Peak) Play(string path, Equalizer? equalizer)
        {
            using var source = TrackSampleSource.Open(path);
            source.Equalizer = equalizer;
            var buffer = new float[Rate * 2];
            var all = new List<float>();
            int read;
            while ((read = source.Read(buffer.AsSpan())) > 0)
            {
                all.AddRange(buffer.Take(read));
            }

            var tail = all.Skip(all.Count / 2).ToList();
            return (Math.Sqrt(tail.Average(v => (double)v * v)), tail.Max(Math.Abs));
        }

        var boosted = new Equalizer { Enabled = true };
        boosted.SetGain(1, 12); // +12 dB at 64 Hz: +6 dB in all after lowering everything by half the boost
        var plain = Play(quiet, null);
        var louder = Play(quiet, boosted);
        Assert.InRange(20 * Math.Log10(louder.Rms / plain.Rms), 5, 7);
        var loud = Play(loudSong, boosted);
        Assert.True(loud.Peak <= 0.971f, $"peak {loud.Peak}"); // a boost of a loud song doesn't clip
    }
}

public sealed class M3uTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static Track Song(string path, string title, string artist, int seconds = 200) => new()
    {
        FilePath = path,
        Title = title,
        Artist = artist,
        Duration = TimeSpan.FromSeconds(seconds),
        DateAddedUtcTicks = 1,
    };

    [Fact]
    public void Export_WritesExtendedM3u_WithPathsRelativeToThePlaylistWhenTheyreBelowIt()
    {
        var folder = _temp.Combine("Music");
        var m3u = Path.Combine(folder, "Road trip.m3u");
        var text = M3uPlaylist.Write(m3u, "Road trip", [
            (Path.Combine(folder, "Kai Rivers", "Ocean Drive.mp3"), Song("x", "Ocean Drive", "Kai Rivers", 245)),
            (@"E:\Other\Žiemos daina.flac", Song("y", "Žiemos daina", "Ąžuolų Aidas", 61)),
            (@"E:\Gone\Missing.mp3", null),
        ]);

        Assert.Equal(
            "#EXTM3U\r\n#PLAYLIST:Road trip\r\n#EXTINF:245,Kai Rivers - Ocean Drive\r\nKai Rivers\\Ocean Drive.mp3\r\n"
            + "#EXTINF:61,Ąžuolų Aidas - Žiemos daina\r\nE:\\Other\\Žiemos daina.flac\r\nE:\\Gone\\Missing.mp3\r\n",
            text);

        Directory.CreateDirectory(folder);
        M3uPlaylist.Save(m3u, "Road trip", [(Path.Combine(folder, "a.mp3"), null)]);
        var bytes = File.ReadAllBytes(m3u);
        Assert.Equal((byte)'#', bytes[0]); // UTF-8 without a byte order mark
    }

    [Fact]
    public void Import_ReadsPathsOfEveryKind_AndSkipsWebAddresses()
    {
        var folder = Directory.CreateDirectory(_temp.Combine("Lists")).FullName;
        var file = Path.Combine(folder, "mix.m3u8");
        File.WriteAllText(file, string.Join("\n",
            "\uFEFF#EXTM3U",
            "#PLAYLIST:Summer mix",
            "#EXTINF:245,Kai Rivers - Ocean Drive",
            @"songs\Ocean Drive.mp3",
            "../Up/One.mp3",
            @"D:\Music\Two.flac",
            "file:///D:/Music/Three%20Song.mp3",
            "#EXTINF:-1,Radio",
            "http://stream.example/radio.mp3",
            "",
            "#EXTVLCOPT:something"));

        var m3u = M3uPlaylist.Read(file);
        Assert.Equal("Summer mix", m3u.Name);
        Assert.Equal(1, m3u.Skipped);
        Assert.Equal([
            Path.Combine(folder, "songs", "Ocean Drive.mp3"),
            Path.GetFullPath(Path.Combine(folder, "..", "Up", "One.mp3")),
            @"D:\Music\Two.flac",
            @"D:\Music\Three Song.mp3",
        ], m3u.Entries.Select(e => e.Path));
        Assert.Equal(("Kai Rivers - Ocean Drive", TimeSpan.FromSeconds(245)), (m3u.Entries[0].Description!, m3u.Entries[0].Length!.Value));
        Assert.Null(m3u.Entries[1].Description);
    }

    [Fact]
    public void Import_ReadsAnOldM3uInWindowsOwnCodePage()
    {
        var file = _temp.Combine("old.m3u");
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var ansi = System.Text.Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        File.WriteAllBytes(file, ansi.GetBytes("C:\\Music\\Café.mp3\r\n"));
        Assert.Equal(@"C:\Music\Café.mp3", Assert.Single(M3uPlaylist.Read(file).Entries).Path);
        Assert.Equal("old", M3uPlaylist.Read(file).Name); // no #PLAYLIST: the file's name
    }

    [Fact]
    public async Task Import_FindsLibrarySongs_ByPath_ThenFileName_ThenArtistAndTitle()
    {
        var database = new LibraryDatabase(_temp.Combine("library.db"));
        var tracks = new TrackRepository(database);
        tracks.Upsert([
            Song(@"C:\Music\Kai Rivers\Ocean Drive.mp3", "Ocean Drive", "Kai Rivers"),
            Song(@"C:\Music\Loose\Night Bus.mp3", "Night Bus", "Kai Rivers", 180),
            Song(@"C:\Music\Other\Night Bus.mp3", "Night Bus (live)", "Kai Rivers", 300),
            Song(@"C:\Music\Paper.mp3", "Paper Planets", "Midnight Atlas"),
        ]);
        using var library = new LibraryService(tracks, new LibraryScanner(tracks, new CoverStore(_temp.Combine("covers"))));
        await library.LoadCacheAsync();

        Track? Find(string path, string? description = null, int? seconds = null) =>
            M3uPlaylist.Match(new M3uEntry(path, description, seconds is { } s ? TimeSpan.FromSeconds(s) : null), library);

        Assert.Equal("Ocean Drive", Find(@"c:\music\kai rivers\ocean drive.mp3")?.Title);              // the file itself
        Assert.Equal("Night Bus (live)", Find(@"\\OtherPc\Music\Night Bus.mp3", seconds: 299)?.Title); // same name, closest length
        Assert.Equal("Paper Planets", Find(@"X:\x\track07.mp3", "Midnight Atlas – Paper Planets")?.Title); // by #EXTINF
        Assert.Equal("Paper Planets", Find(@"X:\x\Midnight Atlas - Paper Planets.mp3")?.Title);          // by the file name
        Assert.Null(Find(@"X:\x\Unknown.mp3", "Nobody - Nothing"));
    }
}
