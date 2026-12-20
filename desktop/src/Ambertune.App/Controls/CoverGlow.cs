using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Ambertune.App.Infrastructure;
using Ambertune.Core;
using Ambertune.Core.Covers;

namespace Ambertune.App.Controls;

/// <summary>Where a cover glow is; Settings › Appearance turns each place on or off.</summary>
public enum GlowPlace
{
    PlayerBar,
    SongPage,
    AlbumPage,
    PlaylistPage,
    ArtistPage,

    /// <summary>The playing song's row in a song list, a playlist or the queue.</summary>
    PlayingSong,
    MiniPlayer,

    /// <summary>Behind the big cover of the song playing (left of the page).</summary>
    BigCover,
}

/// <summary>
/// A gradient in a cover's main colour (<see cref="CoverColor"/>): strong at <see cref="StartPoint"/>, fading towards
/// <see cref="EndPoint"/>. Behind the player bar's cover and the top of a song's page; Settings › Appearance turns it
/// off (<see cref="IsOn"/>). A new song's colour fades in.
/// </summary>
public class CoverGlow : Border
{
    public static readonly DependencyProperty PlaceProperty = DependencyProperty.Register(
        nameof(Place), typeof(GlowPlace), typeof(CoverGlow), new PropertyMetadata(GlowPlace.PlayerBar, (d, _) => ((CoverGlow)d).Update()));

    public static readonly DependencyProperty CoverIdProperty = DependencyProperty.Register(
        nameof(CoverId), typeof(string), typeof(CoverGlow), new PropertyMetadata(null, (d, _) => ((CoverGlow)d).Update()));

    /// <summary>How see-through the colour is where it starts (0-1).</summary>
    public static readonly DependencyProperty StrengthProperty = DependencyProperty.Register(
        nameof(Strength), typeof(double), typeof(CoverGlow), new PropertyMetadata(0.35, (d, _) => ((CoverGlow)d).Update()));

    /// <summary>How see-through it is where it ends (0 = gone).</summary>
    public static readonly DependencyProperty EndStrengthProperty = DependencyProperty.Register(
        nameof(EndStrength), typeof(double), typeof(CoverGlow), new PropertyMetadata(0d, (d, _) => ((CoverGlow)d).Update()));

    /// <summary>Where along the gradient (0-1) it has faded to <see cref="EndStrength"/>.</summary>
    public static readonly DependencyProperty FadeProperty = DependencyProperty.Register(
        nameof(Fade), typeof(double), typeof(CoverGlow), new PropertyMetadata(1d, (d, _) => ((CoverGlow)d).Layout()));

    public static readonly DependencyProperty StartPointProperty = DependencyProperty.Register(
        nameof(StartPoint), typeof(Point), typeof(CoverGlow), new PropertyMetadata(new Point(0, 0.5), (d, _) => ((CoverGlow)d).Layout()));

    /// <summary>
    /// Whether a new colour fades in (the player bar, pages). Off for song-list rows: rows are reused for other songs
    /// while scrolling, and a fade there would show the playing song's colour on another song for a moment.
    /// </summary>
    public static readonly DependencyProperty AnimateProperty = DependencyProperty.Register(
        nameof(Animate), typeof(bool), typeof(CoverGlow), new PropertyMetadata(true));

    public static readonly DependencyProperty EndPointProperty = DependencyProperty.Register(
        nameof(EndPoint), typeof(Point), typeof(CoverGlow), new PropertyMetadata(new Point(1, 0.5), (d, _) => ((CoverGlow)d).Layout()));

    private static readonly Dictionary<string, Rgb?> Colors = new(StringComparer.Ordinal); // per cover (ids name their content)
    private static readonly HashSet<GlowPlace> Off = [];

    private readonly GradientStop _start = new(System.Windows.Media.Colors.Transparent, 0);
    private readonly GradientStop _end = new(System.Windows.Media.Colors.Transparent, 1);
    private readonly LinearGradientBrush _brush;
    private int _version;

    public CoverGlow()
    {
        _brush = new LinearGradientBrush(new GradientStopCollection { _start, _end });
        Background = _brush;
        IsHitTestVisible = false;
        Layout();
        Loaded += (_, _) =>
        {
            IsOnChanged += OnRefresh;
            Theme.Changed += OnRefresh;
            Update();
        };
        Unloaded += (_, _) =>
        {
            IsOnChanged -= OnRefresh;
            Theme.Changed -= OnRefresh;
        };
    }

    private static event EventHandler? IsOnChanged;

    /// <summary>Settings › Appearance › "Colour from the cover": whether the glow shows at <paramref name="place"/> (on unless turned off).</summary>
    public static bool IsOn(GlowPlace place) => !Off.Contains(place);

