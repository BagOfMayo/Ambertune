using Ambertune.Core.Import;
using Ambertune.Core.Import.Conversion;
using Ambertune.Core.Import.Tools;

namespace Ambertune.Core.Tests;

/// <summary>The text handling of Video to MP3: FFmpeg's output, checksums, file names.</summary>
public sealed class ImportParsingTests
{
    [Fact]
    public void ToolVersions_AreRead()
    {
        Assert.Equal("9.1", ToolLocator.ParseVersion(ToolKind.Ffmpeg, ["ffmpeg version 9.1-essentials_build-www.gyan.dev Copyright (c) 2000-2026"]));
        Assert.Equal("8.0.1", ToolLocator.ParseVersion(ToolKind.Ffmpeg, ["ffmpeg version n8.0.1 Copyright (c) 2000-2025"]));
        Assert.Null(ToolLocator.ParseVersion(ToolKind.Ffmpeg, ["'ffmpeg' is not recognized as a command"]));
    }

    [Fact]
    public void Checksums_AreFoundForTheRightFile()
    {
        var a = new string('a', 64);
        var b = new string('b', 64);
        Assert.Equal(b, ToolInstaller.FindChecksum($"{a}  ffmpeg-release-full.zip\n{b}  ffmpeg-release-essentials.zip\n", "ffmpeg-release-essentials.zip"));
        Assert.Equal(a, ToolInstaller.FindChecksum(a.ToUpperInvariant() + "\n", "ffmpeg-release-essentials.zip"));
        Assert.Equal(a, ToolInstaller.FindChecksum($"Algorithm : SHA256\r\nHash      : {a.ToUpperInvariant()}\r\nPath      : C:\\ffmpeg.zip", "ffmpeg.zip"));
        Assert.Null(ToolInstaller.FindChecksum($"{a}  other.zip\n{b}  another.zip", "ffmpeg-release-essentials.zip"));
    }

    [Fact]
    public void FfmpegOutput_IsRead()
    {
        Assert.Equal(new TimeSpan(0, 0, 3, 21, 450), FfmpegMp3Encoder.ParseDuration("  Duration: 00:03:21.45, start: 0.000000, bitrate: 1411 kb/s"));
        Assert.Null(FfmpegMp3Encoder.ParseDuration("  Duration: N/A, bitrate: N/A"));
        Assert.Equal(TimeSpan.FromSeconds(12.5), FfmpegMp3Encoder.ParseProgressTime("out_time_us=12500000"));
        Assert.Null(FfmpegMp3Encoder.ParseProgressTime("out_time_us=N/A"));
        Assert.Equal(ImportFailure.NoAudio, FfmpegMp3Encoder.Classify(["Stream map '0:a:0' matches no streams."]).Reason);
        Assert.Equal(ImportFailure.SourceMissing, FfmpegMp3Encoder.Classify(["C:\\v.mp4: No such file or directory"]).Reason);
        Assert.Equal(ImportFailure.Unreadable, FfmpegMp3Encoder.Classify(["C:\\v.mp4: Invalid data found when processing input"]).Reason);
    }

    [Theory]
    [InlineData("Kai Rivers - Ocean Drive", "Kai Rivers - Ocean Drive")]
    [InlineData("AC/DC - Back In Black", "AC-DC - Back In Black")]
    [InlineData("What? Why: \"Now\" <live> *", "What Why- 'Now' live")]
    [InlineData("  ...  ", "Song")]
    [InlineData("CON", "CON (song)")]
    [InlineData("nul.txt", "nul.txt (song)")]
    public void FileNames_AreMadeSafe(string name, string expected) => Assert.Equal(expected, SongFiles.SafeName(name));

    [Fact]
    public void LongNames_AreShortened() => Assert.Equal(120, SongFiles.SafeName(new string('x', 300)).Length);

    [Fact]
    public void TheFolderForNewSongs_StaysInsideTheMusicFolder()
    {
        Assert.Equal(@"D:\Music", NewSongSaver.ResolveFolder(@"D:\Music", null));
        Assert.Equal(@"D:\Music\From videos", NewSongSaver.ResolveFolder(@"D:\Music", "From videos"));
        Assert.Equal(@"D:\Music", NewSongSaver.ResolveFolder(@"D:\Music", @"..\Elsewhere"));
        Assert.Equal(@"From videos\2026", NewSongSaver.RelativeFolder(@"D:\Music", @"D:\Music\From videos\2026"));
        Assert.Equal("", NewSongSaver.RelativeFolder(@"D:\Music\", @"D:\Music"));
        Assert.Null(NewSongSaver.RelativeFolder(@"D:\Music", @"D:\Music2\New"));
        Assert.Null(NewSongSaver.RelativeFolder(@"D:\Music", @"C:\Users"));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(11)]
    public void SurroundMixdown_CanNotClip(int channels)
    {
        var (left, right) = StereoDownmixSampleProvider.Weights(channels);
        Assert.InRange(left.Sum(), 0.99f, 1.01f);
        Assert.InRange(right.Sum(), 0.99f, 1.01f);
        if (channels == 6)
        {
            Assert.Equal(0f, left[3]); // the low-frequency channel is left out
            Assert.Equal(left[2], right[2]); // the centre goes equally into both sides
        }
    }

    [Theory]
    [InlineData(100, 128)]
    [InlineData(200, 192)]
    [InlineData(256, 256)]
    [InlineData(999, 320)]
    public void Bitrates_SnapToSupportedOnes(int asked, int used) => Assert.Equal(used, Mp3Quality.Normalize(asked));
}
