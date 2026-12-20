using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// The accent outline over the drop target under the pointer (a cover, a playlist, the whole page). Large targets also
/// say what dropping does. Only one target is outlined at a time.
/// </summary>
public static class DropOutline
{
    private static readonly DependencyProperty AdornerProperty = DependencyProperty.RegisterAttached(
        "Adorner", typeof(Adorner), typeof(DropOutline), new PropertyMetadata(null));

    private static UIElement? _outlined;

    public static void Show(UIElement element, string label)
    {
        if (_outlined is { } previous && previous != element)
        {
            Hide(previous);
        }

        if (element.GetValue(AdornerProperty) is OutlineAdorner { } shown)
        {
            if (shown.Label != label)
            {
                shown.Label = label;
                shown.InvalidateVisual();
            }

            return;
        }

        if (AdornerLayer.GetAdornerLayer(element) is not { } layer)
        {
            return;
        }

        var adorner = new OutlineAdorner(element, label);
        layer.Add(adorner);
        element.SetValue(AdornerProperty, adorner);
        _outlined = element;
    }

    public static void Hide(UIElement element)
    {
        if (element.GetValue(AdornerProperty) is Adorner adorner)
        {
            AdornerLayer.GetAdornerLayer(element)?.Remove(adorner);
            element.ClearValue(AdornerProperty);
        }

        if (_outlined == element)
        {
            _outlined = null;
        }
    }

    /// <summary>The label of the outline shown now (null when none is shown); for tests.</summary>
    public static string? ShownLabel => (_outlined?.GetValue(AdornerProperty) as OutlineAdorner)?.Label;

    private sealed class OutlineAdorner : Adorner
    {
        public OutlineAdorner(UIElement element, string label)
            : base(element)
        {
            Label = label;
            IsHitTestVisible = false; // must not take the drag away from the target
        }

        public string Label { get; set; }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var accent = (Brush)FindResource("AccentBrush");
            var fill = accent.Clone();
            fill.Opacity = 0.16;
            fill.Freeze();
            var bounds = new Rect(AdornedElement.RenderSize);
            bounds.Inflate(-1, -1);
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            drawingContext.DrawRoundedRectangle(fill, new Pen(accent, 2), bounds, 6, 6);
            if (bounds.Height < 90 || bounds.Width < 140)
            {
                return;
            }

            var text = new FormattedText(
                Label,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface((FontFamily)FindResource("TextFont"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                13,
                (Brush)FindResource("OnAccentBrush"),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var pill = new Rect(
                bounds.Left + (bounds.Width - text.Width) / 2 - 12,
                bounds.Top + (bounds.Height - text.Height) / 2 - 6,
                text.Width + 24,
                text.Height + 12);
            drawingContext.DrawRoundedRectangle(accent, null, pill, pill.Height / 2, pill.Height / 2);
            drawingContext.DrawText(text, new Point(pill.Left + 12, pill.Top + 6));
        }
    }
}
