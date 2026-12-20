using System.Globalization;
using System.IO;
using System.Security;
using System.Windows.Media;
using Microsoft.Win32;

namespace Ambertune.App.Infrastructure;

/// <summary>The colours one accent gives in one theme (the brushes Themes/Dark.xaml and Light.xaml define).</summary>
public sealed record AccentColors(Color Accent, Color Hover, Color Pressed, Color OnAccent, Color RowSelected, Color RowSelectedHover);

/// <summary>An accent to choose in Settings: a preset with its shade for each theme.</summary>
public sealed record AccentPreset(string Key, string Name, Color Dark, Color Light);

/// <summary>
/// The accent colour (Settings › Appearance): gold (the default), a preset, Windows' accent colour, or any colour. The
/// setting is "" (gold), a preset's key ("blue"), "windows", or "#RRGGBB". From one colour come a shade for each theme
/// (light enough to read on the dark theme, dark enough on white), its hover and pressed shades, black or white for
/// text on it (whichever is easier to read), and the selected-row tint.
/// </summary>
public static class AccentPalette
{
    public const string Gold = "";
    public const string Windows = "windows";

    private static readonly Color DarkBackground = Color.FromRgb(0x12, 0x12, 0x14);
    private static readonly Color DarkText = Color.FromRgb(0x16, 0x13, 0x0C);

    /// <summary>The presets, gold first: the profile colours, whose shades already suit both themes.</summary>
    public static readonly IReadOnlyList<AccentPreset> Presets =
    [
        new(Gold, "Gold", Hex("#E8B04B"), Hex("#A16207")),
        new("blue", "Blue", Hex("#8BBEFF"), Hex("#3E74B8")),
        new("red", "Red", Hex("#FF9B93"), Hex("#AE534E")),
        new("green", "Green", Hex("#77D38C"), Hex("#33864B")),
        new("purple", "Purple", Hex("#CFA4FF"), Hex("#835EAB")),
        new("orange", "Orange", Hex("#FFA069"), Hex("#A95A29")),
        new("teal", "Teal", Hex("#49D1D8"), Hex("#018388")),
        new("pink", "Pink", Hex("#FA96C7"), Hex("#A6527D")),
    ];

    public static bool IsGold(string? setting) => string.IsNullOrWhiteSpace(setting) || setting.Trim() == Gold;

    public static bool IsCustom(string? setting) => TryParse(setting, out _);

    /// <summary>The setting tidied: a known preset key, "windows", "#RRGGBB", or "" (gold) for anything else.</summary>
    public static string Normalize(string? setting)
    {
        var value = (setting ?? "").Trim().ToLowerInvariant();
        if (value == Windows || Presets.Any(p => p.Key == value))
        {
            return value;
        }

        return TryParse(value, out var color) ? ToHex(color) : Gold;
    }

    /// <summary>
    /// The colours for <paramref name="setting"/> in the dark or light theme; null for gold, whose hand-picked colours
    /// are the themes' own.
    /// </summary>
    public static AccentColors? For(string? setting, bool dark)
    {
        var value = Normalize(setting);
        if (value == Gold)
        {
            return null;
        }

        Color darkShade, lightShade;
        if (Presets.FirstOrDefault(p => p.Key == value) is { } preset)
        {
            (darkShade, lightShade) = (preset.Dark, preset.Light);
        }
        else
        {
            var picked = value == Windows ? WindowsAccent() : TryParse(value, out var color) ? color : (Color?)null;
            if (picked is not { } chosen)
            {
                return null; // no Windows accent to read: gold
            }

            (darkShade, lightShade) = Shades(chosen);
        }

        return Build(dark ? darkShade : lightShade, darkShade, dark);
    }

    /// <summary>The accent as shown in the theme (for swatches): gold's own shades for gold.</summary>
    public static Color Shown(string? setting, bool dark) =>
        For(setting, dark)?.Accent ?? (dark ? Presets[0].Dark : Presets[0].Light);

    /// <summary>The colour behind a setting, before it is fitted to a theme (the custom colour, Windows' accent, the preset's dark shade).</summary>
    public static Color Base(string? setting)
    {
        var value = Normalize(setting);
        if (Presets.FirstOrDefault(p => p.Key == value) is { } preset)
        {
            return preset.Dark;
        }

        if (value == Windows)
        {
            return WindowsAccent() ?? Presets[0].Dark;
        }

        return TryParse(value, out var color) ? color : Presets[0].Dark;
    }

