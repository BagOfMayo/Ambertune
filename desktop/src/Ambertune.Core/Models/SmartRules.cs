using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ambertune.Core.Models;

/// <summary>What a smart playlist's rule looks at.</summary>
public enum SmartField
{
    Title,
    Artist,
    Album,
    Genre,
    Year,
    Rating,
    Liked,
    Plays,
    LastPlayed,
    Added,
    Length,
    FileType,
    TimePlayed,
}

/// <summary>How a rule compares (which ones a field has: SmartPlaylistEngine.OperatorsFor).</summary>
public enum SmartOperator
{
    Contains,
    DoesNotContain,
    Is,
    IsNot,
    StartsWith,
    AtLeast,
    AtMost,
    Between,
    InTheLast,
    NotInTheLast,
}

/// <summary>The order of a smart playlist's songs (and which ones are kept, with a limit).</summary>
public enum SmartOrder
{
    Artist,
    Title,
    Album,
    MostPlayed,
    LeastPlayed,
    LastPlayed,
    RecentlyAdded,
    HighestRated,
    Newest,
    Oldest,
    Longest,
    Shortest,
    Random,
    MostTimePlayed,
    LeastTimePlayed,
}

/// <summary>One rule: "Genre is Rock", "Plays at least 5", "Last played in the last 30 days".</summary>
public sealed class SmartRule
{
    public SmartField Field { get; set; }

    public SmartOperator Operator { get; set; }

    /// <summary>The text, number, length ("3:30") or number of days, as typed.</summary>
    public string Value { get; set; } = "";

    /// <summary>The second value of "between".</summary>
    public string Value2 { get; set; } = "";

    public SmartRule Clone() => new() { Field = Field, Operator = Operator, Value = Value, Value2 = Value2 };
}

/// <summary>
/// A smart playlist's rules: the songs that match all (or any) of them, in an order, optionally only the first so many.
/// No rules: every song. Stored as JSON (the database's <c>playlists.smart</c>, and backups).
/// </summary>
public sealed class SmartRules
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>True: a song must match every rule; false: any one of them is enough.</summary>
    public bool MatchAll { get; set; } = true;

    public List<SmartRule> Rules { get; set; } = [];

    /// <summary>At most this many songs (the first ones in <see cref="Order"/>); null: all of them.</summary>
    public int? Limit { get; set; }

    public SmartOrder Order { get; set; } = SmartOrder.Artist;

    /// <summary>For <see cref="SmartOrder.Random"/>: the same seed keeps the same order (until the rules are edited).</summary>
    public int Seed { get; set; }

    public SmartRules Clone() => new()
    {
        MatchAll = MatchAll,
        Rules = Rules.Select(r => r.Clone()).ToList(),
        Limit = Limit,
        Order = Order,
        Seed = Seed,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>The rules saved as JSON, or null when there are none or they can't be read.</summary>
    public static SmartRules? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var rules = JsonSerializer.Deserialize<SmartRules>(json, JsonOptions);
            if (rules is not null)
            {
                rules.Rules ??= [];
            }

            return rules;
        }
        catch (JsonException ex)
        {
            Log.Warn("A smart playlist's rules couldn't be read.", ex);
            return null;
        }
    }
}
