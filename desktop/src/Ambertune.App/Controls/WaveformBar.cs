using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ambertune.App.Converters;
using Ambertune.App.Infrastructure;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.Controls;

/// <summary>
/// A song's waveform on its page, as a position bar: a bar for each slice of the song, as high as that slice is loud
/// (<see cref="Waveform"/>), the part already played in gold while the song plays. Hovering shows where a click goes;
/// a click (or a drag, let go) passes that point (0-1) to <see cref="SeekCommand"/>.
/// </summary>
public class WaveformBar : FrameworkElement
{
    public static readonly DependencyProperty LevelsProperty = DependencyProperty.Register(
        nameof(Levels), typeof(float[]), typeof(WaveformBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SongProperty = DependencyProperty.Register(
        nameof(Song), typeof(Track), typeof(WaveformBar), new PropertyMetadata(null, (d, _) => ((WaveformBar)d).RefreshProgress()));

    public static readonly DependencyProperty PlayerProperty = DependencyProperty.Register(
        nameof(Player), typeof(PlayerService), typeof(WaveformBar), new PropertyMetadata(null, (d, _) => ((WaveformBar)d).RefreshProgress()));

    public static readonly DependencyProperty SeekCommandProperty = DependencyProperty.Register(
        nameof(SeekCommand), typeof(ICommand), typeof(WaveformBar));

    private static readonly DependencyPropertyKey PositionTextKey = DependencyProperty.RegisterReadOnly(
        nameof(PositionText), typeof(string), typeof(WaveformBar), new PropertyMetadata("0:00"));

    public static readonly DependencyProperty PositionTextProperty = PositionTextKey.DependencyProperty;

    private static readonly DependencyPropertyKey LengthTextKey = DependencyProperty.RegisterReadOnly(
        nameof(LengthText), typeof(string), typeof(WaveformBar), new PropertyMetadata(""));

    public static readonly DependencyProperty LengthTextProperty = LengthTextKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsAtSongKey = DependencyProperty.RegisterReadOnly(
        nameof(IsAtSong), typeof(bool), typeof(WaveformBar), new PropertyMetadata(false));

    public static readonly DependencyProperty IsAtSongProperty = IsAtSongKey.DependencyProperty;

    /// <summary>Where it is in the song ("1:05"), or where a drag will let go; "0:00" while another song plays.</summary>
    public string PositionText => (string)GetValue(PositionTextProperty);

    /// <summary>The song's length ("3:17").</summary>
    public string LengthText => (string)GetValue(LengthTextProperty);

    /// <summary>The song plays (or is paused) now, or a drag is choosing a point: <see cref="PositionText"/> shows in gold.</summary>
    public bool IsAtSong => (bool)GetValue(IsAtSongProperty);

    // Each bar and the gap after it, in screen pixels (whole ones, so every gap is as wide as the others).
    private const double BarPixels = 3;
    private const double GapPixels = 2;
    private const double Baseline = 0.72;  // the bars stand on this share of the height; a faint reflection hangs below

    private readonly DispatcherTimer _timer;
    private double? _hover;  // where the mouse is (0-1), while it's over the bar
    private bool _dragging;

    public WaveformBar()
    {
        Cursor = Cursors.Hand;
        Focusable = false;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true; // starts on a whole screen pixel, so the bars (laid out in whole pixels) stay sharp
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => RefreshProgress();
        Loaded += (_, _) =>
        {
            Theme.Changed += OnThemeChanged;
            _timer.Start();
            RefreshProgress();
        };
        Unloaded += (_, _) =>
        {
            Theme.Changed -= OnThemeChanged;
            _timer.Stop();
        };
    }

    /// <summary>How loud each slice is (0-1); null while it's being read (or when it can't be): a flat line then.</summary>
    public float[]? Levels
    {
        get => (float[]?)GetValue(LevelsProperty);
        set => SetValue(LevelsProperty, value);
    }

    /// <summary>The song shown; the played part shows while it's the player's song.</summary>
    public Track? Song
    {
        get => (Track?)GetValue(SongProperty);
        set => SetValue(SongProperty, value);
    }

    public PlayerService? Player
    {
        get => (PlayerService?)GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    /// <summary>Gets the point clicked, from 0 (the start) to 1 (the end).</summary>
    public ICommand? SeekCommand
    {
        get => (ICommand?)GetValue(SeekCommandProperty);
        set => SetValue(SeekCommandProperty, value);
    }

    /// <summary>How much of the song has played (0-1): 0 while another song is the player's.</summary>
    public double Progress { get; private set; }

    /// <summary>How many bars are drawn (as many as fit the width).</summary>
    public int BarCount { get; private set; }

    /// <summary>The bars drawn in gold (played), for tests.</summary>
    public int PlayedBars { get; private set; }

    /// <summary>The gaps between the bars, in screen pixels, as drawn (all the same), for tests.</summary>
    public IReadOnlyList<double> GapsDrawn { get; private set; } = [];

    /// <summary>
    /// <paramref name="count"/> bars from the song's slices: each bar the loudest slice it covers (a slice between two
    /// bars counts for both), so a short loud moment isn't lost when slices are more than bars.
    /// </summary>
    internal static double[] Resample(float[]? levels, int count)
    {
        var bars = new double[Math.Max(0, count)];
        if (levels is not { Length: > 0 } || count <= 0)
        {
            return bars;
        }

        for (var i = 0; i < count; i++)
        {
            var from = i * (double)levels.Length / count;
            var to = (i + 1) * (double)levels.Length / count;
            var first = Math.Min(levels.Length - 1, (int)Math.Floor(from));
            var last = Math.Min(levels.Length - 1, Math.Max(first, (int)Math.Ceiling(to) - 1));
            var loudest = 0d;
            for (var s = first; s <= last; s++)
            {
                loudest = Math.Max(loudest, levels[s]);
            }

            bars[i] = Math.Clamp(loudest, 0, 1);
        }

        return bars;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 300 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 64 : availableSize.Height);

    protected override AutomationPeer OnCreateAutomationPeer() => new WaveformBarAutomationPeer(this);

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    private bool IsPlayersSong => Song is { } song && Player?.CurrentTrack is { } current
        && string.Equals(current.FilePath, song.FilePath, StringComparison.OrdinalIgnoreCase);

    private void RefreshProgress()
    {
        var progress = 0d;
        if (IsPlayersSong && Player is { } player && player.Duration > TimeSpan.Zero)
        {
            progress = Math.Clamp(player.Position.TotalSeconds / player.Duration.TotalSeconds, 0, 1);
        }

        UpdateTimes();

        // Redrawn only when the gold edge moves by a pixel or more.
        if (Math.Abs(progress - Progress) * Math.Max(1, ActualWidth) >= 1 || (progress == 0) != (Progress == 0))
        {
            Progress = progress;
            InvalidateVisual();
        }
    }

    // The times under the bar: where it is (where a drag will let go, while dragging) and the length.
    private void UpdateTimes()
    {
        var length = Length;
        var at = _dragging && _hover is { } point ? TimeSpan.FromSeconds(point * length.TotalSeconds)
            : IsPlayersSong && Player is { } player ? player.Position : TimeSpan.Zero;
        var position = TimeFormat.Format(at < TimeSpan.Zero ? TimeSpan.Zero : at);
        if (!Equals(PositionText, position))
        {
            SetValue(PositionTextKey, position);
        }

        var lengthText = length > TimeSpan.Zero ? TimeFormat.Format(length) : "";
        if (!Equals(LengthText, lengthText))
        {
            SetValue(LengthTextKey, lengthText);
        }

        var lit = _dragging || IsPlayersSong;
        if (IsAtSong != lit)
        {
            SetValue(IsAtSongKey, lit);
        }
    }

    private TimeSpan Length => IsPlayersSong && Player is { Duration.Ticks: > 0 } player ? player.Duration : Song?.Duration ?? TimeSpan.Zero;

    // The width the bars take (a few pixels short of the whole when they don't fill it exactly): clicks, the hover line
    // and the gold part all measure along it.
    private double _drawnWidth;

    private double BarsWidth => _drawnWidth > 0 ? Math.Min(_drawnWidth, ActualWidth) : ActualWidth;

    private double FractionAt(Point point) => BarsWidth > 0 ? Math.Clamp(point.X / BarsWidth, 0, 1) : 0;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _hover = FractionAt(e.GetPosition(this));
        if (_dragging)
        {
            UpdateTimes();
        }

        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_dragging)
        {
            _hover = null;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Song is null)
        {
            return;
        }

        _dragging = CaptureMouse();
        _hover = FractionAt(e.GetPosition(this));
        UpdateTimes();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        ReleaseMouseCapture();
        var fraction = FractionAt(e.GetPosition(this));
        _hover = IsMouseOver ? fraction : null;
        Seek(fraction);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }

    /// <summary>Jumps to <paramref name="fraction"/> of the song (what a click there does).</summary>
    public void Seek(double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        if (SeekCommand is { } command && command.CanExecute(fraction))
        {
            command.Execute(fraction);
        }

        RefreshProgress();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height)); // takes the mouse between the bars

