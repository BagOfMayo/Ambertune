using System.Collections;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Shift+click in song lists: a click outside the current selection stretches it to the clicked item, so with songs
/// 3-5 selected, Shift+click on 1 selects 1-5 (Windows would select 1-3, from where the selection started).
/// </summary>
public static class SelectionRange
{
    /// <summary>
    /// The items from the selection's first or last item to <paramref name="clicked"/>, in list order; null when the
    /// click is inside the selection or nothing is selected (the list's usual Shift+click applies then).
    /// </summary>
    public static List<object>? Extend(IList items, IList selected, object clicked)
    {
        var index = items.IndexOf(clicked);
        var indexes = selected.Cast<object>().Select(items.IndexOf).Where(i => i >= 0).ToList();
        if (index < 0 || indexes.Count == 0)
        {
            return null;
        }

        var (min, max) = (indexes.Min(), indexes.Max());
        if (index >= min && index <= max)
        {
            return null;
        }

        var (from, to) = (Math.Min(index, min), Math.Max(index, max));
        var range = new List<object>(to - from + 1);
        for (var i = from; i <= to; i++)
        {
            range.Add(items[i]!);
        }

        return range;
    }
}
