using NAudio.Wave;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

public class WaveformTests
{
    [Fact]
    public void Slice_MakesTheLoudestSliceOne_AndKeepsTheShape()
    {
        var blocks = new List<float>();
        blocks.AddRange(Enumerable.Repeat(0.1f, 50)); // quiet first half
        blocks.AddRange(Enumerable.Repeat(0.4f, 50)); // loud second half

        var levels = Waveform.Slice(blocks, 10)!;

        Assert.Equal(10, levels.Length);
        Assert.All(levels.Take(5), l => Assert.Equal(0.25f, l, 3));
        Assert.All(levels.Skip(5), l => Assert.Equal(1f, l, 3));
    }

    [Fact]
    public void Slice_FewerBlocksThanSlices_StillFillsEverySlice()
    {
        var levels = Waveform.Slice([0.2f, 0.5f, 0.1f], 9)!;

        Assert.Equal(9, levels.Length);
        Assert.All(levels, l => Assert.InRange(l, 0.19f, 1f));
        Assert.Equal(1f, levels[4], 3);
    }

    [Fact]
    public void Slice_NothingOrSilence_IsNull()
    {
        Assert.Null(Waveform.Slice([], 10));
        Assert.Null(Waveform.Slice([0f, 0f, 0f], 10));
    }

    [Fact]
    public void Shape_FollowsTheLoudness_OfAStereoSong()
    {
        // 4 seconds at 8 kHz, stereo: silent, then a tone at half volume, then full volume, then silent.
        const int rate = 8000;
        var samples = new List<float>();
        foreach (var amplitude in new[] { 0f, 0.5f, 1f, 0f })
        {
            for (var i = 0; i < rate; i++)
            {
                var s = amplitude * (float)Math.Sin(2 * Math.PI * 440 * i / rate);
                samples.Add(s);
                samples.Add(s);
            }
        }

        var levels = Waveform.Shape(new FakeSamples(samples.ToArray(), rate, 2))!;

        Assert.Equal(Waveform.Bars, levels.Length);
        var quarter = Waveform.Bars / 4;
        Assert.True(levels[quarter / 2] < 0.01f);                      // silence
        Assert.InRange(levels[quarter + quarter / 2], 0.47f, 0.53f);   // half volume (a tone's slices differ a little)
        Assert.InRange(levels[2 * quarter + quarter / 2], 0.96f, 1f);  // full volume
        Assert.True(levels[3 * quarter + quarter / 2] < 0.01f);        // silence
    }

    [Fact]
    public void Read_AFileThatIsNotThere_IsNull() =>
        Assert.Null(Waveform.Read(Path.Combine(Path.GetTempPath(), "no-such-song-" + Guid.NewGuid() + ".mp3")));

    private sealed class FakeSamples(float[] data, int rate, int channels) : ISampleProvider
    {
        private int _position;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);

        public int Read(Span<float> buffer)
        {
            var n = Math.Min(buffer.Length, data.Length - _position);
            data.AsSpan(_position, n).CopyTo(buffer);
            _position += n;
            return n;
        }
    }
}