        var played = (TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Colors.Gold;
        var rest = (TryFindResource("TextSecondaryBrush") as SolidColorBrush)?.Color ?? Colors.Gray;
        // Laid out in screen pixels: every bar and every gap a whole number of them (Windows' scaling, 125% say, would
        // otherwise round some gaps up and some down).
        var dpi = VisualTreeHelper.GetDpi(this);
        var scale = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
        var barPx = Math.Max(1, Math.Round(BarPixels * scale));
        var gapPx = Math.Max(1, Math.Round(GapPixels * scale));
        var pitchPx = barPx + gapPx;
        var widthPx = Math.Floor(width * scale);
        var count = Math.Max(1, (int)((widthPx + gapPx) / pitchPx));
        var levels = Levels;
        var heights = Resample(levels, count);
        var baseline = Math.Round(height * Baseline * scale) / scale;
        var below = height - baseline - 1 / scale;
        BarCount = count;
        GapsDrawn = Enumerable.Repeat(gapPx, Math.Max(0, count - 1)).ToList();

        var drawnWidth = (count * pitchPx - gapPx) / scale;
        _drawnWidth = drawnWidth;
        var playedEdge = Progress * drawnWidth;
        var hoverEdge = _hover is { } hover ? hover * drawnWidth : -1;
        PlayedBars = 0;

        var brushes = new Dictionary<(Color, byte), Brush>();
        Brush BrushOf(Color color, byte alpha)
        {
            if (!brushes.TryGetValue((color, alpha), out var brush))
            {
                brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
                brush.Freeze();
                brushes[(color, alpha)] = brush;
            }

            return brush;
        }

        var barWidth = barPx / scale;
        for (var i = 0; i < count; i++)
        {
            var x = i * pitchPx / scale;
            var middle = x + barWidth / 2;
            var level = heights[i];
            var up = Math.Round(Math.Max(2, level * (baseline - 2)) * scale) / scale;
            var down = Math.Round(Math.Max(1, level * below * 0.85) * scale) / scale;
            if (middle <= playedEdge)
            {
                PlayedBars++;
            }

            // Played: gold. Between the played part and the mouse: gold, fainter (where a click goes). Else: gray.
            var (color, alpha) = middle <= playedEdge ? (played, (byte)255)
                : hoverEdge >= 0 && middle <= hoverEdge ? (played, (byte)140)
                : (rest, (byte)(levels is null ? 70 : 150));
            if (hoverEdge >= 0 && hoverEdge < playedEdge && middle > hoverEdge && middle <= playedEdge)
            {
                alpha = 170; // back from the played part: the part a click goes back over, a little dimmer
            }

            dc.DrawRectangle(BrushOf(color, alpha), null, new Rect(x, baseline - up, barWidth, up));
            dc.DrawRectangle(BrushOf(color, (byte)(alpha * 0.4)), null, new Rect(x, baseline + 1 / scale, barWidth, down));
        }

        // Where the mouse is: a thin line and the time there.
        if (hoverEdge >= 0 && Length > TimeSpan.Zero)
        {
            var text = new FormattedText(TimeFormat.Format(TimeSpan.FromSeconds(Length.TotalSeconds * _hover!.Value)), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, BrushOf(played, 255), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var left = Math.Clamp(hoverEdge - text.Width / 2, 0, Math.Max(0, width - text.Width));
            var box = new Rect(left - 4, baseline - text.Height - 4, text.Width + 8, text.Height + 2);
            dc.DrawRectangle(BrushOf(played, 255), null, new Rect(Math.Round(hoverEdge), 0, 1, height));
            dc.DrawRoundedRectangle(BrushOf(Colors.Black, 170), null, box, 3, 3);
            dc.DrawText(text, new Point(left, box.Top + 1));
        }
    }

    private sealed class WaveformBarAutomationPeer(WaveformBar owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

        protected override string GetClassNameCore() => nameof(WaveformBar);
    }
}
