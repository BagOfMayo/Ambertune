using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Ambertune.App.Infrastructure;

namespace Ambertune.App.Controls;

/// <summary>
/// A playlist's icon (the list with a note). A smart playlist's has a cogwheel in place of the note, with a thin gap
/// cut around it so the lines don't run into it. <see cref="CoverId"/> tints it in its cover's colour (as CoverTint does).
/// </summary>
public sealed class PlaylistIcon : Grid
{
    public static readonly DependencyProperty IsSmartProperty = DependencyProperty.Register(
        nameof(IsSmart), typeof(bool), typeof(PlaylistIcon), new PropertyMetadata(false, (d, _) => ((PlaylistIcon)d).Update()));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(PlaylistIcon), new PropertyMetadata(16.0, (d, _) => ((PlaylistIcon)d).Update()));

    public static readonly DependencyProperty CoverIdProperty = DependencyProperty.Register(
        nameof(CoverId), typeof(string), typeof(PlaylistIcon), new PropertyMetadata(null, (d, e) => CoverTint.SetCoverId(((PlaylistIcon)d)._icon, (string?)e.NewValue)));

    // The cog, as parts of the icon's size: its size, where its centre is, and the gap around it. The note it replaces
    // fills x 9.4-16, y 8.5-16 of the glyph's 16 (its lines: y 3 and 6 full width, y 9 and 12 up to x 10).
    private const double CogSize = 0.47;
    private const double CogX = 0.79;
    private const double CogY = 0.77;
    private const double Gap = 0.05;

    private readonly TextBlock _icon = new() { Text = "", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _cog = new() { Text = "", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };

    public PlaylistIcon()
    {
        _icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        _cog.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        // The cog is the icon's colour (the cover's, when tinted).
        _cog.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(TextBlock.Foreground)) { Source = _icon });
        Children.Add(_icon);
        Children.Add(_cog);
        VerticalAlignment = VerticalAlignment.Center;
        Update();
    }

    public bool IsSmart
    {
        get => (bool)GetValue(IsSmartProperty);
        set => SetValue(IsSmartProperty, value);
    }

    /// <summary>The icon's font size (16 in the side panel, 14 in the top bar).</summary>
    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public string? CoverId
    {
        get => (string?)GetValue(CoverIdProperty);
        set => SetValue(CoverIdProperty, value);
    }

    private void Update()
    {
        var size = IconSize;
        _icon.FontSize = size;
        _cog.FontSize = Math.Round(size * CogSize);
        if (!IsSmart)
        {
            _cog.Visibility = Visibility.Collapsed;
            _icon.OpacityMask = null;
            return;
        }

        // The glyphs fill a square of their font size (the playlist glyph's ink is its lower 13/16; the cog fills its square).
        var cog = _cog.FontSize;
        var centre = new Point(size * CogX, size * CogY);
        // Moved by a transform, so the icon takes no more room than without the cog (names stay where they were).
        _cog.RenderTransform = new TranslateTransform(centre.X - cog / 2, centre.Y - size / 2); // both start centred
        _cog.Visibility = Visibility.Visible;

        // Cut the note out of the icon, and a circle around the cog (with a gap) so the lines don't run into it.
        var u = size / 16;
        var hole = new GeometryGroup
        {
            FillRule = FillRule.Nonzero, // overlapping parts stay cut out
            Children =
            {
                new EllipseGeometry(centre, cog / 2 + size * Gap, cog / 2 + size * Gap),
                new RectangleGeometry(new Rect(10.5 * u, 7.5 * u, 6 * u, 9 * u)),
                new RectangleGeometry(new Rect(9 * u, 13.5 * u, 8 * u, 3 * u)),
            },
        };
        var all = new RectangleGeometry(new Rect(-size, -size, size * 3, size * 3));
        var mask = new DrawingBrush(new GeometryDrawing(Brushes.Black, null, new CombinedGeometry(GeometryCombineMode.Exclude, all, hole)))
        {
            Stretch = Stretch.None,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(-size, -size, size * 3, size * 3),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(-size, -size, size * 3, size * 3),
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
        };
        mask.Freeze();
        _icon.OpacityMask = mask;
    }
}
