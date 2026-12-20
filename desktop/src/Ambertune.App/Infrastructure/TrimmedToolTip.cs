using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// <c>infra:TrimmedToolTip.IsEnabled="True"</c> on a TextBlock: when its text doesn't fit and ends in "…", hovering it
/// shows the whole text. Text that fits shows no tooltip.
/// </summary>
public static class TrimmedToolTip
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(TrimmedToolTip), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text)
        {
            return;
        }

        text.ToolTipOpening -= OnToolTipOpening;
        if ((bool)e.NewValue)
        {
            // A tooltip has to be there for ToolTipOpening to fire; it's filled (or cancelled) just before it shows.
            text.ToolTip ??= "";
            text.ToolTipOpening += OnToolTipOpening;
        }
    }

    private static void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        var text = (TextBlock)sender;
        if (IsTrimmed(text))
        {
            text.ToolTip = text.Text;
        }
        else
        {
            e.Handled = true; // it all fits: no tooltip
        }
    }

    /// <summary>The text is wider than the room the TextBlock has (so it's shown cut off).</summary>
    public static bool IsTrimmed(TextBlock text)
    {
        if (string.IsNullOrEmpty(text.Text) || text.ActualWidth <= 0)
        {
            return false;
        }

        var typeface = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
        var formatted = new FormattedText(text.Text, CultureInfo.CurrentCulture, text.FlowDirection, typeface, text.FontSize,
            Brushes.Black, VisualTreeHelper.GetDpi(text).PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace > text.ActualWidth + 0.5;
    }
}
