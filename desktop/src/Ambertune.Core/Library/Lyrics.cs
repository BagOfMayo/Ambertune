using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TagLib;

namespace Ambertune.Core.Library;

/// <summary>One line of lyrics, with the moment it's sung when the lyrics are time-stamped.</summary>
public sealed record LyricLine(TimeSpan? Time, string Text);

/// <summary>
/// A song's lyrics: plain text, or time-stamped lines that follow the song. Time-stamped lyrics are written the LRC way,
/// a time at the start of each line ("[01:23.45]And then…"; a line may have several); "[offset:+250]" moves them all
/// (milliseconds, + = earlier), other "[ar: …]" style header lines and word times ("&lt;01:23.45&gt;") are left out.
/// </summary>
public sealed partial class SongLyrics
{
    private readonly int[] _timed; // indexes of the lines with a time, in time order

    private SongLyrics(string text, IReadOnlyList<LyricLine> lines, string? lrcFile)
    {
        Text = text;
        Lines = lines;
        LrcFile = lrcFile;
        _timed = Enumerable.Range(0, lines.Count).Where(i => lines[i].Time is not null).ToArray();
    }

    /// <summary>The lyrics as stored (line breaks as "\n").</summary>
    public string Text { get; }

    /// <summary>The lines to show; for time-stamped lyrics in time order, without the times.</summary>
    public IReadOnlyList<LyricLine> Lines { get; }

    /// <summary>The lines carry times, so the lyrics can follow the song.</summary>
    public bool IsSynced => _timed.Length > 0;

    /// <summary>The .lrc file next to the song the lyrics come from, or null when they're in the song file itself.</summary>
    public string? LrcFile { get; }

    /// <summary>The lyrics in <paramref name="text"/>, or null when there are none.</summary>
    public static SongLyrics? Parse(string? text, string? lrcFile = null)
    {
        if (Normalize(text) is not { } normalized)
        {
            return null;
        }

        var lines = HasTimestamps(normalized) ? ParseSynced(normalized) : ParsePlain(normalized);
        return lines.Count == 0 ? null : new SongLyrics(normalized, lines, lrcFile);
    }

    /// <summary>The line being sung at <paramref name="position"/>: the last one whose time has come; -1 before the first (or without times).</summary>
    public int LineAt(TimeSpan position)
    {
        int low = 0, high = _timed.Length - 1, found = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (Lines[_timed[middle]].Time <= position)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found < 0 ? -1 : _timed[found];
    }

    /// <summary>Lyrics text cleaned up for storing and comparing: "\n" line breaks, no blank lines around it; null when empty.</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var lines = text.Replace("\0", "", StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.TrimEnd())
            .SkipWhile(line => line.Length == 0)
            .ToList();
        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    /// <summary>At least one line starts with a time, like "[01:23.45]".</summary>
    public static bool HasTimestamps(string text) => text.Split('\n').Any(line => LeadingTime().IsMatch(line.TrimStart()));

    /// <summary>"[01:23.45]" for a time.</summary>
    public static string FormatTime(TimeSpan time)
    {
        var total = Math.Max(0, time.TotalMilliseconds);
        var minutes = (int)(total / 60000);
        var seconds = (int)(total % 60000 / 1000);
        var hundredths = (int)(total % 1000 / 10);
        return string.Create(CultureInfo.InvariantCulture, $"[{minutes:00}:{seconds:00}.{hundredths:00}]");
    }

    private static List<LyricLine> ParsePlain(string text) =>
        text.Split('\n').Select(line => new LyricLine(null, line.Trim())).ToList();

    private static List<LyricLine> ParseSynced(string text)
    {
        var offset = TimeSpan.Zero;
        var timed = new List<(TimeSpan Time, int Order, string Text)>();
        var untimed = new List<(TimeSpan After, int Order, string Text)>();
        var last = TimeSpan.Zero;
        var order = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (Header().Match(line) is { Success: true } header)
            {
                if (header.Groups["key"].Value.Equals("offset", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(header.Groups["value"].Value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ms))
                {
                    offset = TimeSpan.FromMilliseconds(ms);
                }

                continue;
            }

            var times = new List<TimeSpan>();
            Match match;
            while ((match = LeadingTime().Match(line)).Success)
            {
                times.Add(TimeOf(match));
                line = line[match.Length..].TrimStart();
            }

            line = WordTime().Replace(line, "").Trim();
            if (times.Count == 0)
            {
                if (line.Length > 0)
                {
                    untimed.Add((last, order++, line)); // a line without a time stays where it was, after the line before it
                }

                continue;
            }

            foreach (var time in times)
            {
                timed.Add((time, order++, line));
            }

            last = times.Max();
        }

        // Header lines ("[ar: …]") aren't lyrics; a line without a time keeps its place after the time before it.
        return timed.Select(t => (Key: t.Time, Order: t.Order, Line: new LyricLine(Shift(t.Time, offset), t.Text)))
            .Concat(untimed.Select(u => (Key: u.After, Order: u.Order, Line: new LyricLine(null, u.Text))))
            .OrderBy(e => e.Key)
            .ThenBy(e => e.Line.Time is null ? 1 : 0)
            .ThenBy(e => e.Order)
            .Select(e => e.Line)
            .ToList();
    }

