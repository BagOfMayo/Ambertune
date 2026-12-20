using System.Globalization;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>Search matching that ignores case and accents ("zalgiris" finds "Žalgiris").</summary>
public static class TextSearch
{
    private const CompareOptions Options =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;

    public static string[] SplitTerms(string? query) =>
        string.IsNullOrWhiteSpace(query)
            ? []
            : query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool Contains(string? text, string term) =>
        !string.IsNullOrEmpty(text) && Compare.IndexOf(text, term, Options) >= 0;

    /// <summary>True when every term appears in the title, artist, album or album artist.</summary>
    public static bool Matches(Track track, IReadOnlyList<string> terms)
    {
        foreach (var term in terms)
        {
            if (!Contains(track.Title, term) && !Contains(track.Artist, term)
                && !Contains(track.Album, term) && !Contains(track.AlbumArtist, term))
            {
                return false;
            }
        }

        return true;
    }
}
