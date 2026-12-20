using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Ambertune.App.Infrastructure;

/// <summary>The accent-colored line that shows where a dragged song will land.</summary>
internal sealed class InsertionAdorner : Adorner
{
    private readonly Brush _brush;
    private readonly Pen _pen;
    private readonly bool _vertical;
    private double _y;

    /// <param name="vertical">A line across a sideways list (at x = the position), instead of along a row's top.</param>
    public InsertionAdorner(UIElement adornedElement, bool vertical = false)
        : base(adornedElement)
    {
        _vertical = vertical;
        IsHitTestVisible = false;
        _brush = (Brush)Application.Current.FindResource("AccentBrush");
        _pen = new Pen(_brush, 2);
        _pen.Freeze();
    }

    public void MoveTo(double y)
    {
        if (Math.Abs(_y - y) > 0.5)
        {
            _y = y;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_vertical)
        {
            var bottom = Math.Max(8, AdornedElement.RenderSize.Height - 2);
            drawingContext.DrawEllipse(_brush, null, new Point(_y, 3), 3, 3);
            drawingContext.DrawLine(_pen, new Point(_y, 3), new Point(_y, bottom));
            return;
        }

        var right = Math.Max(16, AdornedElement.RenderSize.Width - 20);
        drawingContext.DrawEllipse(_brush, null, new Point(10, _y), 4, 4);
        drawingContext.DrawLine(_pen, new Point(10, _y), new Point(right, _y));
    }
}