    /// <summary>Windows' accent colour (Settings › Personalization › Colors), or null when it can't be read.</summary>
    public static Color? WindowsAccent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
            {
                var value = unchecked((uint)abgr);
                return Color.FromRgb((byte)(value & 0xFF), (byte)((value >> 8) & 0xFF), (byte)((value >> 16) & 0xFF));
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
        }

        return null;
    }

    /// <summary>"#RRGGBB" (or "RRGGBB", "#RGB") → the colour.</summary>
    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        var hex = (text ?? "").Trim().TrimStart('#');
        if (hex.Length == 3)
        {
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        }

        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return false;
        }

        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>A colour of the given hue (0–360), as colourful and as light as the presets.</summary>
    public static Color FromHue(double hue) => FromHsl(hue, 0.85, 0.62);

    public static double HueOf(Color color) => ToHsl(color).H;

    /// <summary>How much lighter the lighter colour is (WCAG contrast ratio, 1–21).</summary>
    public static double Contrast(Color a, Color b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    // A picked colour → a shade for the dark theme (lightened until it reads well on the dark background) and one for
    // the light theme (darkened until it reads on white). Hue and colourfulness stay.
    private static (Color Dark, Color Light) Shades(Color picked)
    {
        var (h, s, l) = ToHsl(picked);
        var dark = picked;
        for (var light = l; Contrast(dark, DarkBackground) < 6.0 && light < 0.95; light += 0.01)
        {
            dark = FromHsl(h, s, light);
        }

        var onWhite = picked;
        for (var light = l; Contrast(onWhite, Colors.White) < 4.5 && light > 0.05; light -= 0.01)
        {
            onWhite = FromHsl(h, s, light);
        }

        return (dark, onWhite);
    }

    private static AccentColors Build(Color accent, Color darkShade, bool dark)
    {
        var (h, s, l) = ToHsl(accent);
        Color hover, pressed;
        if (dark && l + 0.08 <= 0.92)
        {
            (hover, pressed) = (FromHsl(h, s, l + 0.08), FromHsl(h, s, Math.Max(0.05, l - 0.08)));
        }
        else
        {
            // The light theme, or a colour too light to get lighter: hover and pressed go darker, pressed more.
            (hover, pressed) = (FromHsl(h, s, Math.Max(0.04, l - 0.05)), FromHsl(h, s, Math.Max(0.03, l - 0.10)));
        }

        var onAccent = Contrast(accent, DarkText) >= Contrast(accent, Colors.White) ? DarkText : Colors.White;

        // Selected rows: the accent's bright shade over the background, faint (as the gold ones: #3D3526 / #F7E9CC). On
        // white, a colour too light to show (white, pale grey) tints with its darker shade instead.
        var background = dark ? DarkBackground : Colors.White;
        var source = dark || Contrast(darkShade, Colors.White) >= 1.4 ? darkShade : accent;
        var row = Tint(background, source, dark ? 0.21 : 0.28, 1.15);
        var rowHover = Tint(background, source, dark ? 0.27 : 0.40, 1.28);
        return new AccentColors(accent, hover, pressed, onAccent, row, rowHover);
    }

    // The background with some of the colour in it, at least enough to tell it from the background.
    private static Color Tint(Color background, Color color, double amount, double minContrast)
    {
        var tint = Mix(background, color, amount);
        while (Contrast(tint, background) < minContrast && amount < 0.6)
        {
            amount += 0.02;
            tint = Mix(background, color, amount);
        }

        return tint;
    }

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var x = v / 255.0;
            return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static Color Hex(string hex) => TryParse(hex, out var color) ? color : Colors.Gold;

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        if (max - min < 1e-9)
        {
            return (0, 0, l);
        }

        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360 / 360;
        if (s <= 0)
        {
            var grey = (byte)Math.Round(l * 255);
            return Color.FromRgb(grey, grey, grey);
        }

        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        double Hue(double t)
        {
            t = t < 0 ? t + 1 : t > 1 ? t - 1 : t;
            return t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }

        return Color.FromRgb((byte)Math.Round(Hue(h + 1.0 / 3) * 255), (byte)Math.Round(Hue(h) * 255), (byte)Math.Round(Hue(h - 1.0 / 3) * 255));
    }
}
