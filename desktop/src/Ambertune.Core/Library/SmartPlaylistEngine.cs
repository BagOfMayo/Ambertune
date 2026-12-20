using System.Globalization;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>
/// A song's plays, for smart playlists: how many, when the last one was (0: never), and its time played in all (its
/// plays and its short listens, as on the Stats page).
/// </summary>
public readonly record struct SongStats(int Plays, long LastPlayedUtcTicks, long ListenedMs = 0);

/// <summary>
/// Picks a smart playlist's songs: those that match its rules (all or any), in its order, the first so many. Rules that
/// aren't filled in (no text, a number that isn't one) are left out, as if they weren't there.
/// </summary>
public static class SmartPlaylistEngine
{
    private const CompareOptions TextOptions =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;
    private static readonly StringComparer Names = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);

    /// <summary>The kinds of fields: what can be typed for them and how they compare.</summary>
    public enum FieldKind { Text, Number, Rating, Length, Days, YesNo, FileType }

    public static FieldKind KindOf(SmartField field) => field switch
    {
        SmartField.Title or SmartField.Artist or SmartField.Album or SmartField.Genre => FieldKind.Text,
        SmartField.Year or SmartField.Plays => FieldKind.Number,
        SmartField.Rating => FieldKind.Rating,
        SmartField.Length or SmartField.TimePlayed => FieldKind.Length,
        SmartField.LastPlayed or SmartField.Added => FieldKind.Days,
        SmartField.Liked => FieldKind.YesNo,
        _ => FieldKind.FileType,
    };

    /// <summary>The ways a field can be compared, the usual one first.</summary>
    public static IReadOnlyList<SmartOperator> OperatorsFor(SmartField field) => KindOf(field) switch
    {
        FieldKind.Text => [SmartOperator.Contains, SmartOperator.DoesNotContain, SmartOperator.Is, SmartOperator.IsNot, SmartOperator.StartsWith],
        FieldKind.Number => [SmartOperator.Is, SmartOperator.IsNot, SmartOperator.AtLeast, SmartOperator.AtMost, SmartOperator.Between],
        FieldKind.Rating => [SmartOperator.AtLeast, SmartOperator.Is, SmartOperator.AtMost],
        FieldKind.Length => [SmartOperator.AtLeast, SmartOperator.AtMost, SmartOperator.Between],
        FieldKind.Days => [SmartOperator.InTheLast, SmartOperator.NotInTheLast],
        FieldKind.YesNo => [SmartOperator.Is, SmartOperator.IsNot],
        _ => [SmartOperator.Is, SmartOperator.IsNot],
    };

    /// <summary>Whether the rule needs something typed (Liked yes/no doesn't).</summary>
    public static bool NeedsValue(SmartRule rule) => KindOf(rule.Field) != FieldKind.YesNo;

    public static bool NeedsSecondValue(SmartRule rule) => rule.Operator == SmartOperator.Between && NeedsValue(rule);

    /// <summary>The rule is filled in well enough to use (its operator fits the field, its values can be read).</summary>
    public static bool IsComplete(SmartRule rule)
    {
        if (!OperatorsFor(rule.Field).Contains(rule.Operator))
        {
            return false;
        }

        return KindOf(rule.Field) switch
        {
            FieldKind.YesNo => true,
            FieldKind.Text or FieldKind.FileType => rule.Value.Trim().Length > 0,
            _ => ValueOk(rule, rule.Value) && (!NeedsSecondValue(rule) || ValueOk(rule, rule.Value2)),
        };
    }

    /// <summary>Whether a typed value can be used for the rule's field (a number of stars 0–5, a length, days...).</summary>
    public static bool ValueOk(SmartRule rule, string text) => KindOf(rule.Field) switch
    {
        FieldKind.Text or FieldKind.FileType => text.Trim().Length > 0,
        FieldKind.Number => TryNumber(text, out var n) && n >= 0,
        FieldKind.Rating => TryNumber(text, out var stars) && stars is >= 0 and <= 5,
        FieldKind.Length => TryLength(text, out _),
        FieldKind.Days => TryNumber(text, out var days) && days > 0,
        _ => true,
    };

    /// <summary>Plays and time played per song (by file path) from the play history and its short listens.</summary>
    public static Dictionary<string, SongStats> StatsFrom(IEnumerable<PlayRecord> plays, IEnumerable<ShortListen>? shortListens = null)
    {
        var stats = new Dictionary<string, SongStats>(StringComparer.OrdinalIgnoreCase);
        foreach (var play in plays)
        {
            var (count, last, ms) = stats.GetValueOrDefault(play.Path);
            stats[play.Path] = new SongStats(count + 1, Math.Max(last, play.PlayedUtcTicks), ms + Math.Max(0, play.ListenedMs));
        }

        foreach (var listen in shortListens ?? [])
        {
            var (count, last, ms) = stats.GetValueOrDefault(listen.Path);
            stats[listen.Path] = new SongStats(count, last, ms + Math.Max(0, listen.ListenedMs));
        }

        return stats;
    }

    /// <summary>Whether the rules look at time played (in a rule or the order), which changes while a song plays.</summary>
    public static bool UsesTimePlayed(SmartRules rules) =>
        rules.Order is SmartOrder.MostTimePlayed or SmartOrder.LeastTimePlayed || rules.Rules.Any(r => r.Field == SmartField.TimePlayed);

    /// <summary>The songs for <paramref name="rules"/>, in order.</summary>
    public static List<Track> Select(SmartRules rules, IEnumerable<Track> tracks, IReadOnlyDictionary<string, SongStats> stats, DateTime nowUtc)
    {
        var used = rules.Rules.Where(IsComplete).ToList();
        var matches = new List<(Track Track, SongStats Stats)>();
        foreach (var track in tracks)
        {
            var songStats = stats.GetValueOrDefault(track.FilePath);
            if (used.Count == 0
                || (rules.MatchAll ? used.All(r => Matches(r, track, songStats, nowUtc)) : used.Any(r => Matches(r, track, songStats, nowUtc))))
            {
                matches.Add((track, songStats));
            }
        }

        var ordered = Order(matches, rules.Order, rules.Seed).Select(m => m.Track);
        if (rules.Limit is > 0 and var limit)
        {
            ordered = ordered.Take(limit);
        }

        return ordered.ToList();
    }

    public static bool Matches(SmartRule rule, Track track, SongStats stats, DateTime nowUtc)
    {
        switch (KindOf(rule.Field))
        {
            case FieldKind.Text:
                return MatchesText(rule, rule.Field switch
                {
                    SmartField.Title => track.Title,
                    SmartField.Artist => track.Artist,
                    SmartField.Album => track.Album,
                    _ => track.Genre ?? "",
                }, rule.Field == SmartField.Genre);

            case FieldKind.FileType:
                var kind = Path.GetExtension(track.FilePath).TrimStart('.');
                var wanted = rule.Value.Trim().TrimStart('.');
                var same = string.Equals(kind, wanted, StringComparison.OrdinalIgnoreCase);
                return rule.Operator == SmartOperator.IsNot ? !same : same;

            case FieldKind.YesNo:
                return rule.Operator == SmartOperator.IsNot ? !track.IsLiked : track.IsLiked;

            case FieldKind.Days:
                var ticks = rule.Field == SmartField.LastPlayed ? stats.LastPlayedUtcTicks : track.DateAddedUtcTicks;
                TryNumber(rule.Value, out var days);
                var within = ticks > 0 && nowUtc.Ticks - ticks <= TimeSpan.FromDays(days).Ticks;
                return rule.Operator == SmartOperator.NotInTheLast ? !within : within;

            case FieldKind.Length:
                TryLength(rule.Value, out var length);
                TryLength(rule.Value2, out var length2);
                var seconds = rule.Field == SmartField.TimePlayed ? stats.ListenedMs / 1000.0 : track.Duration.TotalSeconds;
                return Compares(rule.Operator, seconds, length.TotalSeconds, length2.TotalSeconds);

            default:
                TryNumber(rule.Value, out var value);
                TryNumber(rule.Value2, out var value2);
                double actual = rule.Field switch
                {
                    SmartField.Year => track.Year,
                    SmartField.Rating => track.Rating,
                    _ => stats.Plays,
                };
                return Compares(rule.Operator, actual, value, value2);
        }
    }

    /// <summary>A number as typed ("5", "4.5", "4,5").</summary>
    public static bool TryNumber(string? text, out double value) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>A length as typed: "3:30", "3" (minutes) or "3.5" (minutes), "1:02:00".</summary>
    public static bool TryLength(string? text, out TimeSpan length)
    {
        length = default;
        var value = (text ?? "").Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (value.Contains(':'))
        {
            var parts = value.Split(':');
            if (parts.Length is < 2 or > 3 || parts.Any(p => !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            {
                return false;
            }

            var numbers = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            length = numbers.Length == 2
                ? TimeSpan.FromSeconds(numbers[0] * 60 + numbers[1])
                : TimeSpan.FromSeconds(numbers[0] * 3600 + numbers[1] * 60 + numbers[2]);
            return true;
        }

        if (TryNumber(value, out var minutes) && minutes >= 0)
        {
            length = TimeSpan.FromSeconds(Math.Round(minutes * 60));
            return true;
        }

        return false;
    }

    private static bool MatchesText(SmartRule rule, string text, bool severalValues)
    {
        var value = rule.Value.Trim();
        switch (rule.Operator)
        {
            case SmartOperator.Contains:
                return Compare.IndexOf(text, value, TextOptions) >= 0;
            case SmartOperator.DoesNotContain:
                return Compare.IndexOf(text, value, TextOptions) < 0;
            case SmartOperator.StartsWith:
                return Compare.IsPrefix(text.TrimStart(), value, TextOptions);
            default:
                // A song can have several genres ("Rock; Pop"): "is Rock" when one of them is.
                var same = severalValues
                    ? text.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Any(part => Compare.Compare(part, value, TextOptions) == 0)
                    : Compare.Compare(text.Trim(), value, TextOptions) == 0;
                return rule.Operator == SmartOperator.IsNot ? !same : same;
        }
    }

    private static bool Compares(SmartOperator op, double actual, double value, double value2) => op switch
    {
        SmartOperator.Is => Math.Abs(actual - value) < 0.5,
        SmartOperator.IsNot => Math.Abs(actual - value) >= 0.5,
        SmartOperator.AtLeast => actual >= value - 1e-9,
        SmartOperator.AtMost => actual <= value + 1e-9,
        SmartOperator.Between => actual >= Math.Min(value, value2) - 1e-9 && actual <= Math.Max(value, value2) + 1e-9,
        _ => false,
    };

    private static IEnumerable<(Track Track, SongStats Stats)> Order(List<(Track Track, SongStats Stats)> songs, SmartOrder order, int seed)
    {
        // Artist, album, disc, track: the order of the Songs page; it also breaks ties of the other orders.
        static IOrderedEnumerable<(Track Track, SongStats Stats)> ThenByArtist(IOrderedEnumerable<(Track Track, SongStats Stats)> list) =>
            list.ThenBy(s => s.Track.Artist, Names).ThenBy(s => s.Track.Album, Names).ThenBy(s => s.Track.DiscNumber)
                .ThenBy(s => s.Track.TrackNumber).ThenBy(s => s.Track.Title, Names);

        return order switch
        {
            SmartOrder.Title => songs.OrderBy(s => s.Track.Title, Names).ThenBy(s => s.Track.Artist, Names),
            SmartOrder.Album => songs.OrderBy(s => s.Track.Album, Names).ThenBy(s => s.Track.DiscNumber).ThenBy(s => s.Track.TrackNumber)
                .ThenBy(s => s.Track.Title, Names),
            SmartOrder.MostPlayed => ThenByArtist(songs.OrderByDescending(s => s.Stats.Plays).ThenByDescending(s => s.Stats.LastPlayedUtcTicks)),
            SmartOrder.LeastPlayed => ThenByArtist(songs.OrderBy(s => s.Stats.Plays).ThenBy(s => s.Stats.LastPlayedUtcTicks)),
            SmartOrder.LastPlayed => ThenByArtist(songs.OrderByDescending(s => s.Stats.LastPlayedUtcTicks)),
            SmartOrder.MostTimePlayed => ThenByArtist(songs.OrderByDescending(s => s.Stats.ListenedMs).ThenByDescending(s => s.Stats.Plays)),
            SmartOrder.LeastTimePlayed => ThenByArtist(songs.OrderBy(s => s.Stats.ListenedMs).ThenBy(s => s.Stats.Plays)),
            SmartOrder.RecentlyAdded => ThenByArtist(songs.OrderByDescending(s => s.Track.DateAddedUtcTicks)),
            SmartOrder.HighestRated => ThenByArtist(songs.OrderByDescending(s => s.Track.Rating).ThenByDescending(s => s.Stats.Plays)),
            SmartOrder.Newest => ThenByArtist(songs.OrderBy(s => s.Track.Year <= 0).ThenByDescending(s => s.Track.Year)),
            SmartOrder.Oldest => ThenByArtist(songs.OrderBy(s => s.Track.Year <= 0).ThenBy(s => s.Track.Year)),
            SmartOrder.Longest => ThenByArtist(songs.OrderByDescending(s => s.Track.Duration)),
            SmartOrder.Shortest => ThenByArtist(songs.OrderBy(s => s.Track.Duration)),
            // The same order every time for the same seed: a song keeps its place as songs come and go.
            SmartOrder.Random => songs.OrderBy(s => StableHash(seed, s.Track.FilePath)).ThenBy(s => s.Track.FilePath, StringComparer.OrdinalIgnoreCase),
            _ => ThenByArtist(songs.OrderBy(_ => 0)),
        };
    }

    // FNV-1a over the seed and the lower-case path (string.GetHashCode changes every time Ambertune starts).
    private static uint StableHash(int seed, string path)
    {
        var hash = 2166136261u ^ (uint)seed;
        hash *= 16777619u;
        foreach (var c in path.ToLowerInvariant())
        {
            hash ^= c;
            hash *= 16777619u;
        }

        return hash;
    }
}
