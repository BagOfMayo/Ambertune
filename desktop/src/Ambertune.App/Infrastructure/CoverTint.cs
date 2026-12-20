using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ambertune.App.Controls;
using Ambertune.Core.Covers;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Set <c>CoverTint.CoverId</c> on an icon (a TextBlock): it takes the cover's main colour (made light or dark enough to
/// stand out on the theme's background); with no cover, or with Settings › Appearance › "Playlist icons" off, it keeps
/// its usual colour. The playlists in the side panel and the top bar show their icon this way instead of a tiny cover.
/// </summary>
public static class CoverTint
{
    public static readonly DependencyProperty CoverIdProperty = DependencyProperty.RegisterAttached(
        "CoverId", typeof(string), typeof(CoverTint), new PropertyMetadata(null, (d, _) => Update(d as TextBlock)));

    // The icons with a cover id, to colour again (or not) when the setting changes.
    private static readonly List<WeakReference<TextBlock>> Icons = [];

    /// <summary>Playlist icons take their cover's colour (Settings › Appearance › Colour from the cover › Playlist icons).</summary>
    public static bool IsOn { get; private set; } = true;

    public static string? GetCoverId(TextBlock text) => (string?)text.GetValue(CoverIdProperty);

    public static void SetCoverId(TextBlock text, string? value) => text.SetValue(CoverIdProperty, value);

    /// <summary>Takes the switch from the settings, and colours the icons shown now again.</summary>
    public static void Apply(Core.Settings.AppSettings settings)
    {
        var on = settings.CoverColours && settings.TintPlaylistIcons; // under "Use colour from the cover"
        if (IsOn == on)
        {
            return;
        }

        IsOn = on;
        Icons.RemoveAll(icon => !icon.TryGetTarget(out _));
        foreach (var icon in Icons.ToList())
        {
            if (icon.TryGetTarget(out var text))
            {
                Update(text);
            }
        }
    }

    private static async void Update(TextBlock? text)
    {
        if (text is null)
        {
            return;
        }

        if (!Icons.Any(icon => icon.TryGetTarget(out var known) && ReferenceEquals(known, text)))
        {
            Icons.RemoveAll(icon => !icon.TryGetTarget(out _));
            Icons.Add(new WeakReference<TextBlock>(text));
        }

        var coverId = GetCoverId(text);
        if (!IsOn || coverId is not { Length: > 0 })
        {
            Plain(text);
            return;
        }

        var color = await CoverGlow.ColorOfAsync(coverId);
        if (!Equals(GetCoverId(text), coverId) || !IsOn)
        {
            return; // changed meanwhile
        }

        if (color is not { } rgb)
        {
            Plain(text);
            return;
        }

        var (r, g, b) = Readable(rgb, IsDarkTheme());
        var brush = new SolidColorBrush(Color.FromRgb((byte)Math.Round(r), (byte)Math.Round(g), (byte)Math.Round(b)));
        brush.Freeze();
        text.Foreground = brush;
    }

    private static void Plain(TextBlock text)
    {
        text.ClearValue(TextBlock.ForegroundProperty);
    }

    private static bool IsDarkTheme() =>
        Application.Current?.TryFindResource("WindowBackgroundBrush") is SolidColorBrush { Color: var c } && (c.R + c.G + c.B) / 3 < 128;

    /// <summary>The colour, mixed toward white (dark theme) or black (light theme) until it stands out.</summary>
    private static (double R, double G, double B) Readable(Rgb rgb, bool dark)
    {
        double r = rgb.R, g = rgb.G, b = rgb.B;
        double Lightness() => (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255;
        for (var i = 0; i < 10 && (dark ? Lightness() < 0.45 : Lightness() > 0.55); i++)
        {
            var target = dark ? 255 : 0;
            r += (target - r) * 0.18;
            g += (target - g) * 0.18;
            b += (target - b) * 0.18;
        }

        return (r, g, b);
    }
}
