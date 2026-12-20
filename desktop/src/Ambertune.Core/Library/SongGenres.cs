namespace Ambertune.Core.Library;

/// <summary>
/// A song can have several genres. In the library and the editor they're one text, apart by "; " ("Rock; Pop"); in the
/// file each is a genre of its own (ID3v2, Vorbis comments, MP4 and ASF all hold several).
/// </summary>
public static class SongGenres
{
    public const string Separator = "; ";

    /// <summary>"Rock; Pop " → ["Rock", "Pop"]: trimmed, blanks and repeats (any case) left out.</summary>
    public static IReadOnlyList<string> Split(string? genres)
    {
        if (string.IsNullOrWhiteSpace(genres))
        {
            return [];
        }

        return genres.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(g => g.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>["Rock", "Pop"] → "Rock; Pop" (null when there are none). A genre holding ";" itself is split too.</summary>
    public static string? Join(IEnumerable<string?>? genres)
    {
        var all = (genres ?? []).SelectMany(g => Split(g)).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        return all.Count == 0 ? null : string.Join(Separator, all);
    }

    /// <summary>The first genre (for a file name, say), or null.</summary>
    public static string? First(string? genres) => Split(genres) is { Count: > 0 } all ? all[0] : null;
}
