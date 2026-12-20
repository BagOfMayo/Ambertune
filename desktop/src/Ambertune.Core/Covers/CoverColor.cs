namespace Ambertune.Core.Covers;

/// <summary>A colour, 0-255 per channel.</summary>
public readonly record struct Rgb(byte R, byte G, byte B);

/// <summary>
/// A cover's main colour, for the glow behind the player bar's cover and on a song's page: the colour most of the
/// picture has, with colourful parts counting more than gray, black or white ones (a red sleeve on a black background
/// glows red); a picture that's all gray gives its gray.
/// </summary>
public static class CoverColor
{
    /// <summary>The picture's main colour, from 32-bit BGRA pixels; null for a picture with no visible pixels.</summary>
    public static Rgb? Prominent(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        // Colours in 8 levels per channel (512 groups); each group remembers the sum of its pixels.
        var count = new int[512];
        var sumR = new long[512];
        var sumG = new long[512];
        var sumB = new long[512];
        long allR = 0, allG = 0, allB = 0, all = 0;
        for (var y = 0; y < height; y++)
        {
            var row = bgra.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var b = row[x * 4];
                var g = row[x * 4 + 1];
                var r = row[x * 4 + 2];
                if (row[x * 4 + 3] < 128)
                {
                    continue; // see-through
                }

                var group = (r >> 5 << 6) | (g >> 5 << 3) | (b >> 5);
                count[group]++;
                sumR[group] += r;
                sumG[group] += g;
                sumB[group] += b;
                allR += r;
                allG += g;
                allB += b;
                all++;
            }
        }

        if (all == 0)
        {
            return null;
        }

        var best = -1;
        var bestScore = 0d;
        for (var group = 0; group < 512; group++)
        {
            if (count[group] == 0)
            {
                continue;
            }

            var color = new Rgb((byte)(sumR[group] / count[group]), (byte)(sumG[group] / count[group]), (byte)(sumB[group] / count[group]));
            var (_, saturation, value) = ToHsv(color);

            // Colourful counts more; near-black and near-white count little (backgrounds, text).
            var score = count[group] * (0.1 + saturation) * (value < 0.12 ? 0.15 : value > 0.95 && saturation < 0.08 ? 0.3 : 1);
            if (score > bestScore)
            {
                bestScore = score;
                best = group;
            }
        }

        // A small colourful spot doesn't win over a picture that's nearly all one gray: it needs a fair share.
        if (best >= 0 && count[best] >= all / 50)
        {
            return new Rgb((byte)(sumR[best] / count[best]), (byte)(sumG[best] / count[best]), (byte)(sumB[best] / count[best]));
        }

        return new Rgb((byte)(allR / all), (byte)(allG / all), (byte)(allB / all));
    }

    /// <summary>
    /// The colour made right for a glow behind text: not too dark to see on the dark theme, not too pale on the light
    /// one (the hue and most of the saturation stay).
    /// </summary>
    public static Rgb ForGlow(Rgb color, bool darkTheme)
    {
        var (hue, saturation, value) = ToHsv(color);
        value = darkTheme ? Math.Clamp(value, 0.45, 0.8) : Math.Clamp(value, 0.55, 0.85);
        if (saturation > 0.1)
        {
            saturation = Math.Max(saturation, 0.35); // a faint tint reads as gray once see-through
        }

        return FromHsv(hue, saturation, value);
    }

    /// <summary>Hue 0-360, saturation and value 0-1.</summary>
    public static (double Hue, double Saturation, double Value) ToHsv(Rgb color)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        var hue = delta == 0 ? 0
            : max == r ? 60 * (((g - b) / delta % 6 + 6) % 6)
            : max == g ? 60 * ((b - r) / delta + 2)
            : 60 * ((r - g) / delta + 4);
        return (hue, max == 0 ? 0 : delta / max, max);
    }

    public static Rgb FromHsv(double hue, double saturation, double value)
    {
        var c = value * saturation;
        var x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = value - c;
        var (r, g, b) = (hue % 360) switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return new Rgb(Byte(r + m), Byte(g + m), Byte(b + m));
    }
}