    private static TimeSpan Shift(TimeSpan time, TimeSpan offset) => time - offset < TimeSpan.Zero ? TimeSpan.Zero : time - offset;

    private static TimeSpan TimeOf(Match match)
    {
        var minutes = int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture);
        var fraction = match.Groups["f"].Value;
        var ms = fraction.Length switch
        {
            0 => 0,
            1 => int.Parse(fraction, CultureInfo.InvariantCulture) * 100,
            2 => int.Parse(fraction, CultureInfo.InvariantCulture) * 10,
            _ => int.Parse(fraction[..3], CultureInfo.InvariantCulture),
        };
        return new TimeSpan(0, 0, minutes, seconds, ms);
    }

    // "[01:23.45]", "[1:23]", "[01:23:45]" (a colon before the hundredths), "[01:23.456]"
    [GeneratedRegex(@"^\[(?<m>\d{1,3}):(?<s>\d{1,2})(?:[.:](?<f>\d{1,3}))?\]")]
    private static partial Regex LeadingTime();

    // "<01:23.45>" word times of "enhanced" LRC
    [GeneratedRegex(@"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>")]
    private static partial Regex WordTime();

    // "[ar: Artist]", "[offset:+250]", "[length: 3:20]": a whole line that's an LRC header (not "[Chorus: Someone]")
    [GeneratedRegex(@"^\[(?<key>ar|ti|al|au|by|re|ve|length|offset|la|lang|tool|id|#)\s*:(?<value>[^\]]*)\]$", RegexOptions.IgnoreCase)]
    private static partial Regex Header();
}

/// <summary>Reads lyrics from song files (and the .lrc files next to them).</summary>
public static class LyricsReader
{
    /// <summary>
    /// The lyrics stored in the file: ID3 USLT (MP3, WAV, AIFF), MP4 ©lyr (M4A), LYRICS or UNSYNCEDLYRICS (FLAC), WM/Lyrics
    /// (WMA). Time-stamped ID3 SYLT lyrics come as LRC text when the plain lyrics have no times. Null when there are none.
    /// </summary>
    public static string? ReadEmbedded(TagLib.File file)
    {
        var text = SongLyrics.Normalize(file.Tag.Lyrics);
        if (text is null && file.GetTag(TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph)
        {
            text = SongLyrics.Normalize(xiph.GetFirstField("UNSYNCEDLYRICS"));
        }

        if (text is not null && SongLyrics.HasTimestamps(text))
        {
            return text;
        }

        return file.GetTag(TagTypes.Id3v2) is TagLib.Id3v2.Tag id3 && Synced(id3) is { } synced ? synced : text;
    }

    /// <summary>The .lrc file with the song's name next to it ("Song.mp3" → "Song.lrc"), if there is one.</summary>
    public static string? LrcFileFor(string songPath)
    {
        var lrc = Path.ChangeExtension(songPath, ".lrc");
        return System.IO.File.Exists(lrc) ? lrc : null;
    }

    // The longest SYLT lyrics frame with times in milliseconds, as LRC lines.
    private static string? Synced(TagLib.Id3v2.Tag id3)
    {
        var frame = id3.GetFrames<TagLib.Id3v2.SynchronisedLyricsFrame>()
            .Where(f => f.Type == TagLib.Id3v2.SynchedTextType.Lyrics && f.Format == TagLib.Id3v2.TimestampFormat.AbsoluteMilliseconds && f.Text.Length > 0)
            .OrderByDescending(f => f.Text.Length)
            .FirstOrDefault();
        if (frame is null)
        {
            return null;
        }

        var lrc = new StringBuilder();
        foreach (var line in frame.Text.OrderBy(t => t.Time))
        {
            lrc.Append(SongLyrics.FormatTime(TimeSpan.FromMilliseconds(line.Time))).Append((line.Text ?? "").Trim('\r', '\n', ' ')).Append('\n');
        }

        return SongLyrics.Normalize(lrc.ToString());
    }
}