    public static void SetOn(GlowPlace place, bool on)
    {
        if (on ? Off.Remove(place) : Off.Add(place))
        {
            IsOnChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>Takes each place's switch from the settings.</summary>
    public static void Apply(Core.Settings.AppSettings settings)
    {
        var all = settings.CoverColours; // "Use colour from the cover", over each place's own tick
        SetOn(GlowPlace.PlayerBar, all && settings.CoverGlow);
        SetOn(GlowPlace.SongPage, all && settings.CoverGlowSongPage);
        SetOn(GlowPlace.AlbumPage, all && settings.CoverGlowAlbumPage);
        SetOn(GlowPlace.PlaylistPage, all && settings.CoverGlowPlaylistPage);
        SetOn(GlowPlace.ArtistPage, all && settings.CoverGlowArtistPage);
        SetOn(GlowPlace.PlayingSong, all && settings.CoverGlowPlayingSong);
        SetOn(GlowPlace.MiniPlayer, all && settings.CoverGlowMiniPlayer);
        SetOn(GlowPlace.BigCover, all && settings.CoverGlowBigCover);
        Infrastructure.CoverTint.Apply(settings); // the playlist icons' colour (same Settings group)
        Infrastructure.AccentTitles.Apply(settings); // gold song titles (Appearance too)
    }

    /// <summary>
    /// The cover of the song a song-list row stands for while that song plays (null otherwise): the rows' template
    /// glows in its colour. Set by the row styles' "playing now" triggers, so only the playing row reads a colour.
    /// </summary>
    public static readonly DependencyProperty RowCoverIdProperty = DependencyProperty.RegisterAttached(
        "RowCoverId", typeof(string), typeof(CoverGlow), new PropertyMetadata(null));

    public static string? GetRowCoverId(DependencyObject element) => (string?)element.GetValue(RowCoverIdProperty);

    public static void SetRowCoverId(DependencyObject element, string? value) => element.SetValue(RowCoverIdProperty, value);

    public GlowPlace Place
    {
        get => (GlowPlace)GetValue(PlaceProperty);
        set => SetValue(PlaceProperty, value);
    }

    /// <summary>The colour the glow shows now (null: none), for tests.</summary>
    public Color? ShownColor { get; private set; }

    public string? CoverId
    {
        get => (string?)GetValue(CoverIdProperty);
        set => SetValue(CoverIdProperty, value);
    }

    public double Strength
    {
        get => (double)GetValue(StrengthProperty);
        set => SetValue(StrengthProperty, value);
    }

    public double EndStrength
    {
        get => (double)GetValue(EndStrengthProperty);
        set => SetValue(EndStrengthProperty, value);
    }

    public double Fade
    {
        get => (double)GetValue(FadeProperty);
        set => SetValue(FadeProperty, value);
    }

    public bool Animate
    {
        get => (bool)GetValue(AnimateProperty);
        set => SetValue(AnimateProperty, value);
    }

    public Point StartPoint
    {
        get => (Point)GetValue(StartPointProperty);
        set => SetValue(StartPointProperty, value);
    }

    public Point EndPoint
    {
        get => (Point)GetValue(EndPointProperty);
        set => SetValue(EndPointProperty, value);
    }

    /// <summary>The main colour of a cover (decoded small, on a background thread; kept for next time).</summary>
    public static async Task<Rgb?> ColorOfAsync(string coverId)
    {
        lock (Colors)
        {
            if (Colors.TryGetValue(coverId, out var known))
            {
                return known;
            }
        }

        var color = await Task.Run(() => Read(coverId));
        lock (Colors)
        {
            Colors[coverId] = color;
        }

        return color;
    }

    private static Rgb? Read(string coverId)
    {
        var path = Services.CoverImageCache.Store?.GetPath(coverId);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 48; // plenty for a colour, and quick
            image.StreamSource = stream;
            image.EndInit();
            var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var stride = pixels.PixelWidth * 4;
            var bytes = new byte[stride * pixels.PixelHeight];
            pixels.CopyPixels(bytes, stride, 0);
            return CoverColor.Prominent(bytes, pixels.PixelWidth, pixels.PixelHeight, stride);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the colour of cover '{coverId}': {ex.Message}");
            return null;
        }
    }

    private void OnRefresh(object? sender, EventArgs e) => Update();

    private void Layout()
    {
        _brush.StartPoint = StartPoint;
        _brush.EndPoint = EndPoint;
        _end.Offset = Math.Clamp(Fade, 0.01, 1);
    }

    private async void Update()
    {
        var version = ++_version;
        Rgb? color = null;
        if (IsOn(Place) && !string.IsNullOrEmpty(CoverId))
        {
            color = await ColorOfAsync(CoverId);
            if (version != _version)
            {
                return; // another song meanwhile
            }
        }

        if (color is { } found)
        {
            var glow = CoverColor.ForGlow(found, Theme.IsDark);
            var shown = Color.FromRgb(glow.R, glow.G, glow.B);
            ShownColor = shown;
            FadeTo(_start, Color.FromArgb((byte)(Strength * 255), shown.R, shown.G, shown.B));
            FadeTo(_end, Color.FromArgb((byte)(EndStrength * 255), shown.R, shown.G, shown.B));
        }
        else
        {
            ShownColor = null;
            FadeTo(_start, WithoutAlpha(_start.Color));
            FadeTo(_end, WithoutAlpha(_end.Color));
        }
    }

    private static Color WithoutAlpha(Color color) => Color.FromArgb(0, color.R, color.G, color.B);

    private void FadeTo(GradientStop stop, Color color)
    {
        if (!Animate)
        {
            stop.BeginAnimation(GradientStop.ColorProperty, null);
            stop.Color = color; // at once
            return;
        }

        stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(color, TimeSpan.FromMilliseconds(450)) { EasingFunction = new QuadraticEase() });
    }
}
