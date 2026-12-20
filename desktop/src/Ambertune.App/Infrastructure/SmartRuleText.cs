using System.Globalization;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Kind = Ambertune.Core.Library.SmartPlaylistEngine.FieldKind;

namespace Ambertune.App.Infrastructure;

/// <summary>The words for smart playlists' rules: in the editor's menus, and as a sentence on the playlist's page.</summary>
public static class SmartRuleText
{
    /// <summary>The fields in the editor's menu, in this order.</summary>
    public static readonly IReadOnlyList<SmartField> Fields =
    [
        SmartField.Title, SmartField.Artist, SmartField.Album, SmartField.Genre, SmartField.Year, SmartField.Rating, SmartField.Liked,
        SmartField.Plays, SmartField.TimePlayed, SmartField.LastPlayed, SmartField.Added, SmartField.Length, SmartField.FileType,
    ];

    /// <summary>The orders in the editor's menu, in this order.</summary>
    public static readonly IReadOnlyList<SmartOrder> Orders =
    [
        SmartOrder.Artist, SmartOrder.Title, SmartOrder.Album, SmartOrder.MostPlayed, SmartOrder.LeastPlayed,
        SmartOrder.MostTimePlayed, SmartOrder.LeastTimePlayed, SmartOrder.LastPlayed,
        SmartOrder.RecentlyAdded, SmartOrder.HighestRated, SmartOrder.Newest, SmartOrder.Oldest, SmartOrder.Longest, SmartOrder.Shortest,
        SmartOrder.Random,
    ];

    /// <summary>"Genre", "Play count".</summary>
    public static string Field(SmartField field) => field switch
    {
        SmartField.Title => "Title",
        SmartField.Artist => "Artist",
        SmartField.Album => "Album",
        SmartField.Genre => "Genre",
        SmartField.Year => "Year",
        SmartField.Rating => "Rating",
        SmartField.Liked => "Liked",
        SmartField.Plays => "Play count",
        SmartField.TimePlayed => "Time played",
        SmartField.LastPlayed => "Last played",
        SmartField.Added => "Date added",
        SmartField.Length => "Length",
        _ => "File type",
    };

    /// <summary>"contains", "is at least", "in the last"; for Liked, "yes" and "no".</summary>
    public static string Operator(SmartField field, SmartOperator op)
    {
        if (SmartPlaylistEngine.KindOf(field) == Kind.YesNo)
        {
            return op == SmartOperator.IsNot ? "no" : "yes";
        }

        return op switch
        {
            SmartOperator.Contains => "contains",
            SmartOperator.DoesNotContain => "doesn't contain",
            SmartOperator.Is => "is",
            SmartOperator.IsNot => "isn't",
            SmartOperator.StartsWith => "starts with",
            SmartOperator.AtLeast => "is at least",
            SmartOperator.AtMost => "is at most",
            SmartOperator.Between => "is between",
            SmartOperator.InTheLast => "in the last",
            _ => "not in the last",
        };
    }

    /// <summary>What follows the typed value: "stars", "days", "min" (or nothing).</summary>
    public static string Suffix(SmartField field) => SmartPlaylistEngine.KindOf(field) switch
    {
        Kind.Rating => "stars",
        Kind.Days => "days",
        Kind.Length => "min",
        _ => "",
    };

    /// <summary>A hint shown in the empty value box.</summary>
    public static string Hint(SmartField field) => field switch
    {
        SmartField.Title => "Love",
        SmartField.Artist => "an artist",
        SmartField.Album => "an album",
        SmartField.Genre => "Rock",
        SmartField.Year => "1999",
        SmartField.Rating => "4",
        SmartField.Plays => "5",
        SmartField.TimePlayed => "60",
        SmartField.LastPlayed or SmartField.Added => "30",
        SmartField.Length => "3:30",
        SmartField.FileType => "MP3",
        _ => "",
    };

    /// <summary>What a value box needs, when what's typed can't be used.</summary>
    public static string Problem(SmartField field) => field == SmartField.TimePlayed ? "Type a time, like 60 (minutes) or 1:30:00" : SmartPlaylistEngine.KindOf(field) switch
    {
        Kind.Text => "Type the text to look for",
        Kind.FileType => "Type a file type, like MP3 or FLAC",
        Kind.Rating => "Type a number of stars, 0 to 5",
        Kind.Length => "Type a length, like 3:30 or 4 (minutes)",
        Kind.Days => "Type a number of days",
        _ => "Type a number",
    };

    /// <summary>"Artist, album, track", "Most played first".</summary>
    public static string Order(SmartOrder order) => order switch
    {
        SmartOrder.Title => "Title (A to Z)",
        SmartOrder.Album => "Album, track",
        SmartOrder.MostPlayed => "Most played first",
        SmartOrder.LeastPlayed => "Least played first",
        SmartOrder.MostTimePlayed => "Most time played first",
        SmartOrder.LeastTimePlayed => "Least time played first",
        SmartOrder.LastPlayed => "Last played first",
        SmartOrder.RecentlyAdded => "Newest added first",
        SmartOrder.HighestRated => "Highest rated first",
        SmartOrder.Newest => "Newest year first",
        SmartOrder.Oldest => "Oldest year first",
        SmartOrder.Longest => "Longest first",
        SmartOrder.Shortest => "Shortest first",
        SmartOrder.Random => "Random",
        _ => "Artist, album, track",
    };

    /// <summary>
    /// The rules as a sentence: "Genre is Rock and rating is at least 4 stars · up to 50 songs · most played first".
    /// </summary>
    public static string Describe(SmartRules rules)
    {
        var used = rules.Rules.Where(SmartPlaylistEngine.IsComplete).Select(Rule).ToList();
        var text = used.Count == 0 ? "Every song" : string.Join(rules.MatchAll ? " and " : " or ", used);
        text = char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
        if (rules.Limit is > 0 and var limit)
        {
            text += $" · up to {limit:N0} {(limit == 1 ? "song" : "songs")}";
        }

        return text + " · " + Order(rules.Order).ToLower(CultureInfo.CurrentCulture);
    }

    /// <summary>One rule: "genre is Rock", "liked", "last played in the last 30 days".</summary>
    public static string Rule(SmartRule rule)
    {
        var field = Field(rule.Field).ToLower(CultureInfo.CurrentCulture);
        var kind = SmartPlaylistEngine.KindOf(rule.Field);
        if (kind == Kind.YesNo)
        {
            return rule.Operator == SmartOperator.IsNot ? "not liked" : "liked";
        }

        var value = Value(rule, rule.Value);
        var text = $"{field} {Operator(rule.Field, rule.Operator)} {(kind is Kind.Text ? $"“{value}”" : value)}";
        if (rule.Operator == SmartOperator.Between)
        {
            text += $" and {Value(rule, rule.Value2)}";
        }

        return kind switch
        {
            Kind.Rating => text + (SmartPlaylistEngine.TryNumber(rule.Value2.Length > 0 && rule.Operator == SmartOperator.Between ? rule.Value2 : rule.Value, out var n) && n == 1 ? " star" : " stars"),
            Kind.Days => text + " days",
            _ => text,
        };
    }

    // A value as it reads: a length typed as minutes gets "min" ("4 min"), "3:30" stays.
    private static string Value(SmartRule rule, string value)
    {
        value = value.Trim();
        return SmartPlaylistEngine.KindOf(rule.Field) == Kind.Length && !value.Contains(':') ? value + " min"
            : SmartPlaylistEngine.KindOf(rule.Field) == Kind.FileType ? value.TrimStart('.').ToUpperInvariant()
            : value;
    }
}
