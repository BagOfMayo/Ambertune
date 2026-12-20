namespace Ambertune.Core;

/// <summary>Moving several items of a list at once (dragging selected songs in the queue or a playlist).</summary>
public static class ListOrder
{
    /// <summary>
    /// The list with <paramref name="moved"/> (in the list's own order, together) put where <paramref name="insertAt"/>
    /// points: an index in the list as it is, as the insertion line shows it (0: before the first item; Count: after
    /// the last). Items not in the list are left out of <paramref name="moved"/>.
    /// </summary>
    public static List<T> WithMoved<T>(IReadOnlyList<T> list, IEnumerable<T> moved, int insertAt)
        where T : class
    {
        var movedSet = moved.ToHashSet(ReferenceEqualityComparer.Instance);
        var block = list.Where(item => movedSet.Contains(item)).ToList(); // the list's order
        var before = list.Take(Math.Clamp(insertAt, 0, list.Count)).Count(item => movedSet.Contains(item));
        var rest = list.Where(item => !movedSet.Contains(item)).ToList();
        var at = Math.Clamp(insertAt - before, 0, rest.Count);
        rest.InsertRange(at, block);
        return rest;
    }
}
