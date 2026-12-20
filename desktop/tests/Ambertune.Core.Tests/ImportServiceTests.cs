using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Import;
using Ambertune.Core.Import.Conversion;
using Ambertune.Core.Import.Tools;
using Ambertune.Core.Library;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Tests;

/// <summary>Converting videos and getting FFmpeg, with real files, a real library and a stand-in FFmpeg.</summary>
public sealed class ImportServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AppPaths _paths;
    private readonly TrackRepository _tracks;
    private readonly LibraryScanner _scanner;
    private readonly LibraryService _library;
    private readonly AppSettings _settings;
    private readonly string _music;

    public ImportServiceTests()
    {
        _paths = new AppPaths(_temp.Combine("data"));
        var database = new LibraryDatabase(_paths.DatabaseFile);
        _tracks = new TrackRepository(database);
        _scanner = new LibraryScanner(_tracks, new CoverStore(_paths.CoversDirectory));
        _library = new LibraryService(_tracks, _scanner);
        _music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
        _settings = new AppSettings { MusicFolder = _music };
    }

    public void Dispose()
    {
        _library.Dispose();
        _temp.Dispose();
    }

    // AAC sound in an MP4 file, like a video's sound track (Windows' own encoder writes it).
    private string Aac(string name, double seconds, int channels = 2, int rate = 44100)
    {
        var path = _temp.Combine(name);
        var tone = new SignalGenerator(rate, channels) { Frequency = 440, Gain = 0.3, Type = SignalGeneratorType.Sin };
        MediaFoundationEncoder.EncodeToAac(tone.Take(TimeSpan.FromSeconds(seconds)).ToWaveProvider16(), path, 128000);
        return path;
    }

    private async Task<NewSongSaver> SaverAsync()
    {
        await _library.SetRootFolderAsync(_music);
        return new NewSongSaver(_library, _scanner, _tracks, _settings);
    }

    private VideoConverter Converter(NewSongSaver saver, ToolLocator? tools = null) =>
        new(saver, tools ?? NoTools(), new FakeRunner(), _settings, _paths, new PassThroughCovers());

    private ToolLocator NoTools() => new(_paths.ToolsDirectory, new FakeRunner(), () => []);

    private static (int Channels, int SampleRate, int Kbps, TimeSpan Duration) Describe(string mp3)
    {
        using var file = TagLib.File.Create(mp3);
        return (file.Properties.AudioChannels, file.Properties.AudioSampleRate, file.Properties.AudioBitrate, file.Properties.Duration);
    }

    [Fact]
    public async Task WindowsConverter_MakesAStereoMp3AtTheChosenBitrate()
    {
        var input = Aac("clip.mp4", 30);
        var output = _temp.Combine("clip.mp3");
        var reports = new List<double>();

        await new MediaFoundationMp3Encoder().EncodeAsync(input, output, 192, new SyncProgress<double>(reports.Add), CancellationToken.None);

        var (channels, rate, kbps, duration) = Describe(output);
        Assert.Equal((2, 44100, 192), (channels, rate, kbps));
        Assert.InRange(duration.TotalSeconds, 29.9, 30.2);
        Assert.Equal(1, reports[^1]);
        Assert.True(reports.Count >= 3, "progress was reported along the way");
    }

    [Fact]
    public async Task SurroundAndOddSampleRates_BecomeStandardStereo()
    {
        var surround = Aac("surround.mp4", 2, channels: 6, rate: 48000);
        var mono = _temp.Combine("mono.wav");
        WaveFileWriter.CreateWaveFile16(mono, new SignalGenerator(22050, 1) { Gain = 0.3 }.Take(TimeSpan.FromSeconds(2)));

        var encoder = new MediaFoundationMp3Encoder();
        await encoder.EncodeAsync(surround, _temp.Combine("surround.mp3"), 256, null, CancellationToken.None);
        await encoder.EncodeAsync(mono, _temp.Combine("mono.mp3"), 256, null, CancellationToken.None);

        Assert.Equal((2, 48000), (Describe(_temp.Combine("surround.mp3")).Channels, Describe(_temp.Combine("surround.mp3")).SampleRate));
        Assert.Equal((2, 44100), (Describe(_temp.Combine("mono.mp3")).Channels, Describe(_temp.Combine("mono.mp3")).SampleRate));
    }

    [Fact]
    public async Task FilesWindowsCantRead_GetAPlainReason()
    {
        var junk = _temp.Combine("junk.mp4");
        File.WriteAllText(junk, "not a video");
        var encoder = new MediaFoundationMp3Encoder();

        var unreadable = await Assert.ThrowsAsync<ImportException>(() => encoder.EncodeAsync(junk, _temp.Combine("a.mp3"), 256, null, CancellationToken.None));
        var missing = await Assert.ThrowsAsync<ImportException>(() => encoder.EncodeAsync(_temp.Combine("gone.mp4"), _temp.Combine("b.mp3"), 256, null, CancellationToken.None));

        Assert.Equal(ImportFailure.Unreadable, unreadable.Reason);
        Assert.Equal(ImportFailure.SourceMissing, missing.Reason);
        Assert.Equal(ImportFailure.NoAudio, MediaFoundationMp3Encoder.Classify(new System.Runtime.InteropServices.COMException("x", unchecked((int)0xC00D36B3))).Reason);
    }

    [Fact]
    public async Task Canceling_StopsTheConversion()
    {
        var input = Aac("long.mp4", 600);
        using var cancel = new CancellationTokenSource();
        var progress = new SyncProgress<double>(f =>
        {
            if (f > 0.05)
            {
                cancel.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new MediaFoundationMp3Encoder().EncodeAsync(input, _temp.Combine("long.mp3"), 256, progress, cancel.Token));
    }

    [Fact]
    public async Task ConvertingAVideo_PutsATaggedMp3InTheMusicFolderAndTheLibrary()
    {
        var saver = await SaverAsync();
        var video = Aac("Kai Rivers - Sunset Drive.mp4", 2);
        var stages = new List<ImportStage>();

        var song = await Converter(saver).ConvertAsync(video, new SyncProgress<ImportProgress>(p => stages.Add(p.Stage)), CancellationToken.None);

        Assert.Equal(Path.Combine(_music, "Kai Rivers - Sunset Drive.mp3"), song.FilePath);
        Assert.Equal(("Sunset Drive", "Kai Rivers"), (song.Title, song.Artist));
        Assert.Same(song, _library.FindTrack(song.FilePath));
        Assert.Single(_tracks.GetAll(), t => t.FilePath == song.FilePath);
        Assert.Equal([ImportStage.Converting, ImportStage.Saving], stages.Distinct());
        using (var file = TagLib.File.Create(song.FilePath))
        {
            Assert.Equal(TagLib.TagTypes.Id3v2, file.TagTypesOnDisk); // one tag, the kind every player reads
            Assert.Equal(3, ((TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2)).Version);
        }

        var again = await Converter(saver).ConvertAsync(video, null, CancellationToken.None);
        Assert.Equal(Path.Combine(_music, "Kai Rivers - Sunset Drive (2).mp3"), again.FilePath); // nothing is overwritten
        Assert.Empty(Directory.GetDirectories(_paths.WorkDirectory)); // scratch files are gone
    }

    [Fact]
    public async Task NewSongs_GoToTheChosenFolderInsideTheMusicFolder()
    {
        var saver = await SaverAsync();
        _settings.NewSongsFolder = "From videos";

        var song = await Converter(saver).ConvertAsync(Aac("Clip.mp4", 1), null, CancellationToken.None);

        Assert.Equal(Path.Combine(_music, "From videos", "Clip.mp3"), song.FilePath);
    }

    [Fact]
    public async Task WithoutAMusicFolder_NothingIsConverted()
    {
        var saver = new NewSongSaver(_library, _scanner, _tracks, new AppSettings());
        var error = await Assert.ThrowsAsync<ImportException>(() => Converter(saver).ConvertAsync(Aac("Clip.mp4", 1), null, CancellationToken.None));
        Assert.Equal(ImportFailure.NoMusicFolder, error.Reason);
        Assert.False(Directory.Exists(_paths.WorkDirectory) && Directory.EnumerateFileSystemEntries(_paths.WorkDirectory).Any());
    }

    [Fact]
    public async Task WithFfmpeg_ItIsUsedWithLameAndItsProgressIsShown()
    {
        Directory.CreateDirectory(_paths.ToolsDirectory);
        File.WriteAllText(Path.Combine(_paths.ToolsDirectory, "ffmpeg.exe"), "stand-in");
        var runner = new FakeRunner
        {
            Handler = (command, output, error) =>
            {
                error("  Duration: 00:00:10.00, start: 0.000000, bitrate: 128 kb/s");
                output("out_time_us=5000000");
                output("progress=continue");
                File.WriteAllText(command.Arguments[^1], "mp3");
                return 0;
            },
        };
        var tools = new ToolLocator(_paths.ToolsDirectory, runner, () => []);
        var converter = new VideoConverter(await SaverAsync(), tools, runner, _settings, _paths, new PassThroughCovers());
        var reports = new List<double>();

        var encoder = converter.ChooseEncoder();
        await encoder.EncodeAsync("in.mkv", _temp.Combine("out.mp3"), 320, new SyncProgress<double>(reports.Add), CancellationToken.None);

        Assert.IsType<FfmpegMp3Encoder>(encoder);
        var arguments = runner.Commands.Single().Arguments;
        Assert.Equal(["libmp3lame", "320k"], [arguments[arguments.ToList().IndexOf("-c:a") + 1], arguments[arguments.ToList().IndexOf("-b:a") + 1]]);
        Assert.Contains(0.5, reports);
    }

    // ---------- Helper programs ----------

    private static byte[] FfmpegZip(params string[] names)
    {
        using var zipData = new MemoryStream();
        using (var zip = new ZipArchive(zipData, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in names)
            {
                using var writer = new StreamWriter(zip.CreateEntry($"ffmpeg-9.1-essentials_build/bin/{name}").Open());
                writer.Write($"pretend {name}");
            }
        }

        return zipData.ToArray();
    }

    [Fact]
    public async Task InstallingATool_ChecksItAgainstThePublishersChecksum()
    {
        var zip = FfmpegZip("ffmpeg.exe", "ffprobe.exe");
        var http = new HttpClient(new StubHandler(new()
        {
            ["/ffmpeg/builds/ffmpeg-release-essentials.zip.sha256"] = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(zip))),
            ["/ffmpeg/builds/ffmpeg-release-essentials.zip"] = zip,
        }));
        var locator = new ToolLocator(_paths.ToolsDirectory, new FakeRunner(), () => []);
        var changed = 0;
        locator.ToolsChanged += (_, _) => changed++;
        var reports = new List<DownloadProgress>();

        await new ToolInstaller(locator, http).InstallAsync(ToolKind.Ffmpeg, new SyncProgress<DownloadProgress>(reports.Add), CancellationToken.None);

        Assert.Equal(locator.OwnPath(ToolKind.Ffmpeg), locator.Find(ToolKind.Ffmpeg));
        Assert.Equal(zip.Length, reports[^1].Received);
        Assert.Equal(1, changed);
        Assert.Equal(["ffmpeg.exe", "ffprobe.exe"], Directory.GetFiles(_paths.ToolsDirectory).Select(f => Path.GetFileName(f)).Order().ToArray()); // no leftovers
    }

    [Fact]
    public async Task ADownloadThatDoesntMatchItsChecksum_IsNotInstalled()
    {
        var http = new HttpClient(new StubHandler(new()
        {
            ["/ffmpeg/builds/ffmpeg-release-essentials.zip.sha256"] = Encoding.ASCII.GetBytes(new string('a', 64)),
            ["/ffmpeg/builds/ffmpeg-release-essentials.zip"] = FfmpegZip("ffmpeg.exe", "ffprobe.exe"),
        }));
        var locator = new ToolLocator(_paths.ToolsDirectory, new FakeRunner(), () => []);

        var error = await Assert.ThrowsAsync<ImportException>(() => new ToolInstaller(locator, http).InstallAsync(ToolKind.Ffmpeg, null, CancellationToken.None));

        Assert.Contains("checksum", error.Message);
        Assert.Null(locator.Find(ToolKind.Ffmpeg));
        Assert.Empty(Directory.GetFiles(_paths.ToolsDirectory));
    }

    [Fact]
    public async Task FfmpegComesOutOfItsZip()
    {
        var bytes = FfmpegZip("ffmpeg.exe", "ffprobe.exe", "ffplay.exe");
        var http = new HttpClient(new StubHandler(new()
        {
            ["/ffmpeg/builds/ffmpeg-release-essentials.zip.sha256"] = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(bytes))),
            ["/ffmpeg/builds/ffmpeg-release-essentials.zip"] = bytes,
        }));
        var locator = new ToolLocator(_paths.ToolsDirectory, new FakeRunner(), () => []);

        await new ToolInstaller(locator, http).InstallAsync(ToolKind.Ffmpeg, null, CancellationToken.None);

        Assert.Equal("pretend ffmpeg.exe", File.ReadAllText(locator.OwnPath(ToolKind.Ffmpeg)));
        Assert.True(File.Exists(Path.Combine(_paths.ToolsDirectory, "ffprobe.exe")));
        Assert.False(File.Exists(Path.Combine(_paths.ToolsDirectory, "ffplay.exe"))); // only what's needed
    }

    [Fact]
    public async Task Tools_AreFoundInAmbertunesFolderFirst_ThenOnThePath()
    {
        var path = Directory.CreateDirectory(_temp.Combine("on-path")).FullName;
        var runner = new FakeRunner
        {
            Handler = (_, output, _) =>
            {
                output("ffmpeg version 9.1-essentials_build-www.gyan.dev Copyright (c) 2000-2026");
                return 0;
            },
        };
        var locator = new ToolLocator(_paths.ToolsDirectory, runner, () => [_temp.Combine("missing"), path]);
        Assert.Null(locator.Find(ToolKind.Ffmpeg));

        File.WriteAllText(Path.Combine(path, "ffmpeg.exe"), "");
        var onPath = await locator.GetAsync(ToolKind.Ffmpeg);
        Assert.Equal((Path.Combine(path, "ffmpeg.exe"), "9.1", false), (onPath!.Path, onPath.Version, onPath.IsOwnCopy));
        await locator.GetAsync(ToolKind.Ffmpeg);
        Assert.Single(runner.Commands); // the version is remembered

        Directory.CreateDirectory(_paths.ToolsDirectory);
        File.WriteAllText(Path.Combine(_paths.ToolsDirectory, "ffmpeg.exe"), "");
        Assert.Equal(locator.OwnPath(ToolKind.Ffmpeg), locator.Find(ToolKind.Ffmpeg));
        Assert.True((await locator.GetAsync(ToolKind.Ffmpeg))!.IsOwnCopy);
    }

    [Fact]
    public async Task RealProcesses_ReportTheirOutput_AndStopWhenCanceled()
    {
        var runner = new ProcessToolRunner();
        var lines = new List<string>();
        var exitCode = await runner.RunAsync(new ToolCommand("cmd.exe", ["/c", "echo", "hello"]), lines.Add, null, CancellationToken.None);
        Assert.Equal((0, "hello"), (exitCode, lines.Single().Trim()));

        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(new ToolCommand("cmd.exe", ["/c", "ping", "-n", "30", "127.0.0.1"]), null, null, cancel.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "the process was stopped, not waited for");
    }
}

internal sealed class FakeRunner : IToolRunner
{
    public List<ToolCommand> Commands { get; } = [];

    public Func<ToolCommand, Action<string>, Action<string>, int>? Handler { get; set; }

    public Task<int> RunAsync(ToolCommand command, Action<string>? output, Action<string>? error, CancellationToken cancellationToken)
    {
        lock (Commands)
        {
            Commands.Add(command);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Handler?.Invoke(command, output ?? (_ => { }), error ?? (_ => { })) ?? 0);
    }
}

internal sealed class PassThroughCovers : ICoverImageProcessor
{
    public byte[]? MakeCover(byte[] image, bool cropToSquare) => image;
}

internal sealed class StubHandler(Dictionary<string, byte[]> files) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(files.TryGetValue(request.RequestUri!.AbsolutePath, out var bytes)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
}
