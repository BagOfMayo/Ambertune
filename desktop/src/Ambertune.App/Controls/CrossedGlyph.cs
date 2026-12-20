using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Ambertune.App.Controls;

/// <summary>
/// An icon-font glyph with a slash through it, the way icon fonts draw "off" icons: Hide song's crossed eye. Segoe MDL2
/// Assets on Windows 10 has no crossed eye (its "Hide", ED1A, came with a later version of the font and shows as an
/// empty box here), so the slash is drawn over the plain eye, with the eye cut away on both sides of it. The font size
/// and colour come from the text around it (a menu item's, also when it's disabled), like the other menu icons'.
/// </summary>
public sealed class CrossedGlyph : FrameworkElement
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(CrossedGlyph),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(
        typeof(CrossedGlyph),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits
            | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(
        typeof(CrossedGlyph),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.Inherits
            | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(CrossedGlyph),
        new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits
            | FrameworkPropertyMetadataOptions.AffectsRender));

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    // As big as the glyph alone would be in a TextBlock, so it lines up with the icons around it.
    protected override Size MeasureOverride(Size availableSize)
    {
        var text = Text();
        return new Size(text.WidthIncludingTrailingWhitespace, text.Height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (string.IsNullOrEmpty(Glyph))
        {
            return;
        }

        var text = Text();
        double width = text.WidthIncludingTrailingWhitespace, height = text.Height;

        // Segoe MDL2 Assets draws its lines 1/16 em wide. The slash is as wide and runs from a stroke in from the top
        // left corner to a stroke in from the bottom right one; the glyph is cut away for a stroke's width on both sides
        // of it, so the slash and the eye read as separate lines even at a menu's 13 px.
        var stroke = FontSize / 16;
        var slash = new LineGeometry(new Point(stroke, stroke), new Point(width - stroke, height - stroke));
        var cut = slash.GetWidenedPathGeometry(RoundPen(Brushes.Black, stroke * 3));
        var around = new RectangleGeometry(new Rect(-width, -height, width * 3, height * 3));

        drawingContext.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, around, cut));
        drawingContext.DrawText(text, new Point(0, 0));
        drawingContext.Pop();
        drawingContext.DrawGeometry(null, RoundPen(Foreground, stroke), slash);
    }

    private static Pen RoundPen(Brush brush, double thickness) => new(brush, thickness)
    {
        StartLineCap = PenLineCap.Round,
        EndLineCap = PenLineCap.Round,
    };

    private FormattedText Text() => new(
        Glyph ?? "",
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
        FontSize,
        Foreground,
        null,
        TextOptions.GetTextFormattingMode(this),
        VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
