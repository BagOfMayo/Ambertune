using System.Security.Cryptography;
using Ambertune.Core.Library;

namespace Ambertune.Core.Tests;

/// <summary>The audio fingerprint: the same whatever the tags say, different when the sound is.</summary>
public sealed class AudioHashTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(".mp3")]
    [InlineData(".m4a")]
    [InlineData(".wav")]
    [InlineData(".flac")]
    [InlineData(".aiff")]
    [InlineData(".wma")]
    public void TagsAndCovers_LeaveTheFingerprintAsItIs(string extension)
    {
        var path = _temp.Combine("song" + extension);
        TestAudio.Write(path, TimeSpan.FromSeconds(2));
        var original = AudioHash.Compute(path);
        var size = new FileInfo(path).Length;

        TestAudio.Tag(path, title: "Song", artist: "Artist", album: "Album", track: 3);
        Assert.Equal(original, AudioHash.Compute(path));

        TestAudio.Tag(path, title: new string('x', 3000), cover: TestAudio.TinyPng, albumArtist: "Band");
        Assert.NotEqual(size, new FileInfo(path).Length); // the tags really are in the file
        Assert.Equal(original, AudioHash.Compute(path));

        TagWriter.WriteTags(path, new TagChanges { Title = "Short", Genre = "Pop" }); // as Ambertune saves song info
        Assert.Equal(original, AudioHash.Compute(path));
    }

    [Theory]
    [InlineData(".mp3")]
    [InlineData(".m4a")]
    [InlineData(".wav")]
    [InlineData(".flac")]
    [InlineData(".aiff")]
    [InlineData(".wma")]
    public void OneByteOfSoundChanged_ChangesTheFingerprint(string extension)
    {
        var path = _temp.Combine("song" + extension);
        TestAudio.Write(path, TimeSpan.FromSeconds(2));
        TestAudio.Tag(path, title: "Song", cover: TestAudio.TinyPng);
        var original = AudioHash.Compute(path);

        using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
        {
            var (start, length) = AudioHash.AudioRegions(stream)!.Last();
            stream.Position = start + length / 2;
            var value = stream.ReadByte();
            stream.Position = start + length / 2;
            stream.WriteByte((byte)(value ^ 0x5A));
        }

        Assert.NotEqual(original, AudioHash.Compute(path));
    }

    [Fact]
    public void ACopyWithOtherTags_HasTheSameFingerprint_AnotherRecordingAnother()
    {
        var song = _temp.Combine("a.mp3");
        var other = _temp.Combine("b.mp3");
        var copy = _temp.Combine("c.mp3");
        TestAudio.WriteMp3(song, TimeSpan.FromSeconds(2), 440);
        TestAudio.WriteMp3(other, TimeSpan.FromSeconds(2), 660);
        File.Copy(song, copy);
        TestAudio.Tag(copy, title: "A copy with other tags", artist: "Someone", cover: TestAudio.TinyPng);

        Assert.Equal(AudioHash.Compute(song), AudioHash.Compute(copy));
        Assert.NotEqual(AudioHash.Compute(song), AudioHash.Compute(other));
    }

    [Fact]
    public void Mp3TagsAtTheEnd_AreLeftOutToo()
    {
        var path = _temp.Combine("song.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(2));
        var original = AudioHash.Compute(path);

        using (var file = TagLib.File.Create(path))
        {
            file.GetTag(TagLib.TagTypes.Id3v1, true).Title = "Old style";
            file.GetTag(TagLib.TagTypes.Ape, true).Title = "APE";
            file.Save();
        }

        var bytes = File.ReadAllBytes(path);
        Assert.Equal("TAG"u8.ToArray(), bytes[^128..^125]);
        Assert.Contains("APETAGEX", System.Text.Encoding.ASCII.GetString(bytes));
        Assert.Equal(original, AudioHash.Compute(path));

        using (var file = TagLib.File.Create(path))
        {
            file.RemoveTags(TagLib.TagTypes.AllTags);
            file.Save();
        }

        Assert.Equal(original, AudioHash.Compute(path));
    }

    [Fact]
    public void ZeroBytesBetweenTheTagAndTheSound_DontCount()
    {
        // A tag editor may take such zero bytes into the tag's padding.
        var source = _temp.Combine("source.mp3");
        TestAudio.WriteMp3(source, TimeSpan.FromSeconds(1));
        var sound = File.ReadAllBytes(source);
        var spaced = _temp.Combine("spaced.mp3");
        var padded = _temp.Combine("padded.mp3");
        File.WriteAllBytes(spaced, [.. EmptyId3v2(100), .. new byte[50], .. sound]);
        File.WriteAllBytes(padded, [.. EmptyId3v2(150), .. sound]);

        Assert.Equal(AudioHash.Compute(source), AudioHash.Compute(spaced));
        Assert.Equal(AudioHash.Compute(source), AudioHash.Compute(padded));
    }

    [Fact]
    public void RawAac_TagsLeaveItAsItIs_TheSoundChangesIt()
    {
        var path = _temp.Combine("song.aac");
        WriteAdts(path, seed: 1);
        var original = AudioHash.Compute(path);

        TestAudio.Tag(path, title: "Song", artist: "Artist", cover: TestAudio.TinyPng);
        Assert.StartsWith("ID3", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path), 0, 3));
        Assert.Equal(original, AudioHash.Compute(path));

        var other = _temp.Combine("other.aac");
        WriteAdts(other, seed: 2);
        Assert.NotEqual(original, AudioHash.Compute(other));
    }

    [Theory]
    [InlineData("noise")]
    [InlineData("flac with a broken header")]
    [InlineData("mp4 without sound")]
    public void AFileOfAnUnknownLayout_IsFingerprintedWhole(string kind)
    {
        var bytes = new byte[5000];
        new Random(7).NextBytes(bytes);
        bytes[0] = 1;
        if (kind == "flac with a broken header")
        {
            "fLaC"u8.CopyTo(bytes);
            bytes[4] = 0x00; // a metadata block that claims to run past the end of the file
            bytes[5] = 0xFF;
        }
        else if (kind == "mp4 without sound")
        {
            bytes = [0, 0, 0, 16, .. "ftypM4A "u8, 0, 0, 0, 0, 0, 0, 0, 12, .. "moov"u8, 1, 2, 3, 4];
        }

        var path = _temp.Combine("odd.mp3");
        File.WriteAllBytes(path, bytes);

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), AudioHash.Compute(path));
    }

    // An ID3v2.4 tag of only padding, `size` bytes long (plus its 10-byte header).
    private static byte[] EmptyId3v2(int size) =>
        [.. "ID3"u8, 4, 0, 0, (byte)(size >> 21 & 0x7F), (byte)(size >> 14 & 0x7F), (byte)(size >> 7 & 0x7F), (byte)(size & 0x7F), .. new byte[size]];

    // Raw AAC: ADTS frames (7-byte headers: AAC LC, 44.1 kHz, stereo) around pseudo-random payloads.
    private static void WriteAdts(string path, int seed)
    {
        var random = new Random(seed);
        using var file = File.Create(path);
        for (var i = 0; i < 200; i++)
        {
            var payload = new byte[200];
            random.NextBytes(payload);
            var length = 7 + payload.Length;
            file.Write([0xFF, 0xF1, 0x50, (byte)(0x80 | (length >> 11)), (byte)(length >> 3), (byte)(((length & 7) << 5) | 0x1F), 0xFC]);
            file.Write(payload);
        }
    }
}
