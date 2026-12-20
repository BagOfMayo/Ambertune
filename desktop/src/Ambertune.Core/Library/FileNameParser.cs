using System.Text.RegularExpressions;

namespace Ambertune.Core.Library;

/// <summary>
/// Guesses artist and title from a file name when the file has no tags, e.g.
/// "Artist - Title.mp3", "01 - Artist - Title.mp3", "03. Title.mp3".
/// </summary>
public static partial class FileNameParser
{
    private static readonly string[] Separators = [" - ", " – ", " — "];

    public static (string? Artist, string Title) Parse(string path)
    {
        var original = Path.GetFileNameWithoutExtension(path);
        var name = MultipleSpaces().Replace(original.Replace('_', ' '), " ").Trim();
        name = NoiseSuffix().Replace(name, " ").Trim();

        // Strip a leading track number: "01 - ", "1. ", "03) " or a zero-padded "07 ".
        // Only 1-2 digits, so artists like "311" or "50 Cent" survive.
        var stripped = NumberWithSeparator().Replace(name, "", 1);
        if (stripped.Length == name.Length)
        {
            stripped = PaddedNumber().Replace(name, "", 1);
        }

        if (stripped.Length > 0)
        {
            name = stripped.Trim();
        }

        foreach (var separator in Separators)
        {
            var index = name.IndexOf(separator, StringComparison.Ordinal);
            if (index <= 0)
            {
                continue;
            }

            var artist = name[..index].Trim();
            var title = name[(index + separator.Length)..].Trim();
            if (artist.Length > 0 && title.Length > 0)
            {
                return (artist, title);
            }
        }

        return (null, name.Length > 0 ? name : original);
    }

    [GeneratedRegex(@"^\s*\d{1,2}\s*[.)\-]\s*")]
    private static partial Regex NumberWithSeparator();

    [GeneratedRegex(@"^\s*0\d\s+")]
    private static partial Regex PaddedNumber();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultipleSpaces();

    // " (Official Video)", " [Lyrics]", " (Official Audio)" ... common in downloaded files.
    [GeneratedRegex(@"\s*[\(\[](official\s*(music\s*)?(video|audio|lyric\s*video|visuali[sz]er)|lyrics?|audio|hq|hd|4k)[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex NoiseSuffix();
}
