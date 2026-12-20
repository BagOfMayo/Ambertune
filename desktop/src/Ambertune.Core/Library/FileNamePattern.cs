using System.Globalization;
using System.Text;
using Ambertune.Core.Import;

namespace Ambertune.Core.Library;

/// <summary>
/// How "Save and rename" names song files: a pattern like <c>{artist} - {title}</c> or <c>{track}. {title}</c>, set in
/// Settings. A field a song doesn't have is left out together with the separator before it ("{artist} - {title}" with
/// no artist gives just the title), and brackets around it go too ("{title} ({year})" without a year gives the title).
/// </summary>
public static class FileNamePattern
{
    public const string Default = "{artist} - {title}";

    /// <summary>The fields a pattern can use, as written between braces, with what they stand for.</summary>
    public static IReadOnlyList<(string Field, string Label)> Fields { get; } =
    [
        ("artist", "Artist"),
        ("title", "Title"),
        ("album", "Album"),
        ("albumartist", "Album artist"),
        ("track", "Track number"),
        ("disc", "Disc number"),
        ("year", "Year"),
        ("genre", "Genre"),
    ];

    private const string Openers = "([{";
    private const string Closers = ")]}";

    /// <summary>The pattern to use: <paramref name="pattern"/> when it's valid, otherwise the default.</summary>
    public static string OrDefault(string? pattern) => Validate(pattern) is null ? pattern!.Trim() : Default;

    /// <summary>A message for the user when the pattern can't be used, else null.</summary>
    public static string? Validate(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return "Type a pattern for file names, like {artist} - {title}.";
        }

        if (!TryParse(pattern.Trim(), out var literals, out var fields, out var error))
        {
            return error;
        }

        if (!fields.Contains("title"))
        {
            return "The pattern needs {title}, so every song gets a name of its own.";
        }

        var invalid = string.Concat(literals).Where(c => c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|').Distinct().ToList();
        return invalid.Count > 0
            ? $"File names can't contain {string.Join(" ", invalid)}. Use other characters between the fields."
            : null;
    }

    /// <summary>
    /// The file name (without extension) for a song's info, or null without a title. Characters Windows doesn't allow
    /// in a field (like the "/" in "AC/DC") are replaced. An invalid pattern falls back to the default.
    /// </summary>
    public static string? Apply(string? pattern, SongTags tags)
    {
        var title = Clean(tags.Title);
        if (title is null)
        {
            return null;
        }

        if (!TryParse(OrDefault(pattern), out var literals, out var fields, out _))
        {
            return null; // can't happen: OrDefault gives a valid pattern
        }

        var values = fields.Select(field => Value(field, tags)).ToList();
        var name = new StringBuilder();
        var first = true;
        for (var i = 0; i < fields.Count; i++)
        {
            // A literal belongs half to the field before it (its closing brackets) and half to the field after it (the
            // separator and opening brackets), so both halves go with their field.
            var opening = WithoutLeadingClosers(literals[i]);
            var closing = LeadingClosers(literals[i + 1]);
            if (values[i] is not { } value)
            {
                continue;
            }

            if (first)
            {
                // The text before the first field that's there: what the pattern starts with (unless it opened a field
                // that's left out) and any opening bracket of its own; not a separator meant to follow a missing field.
                name.Append(i == 0 ? opening : WithoutTrailingOpeners(literals[0]) + TrailingOpeners(opening));
                first = false;
            }
            else
            {
                name.Append(opening);
            }

            name.Append(value).Append(closing);
        }

        name.Append(WithoutLeadingClosers(literals[^1]));
        return SongFiles.SafeName(name.ToString()); // also replaces characters like the "/" in "AC/DC"
    }

    // The text of a field for one song, or null when the song doesn't have it.
    private static string? Value(string field, SongTags tags) => field switch
    {
        "artist" => Clean(tags.Artist),
        "title" => Clean(tags.Title),
        "album" => Clean(tags.Album),
        "albumartist" => Clean(tags.AlbumArtist) ?? Clean(tags.Artist),
        "track" => tags.TrackNumber > 0 ? tags.TrackNumber.ToString("00", CultureInfo.InvariantCulture) : null,
        "disc" => tags.DiscNumber > 0 ? tags.DiscNumber.ToString(CultureInfo.InvariantCulture) : null,
        "year" => tags.Year > 0 ? tags.Year.ToString(CultureInfo.InvariantCulture) : null,
        "genre" => Clean(SongGenres.First(tags.Genre)), // the first of several
        _ => null,
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // "{artist} - {title}" → literals ["", " - ", ""] and fields ["artist", "title"]: always one more literal than fields.
    private static bool TryParse(string pattern, out List<string> literals, out List<string> fields, out string? error)
    {
        literals = [];
        fields = [];
        error = null;
        var literal = new StringBuilder();
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '}')
            {
                error = "Every } needs a { before it: fields are written like {title}.";
                return false;
            }

            if (c != '{')
            {
                literal.Append(c);
                continue;
            }

            var end = pattern.IndexOf('}', i + 1);
            if (end < 0)
            {
                error = "Every { needs a } after it: fields are written like {title}.";
                return false;
            }

            var field = pattern[(i + 1)..end].Trim().ToLowerInvariant().Replace(" ", "");
            if (!Fields.Any(f => f.Field == field))
            {
                error = $"{{{pattern[(i + 1)..end]}}} isn't a field Ambertune knows. Use {string.Join(" ", Fields.Select(f => $"{{{f.Field}}}"))}.";
                return false;
            }

            literals.Add(literal.ToString());
            literal.Clear();
            fields.Add(field);
            i = end;
        }

        literals.Add(literal.ToString());
        return true;
    }

    private static string LeadingClosers(string text) => new(text.TakeWhile(c => Closers.Contains(c)).ToArray());

    private static string WithoutLeadingClosers(string text) => text[LeadingClosers(text).Length..];

    private static string TrailingOpeners(string text) => new(text.Reverse().TakeWhile(c => Openers.Contains(c)).Reverse().ToArray());

    private static string WithoutTrailingOpeners(string text) => text[..^TrailingOpeners(text).Length];
}
