using System.Globalization;
using System.Text;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>Which song info a capitalisation fix changes.</summary>
public enum CaseField
{
    Artist,
    AlbumArtist,
    Album,
    Title,
}

/// <summary>Why a text is offered for fixing.</summary>
public enum CaseReason
{
    /// <summary>ALL IN CAPITALS.</summary>
    AllCaps,

    /// <summary>all in small letters.</summary>
    AllLower,

    /// <summary>The same name written with different capitals in different songs ("Daft punk" and "Daft Punk").</summary>
    SpelledTwoWays,

    /// <summary>Spaces doubled, or at the start or end.</summary>
    Spaces,
}

/// <summary>One fix: a text as some songs have it, and what it becomes.</summary>
public sealed record CaseFix(CaseField Field, string From, string To, IReadOnlyList<Track> Tracks, CaseReason Reason);

/// <summary>
/// Finds song info written ALL IN CAPITALS, all in small letters or with doubled spaces, and names written with different
/// capitals in different songs, and proposes "Title Case" (small words such as "of" and "the" stay small inside a text;
/// Roman numerals and a few abbreviations such as DJ stay in capitals). Mixed-case text is left as the artist wrote it.
/// </summary>
public static class Capitalization
{
    // Small words that stay small inside a title (not first or last, not after an opening bracket or a dash).
    private static readonly HashSet<string> SmallWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "but", "or", "nor", "for", "of", "at", "by", "to", "in", "on", "with", "from", "as",
        "vs", "vs.", "feat", "feat.", "ft", "ft.", "de", "la", "le", "du", "van", "von", "der",
    };

    // Words kept in capitals: Roman numerals and common abbreviations.
    private static readonly HashSet<string> KeptUpper = new(StringComparer.OrdinalIgnoreCase)
    {
        "ii", "iii", "iv", "vi", "vii", "viii", "ix", "xi", "xii", "xiii", "xiv", "xv", "xx",
        "dj", "mc", "uk", "usa", "tv", "ep", "lp", "cd", "dvd", "nyc", "ok", "rnb", "r&b", "edm", "ufo", "bbc",
    };

    /// <summary>
    /// The text in Title Case with single spaces: "THE SOUND OF SILENCE" → "The Sound of Silence", "don't stop" →
    /// "Don't Stop", "hip-hop (live)" → "Hip-Hop (Live)". Words with digits keep their letters.
    /// </summary>
    public static string ToTitleCase(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var result = new StringBuilder();
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            var first = i == 0 || EndsAPart(words[i - 1]) || StartsAPart(word);
            var last = i == words.Length - 1 || StartsAPart(words[i + 1]) && !first;
            if (result.Length > 0)
            {
                result.Append(' ');
            }

            result.Append(Word(word, first, last));
        }

        return result.ToString();
    }

    /// <summary>A single-spaced copy of the text (no spaces at the start or end).</summary>
    public static string Spaced(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// What the text should become, or null when it's fine. <paramref name="isName"/>: an artist, whose name in capitals
    /// may be meant (ABBA, MGMT): a one-word name of up to 4 letters in capitals is left alone.
    /// </summary>
    public static (string To, CaseReason Reason)? Suggest(string? text, bool isName)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var letters = text.Where(c => char.IsLetter(c) && char.ToUpperInvariant(c) != char.ToLowerInvariant(c)).ToList();
        var spaced = Spaced(text);
        if (letters.Count >= 2)
        {
            var oneWord = !spaced.Contains(' ');
            var upper = letters.All(char.IsUpper);
            var lower = letters.All(char.IsLower);
            var shortWord = oneWord && letters.Count <= (isName ? 4 : 3);
            if ((upper && !shortWord) || lower)
            {
                var fixedText = ToTitleCase(text);
                if (fixedText != text)
                {
                    return (fixedText, upper ? CaseReason.AllCaps : CaseReason.AllLower);
                }
            }
        }

        return spaced != text ? (spaced, CaseReason.Spaces) : null;
    }

    /// <summary>The fixes for these songs: per field, each text that needs one, with the songs that have it.</summary>
    public static List<CaseFix> Find(IEnumerable<Track> tracks)
    {
        var songs = tracks.ToList();
        var fixes = new List<CaseFix>();
        foreach (var field in new[] { CaseField.Artist, CaseField.AlbumArtist, CaseField.Album, CaseField.Title })
        {
            var byText = songs
                .Select(t => (Track: t, Text: ValueOf(t, field)))
                .Where(p => p.Text is not null)
                .GroupBy(p => p.Text!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Track).ToList(), StringComparer.Ordinal);

            // Names: the same name with other capitals (or spaces) is one name; titles of different songs may differ.
            var families = field == CaseField.Title
                ? byText.Keys.Select(k => new List<string> { k })
                : byText.Keys.GroupBy(k => Spaced(k), StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase))
                    .Select(g => g.ToList());

            foreach (var family in families)
            {
                if (family.Count > 1)
                {
                    // The spelling most songs use among the well-written ones, else the most used one, fixed.
                    var ranked = family.OrderByDescending(s => byText[s].Count).ThenBy(s => s, StringComparer.Ordinal).ToList();
                    var good = ranked.FirstOrDefault(s => Suggest(s, field != CaseField.Title) is null);
                    var target = good ?? Suggest(ranked[0], field != CaseField.Title)?.To ?? ranked[0];
                    foreach (var spelling in family.Where(s => s != target))
                    {
                        var reason = Spaced(spelling) == target ? CaseReason.Spaces
                            : good is not null ? CaseReason.SpelledTwoWays
                            : Suggest(spelling, field != CaseField.Title)?.Reason ?? CaseReason.SpelledTwoWays;

                        fixes.Add(new CaseFix(field, spelling, target, byText[spelling], reason));
                    }
                }
                else if (Suggest(family[0], field != CaseField.Title) is { } suggestion)
                {
                    fixes.Add(new CaseFix(field, family[0], suggestion.To, byText[family[0]], suggestion.Reason));
                }
            }
        }

        return fixes;
    }

    /// <summary>The song's text for the field; null when it has none (or only the "Unknown Artist" placeholder).</summary>
    public static string? ValueOf(Track track, CaseField field)
    {
        var text = field switch
        {
            CaseField.Artist => track.Artist == Track.UnknownArtist ? null : track.Artist,
            CaseField.AlbumArtist => track.AlbumArtist,
            CaseField.Album => track.Album == Track.UnknownAlbum ? null : track.Album,
            _ => track.Title,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    // "(", "[", "-", ":" and the like: the next word starts a part (it gets a capital even if it's a small word).
    private static bool EndsAPart(string word) => word is "-" or "–" or "—" or "/" || word.EndsWith(':') || word.EndsWith('(') || word.EndsWith('[');

    private static bool StartsAPart(string word) => word.StartsWith('(') || word.StartsWith('[') || word is "-" or "–" or "—";

    private static string Word(string word, bool first, bool last)
    {
        if (word.Any(char.IsDigit))
        {
            return word; // 2Pac, MP3, 4EVER: left as they are
        }

        var core = word.Trim('(', ')', '[', ']', '"', '\'', ',', '.', '!', '?', ':', ';');
        if (KeptUpper.Contains(core))
        {
            return word.ToUpperInvariant();
        }

        var lower = word.ToLowerInvariant();
        if (!first && !last && SmallWords.Contains(core.Length > 0 ? core : word) && !word.StartsWith('('))
        {
            return lower;
        }

        // A capital at the start of each part: "hip-hop" → "Hip-Hop", "ac/dc" → "Ac/Dc"; not after an apostrophe ("Don't").
        var chars = lower.ToCharArray();
        var startOfPart = true;
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsLetter(chars[i]))
            {
                if (startOfPart)
                {
                    chars[i] = char.ToUpperInvariant(chars[i]);
                }

                startOfPart = false;
            }
            else if (chars[i] is '-' or '/' or '(' or '[' or '"' or '.')
            {
                startOfPart = true;
            }
        }

        return new string(chars);
    }
}
