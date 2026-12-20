using System.Windows;
using System.Windows.Controls;

namespace Ambertune.App.Controls;

/// <summary>
/// Two children in a row: the second at its full width (unless even it doesn't fit), the first in the room left, so a
/// long folder name is trimmed before the song count after it is ("\My Music Coll…   1,234 songs"). Its parent places
/// it as a whole.
/// </summary>
public sealed class TrimFirstPanel : Panel
{
    // Layout rounding can make a text's desired width a fraction smaller than the text itself; arranged at exactly that
    // width it would be trimmed for no reason. A pixel to spare for each (when there's room) prevents that.
    private const double Slack = 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (InternalChildren.Count != 2)
        {
            return MeasureAll(availableSize);
        }

        UIElement first = InternalChildren[0], second = InternalChildren[1];
        second.Measure(availableSize);
        first.Measure(new Size(Math.Max(0, availableSize.Width - second.DesiredSize.Width - Slack), availableSize.Height));
        var width = first.DesiredSize.Width + second.DesiredSize.Width + (first.DesiredSize.Width > 0 ? Slack : 0)
                    + (second.DesiredSize.Width > 0 ? Slack : 0);
        return new Size(Math.Min(width, availableSize.Width), Math.Max(first.DesiredSize.Height, second.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (InternalChildren.Count != 2)
        {
            foreach (UIElement child in InternalChildren)
            {
                child.Arrange(new Rect(finalSize));
            }

            return finalSize;
        }

        UIElement first = InternalChildren[0], second = InternalChildren[1];
        var secondWidth = Math.Min(second.DesiredSize.Width + (second.DesiredSize.Width > 0 ? Slack : 0), finalSize.Width);
        var firstWidth = finalSize.Width - secondWidth;
        first.Arrange(new Rect(0, 0, firstWidth, finalSize.Height));
        second.Arrange(new Rect(firstWidth, 0, secondWidth, finalSize.Height));
        return finalSize;
    }

    private Size MeasureAll(Size availableSize)
    {
        var size = default(Size);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(availableSize);
            size.Width = Math.Max(size.Width, child.DesiredSize.Width);
            size.Height = Math.Max(size.Height, child.DesiredSize.Height);
        }

        return size;
    }
}
