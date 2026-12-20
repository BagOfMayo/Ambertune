using Ambertune.Core.Covers;

namespace Ambertune.Core.Tests;

/// <summary>A cover's main colour, for the glow behind the player bar's cover and on a song's page.</summary>
public sealed class CoverColorTests
{
    // A picture of width × height pixels, painted by (x, y) → colour (BGRA, opaque unless said).
    private static (byte[] Pixels, int Stride) Picture(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> paint)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b, a) = paint(x, y);
                var i = y * stride + x * 4;
                pixels[i] = b;
                pixels[i + 1] = g;
                pixels[i + 2] = r;
                pixels[i + 3] = a;
            }
        }

        return (pixels, stride);
    }

    private static Rgb? Of(int width, int height, Func<int, int, (byte, byte, byte, byte)> paint)
    {
        var (pixels, stride) = Picture(width, height, paint);
        return CoverColor.Prominent(pixels, width, height, stride);
    }

    [Fact]
    public void OneColour_IsThatColour()
    {
        Assert.Equal(new Rgb(30, 120, 200), Of(10, 10, (_, _) => (30, 120, 200, 255)));
    }

    [Fact]
    public void AColourfulSleeveOnBlack_GlowsInItsColour()
    {
        // 70% black, 30% red.
        var color = Of(10, 10, (x, _) => x < 7 ? ((byte)5, (byte)5, (byte)5, (byte)255) : ((byte)220, (byte)30, (byte)40, (byte)255));

        Assert.Equal(new Rgb(220, 30, 40), color);
    }

    [Fact]
    public void ColourfulBeatsGray_ButATinySpotDoesNot()
    {
        // Half gray, half green: green.
        Assert.Equal(new Rgb(40, 180, 60), Of(10, 10, (x, _) => x < 5 ? ((byte)128, (byte)128, (byte)128, (byte)255) : ((byte)40, (byte)180, (byte)60, (byte)255)));

        // A gray picture with one blue pixel in 1,600: the gray (the average).
        var gray = Of(40, 40, (x, y) => x == 0 && y == 0 ? ((byte)0, (byte)0, (byte)255, (byte)255) : ((byte)120, (byte)120, (byte)120, (byte)255));
        Assert.NotNull(gray);
        Assert.InRange(gray.Value.R, 118, 122);
        Assert.InRange(gray.Value.B, 118, 125);
    }

    [Fact]
    public void SeeThroughPixels_DontCount_AllSeeThroughIsNone()
    {
        Assert.Equal(new Rgb(200, 100, 0), Of(10, 10, (x, _) => x < 8 ? ((byte)0, (byte)0, (byte)255, (byte)0) : ((byte)200, (byte)100, (byte)0, (byte)255)));
        Assert.Null(Of(4, 4, (_, _) => (255, 0, 0, 0)));
    }

    [Fact]
    public void ForGlow_KeepsTheHue_NotTooDarkOrPale()
    {
        var darkRed = new Rgb(60, 5, 5);
        var dark = CoverColor.ForGlow(darkRed, darkTheme: true);
        var (hue, _, value) = CoverColor.ToHsv(dark);
        Assert.InRange(hue, 0, 5);
        Assert.InRange(value, 0.44, 0.81); // bright enough to see on the dark theme

        var paleBlue = new Rgb(200, 215, 240); // a faint blue (saturation 0.17)
        var light = CoverColor.ForGlow(paleBlue, darkTheme: false);
        var (lightHue, saturation, lightValue) = CoverColor.ToHsv(light);
        Assert.InRange(lightHue, 210, 225);
        Assert.InRange(lightValue, 0.54, 0.86);
        Assert.True(saturation >= 0.34, $"saturation {saturation}"); // a faint tint gets stronger

        var gray = CoverColor.ForGlow(new Rgb(128, 128, 128), darkTheme: true);
        Assert.Equal(gray.R, gray.G);
        Assert.Equal(gray.G, gray.B); // gray stays gray
    }

    [Fact]
    public void Hsv_RoundTrips()
    {
        foreach (var color in new[] { new Rgb(255, 0, 0), new Rgb(0, 255, 0), new Rgb(0, 0, 255), new Rgb(12, 200, 99), new Rgb(250, 250, 10), new Rgb(0, 0, 0) })
        {
            var (h, s, v) = CoverColor.ToHsv(color);
            Assert.Equal(color, CoverColor.FromHsv(h, s, v));
        }
    }
}
