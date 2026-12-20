using System.Globalization;
using System.Text.RegularExpressions;

namespace Ambertune.Core.Playback;

/// <summary>Reads the sleep timer's own times: a length ("1 h 20 min") or a time of day ("23:30", "11:30 pm").</summary>
public static partial class SleepTimes
{
    /// <summary>The longest length that can be typed: 23 hours 59 minutes.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1);

    /// <summary>
    /// Hours and minutes typed in two boxes (an empty box counts as 0, minutes may go over 59). Null unless the total is
    /// from 1 minute to <see cref="Longest"/>.
    /// </summary>
    public static TimeSpan? ParseLength(string? hours, string? minutes)
    {
        if (!TryNumber(hours, out var h) || !TryNumber(minutes, out var m))
        {
            return null;
        }

        var length = TimeSpan.FromMinutes((h * 60) + m);
        return length >= TimeSpan.FromMinutes(1) && length <= Longest ? length : null;
    }

    /// <summary>
    /// A time of day: "23:30", "7:05", "23.30", "2330", "730", "7", "11:30 pm", "7am". Returns it (hours and minutes), or
    /// null if it isn't one.
    /// </summary>
    public static TimeSpan? ParseTimeOfDay(string? text)
    {
        var match = TimeOfDayPattern().Match((text ?? "").Trim().ToLowerInvariant());
        if (!match.Success)
        {
            return null;
        }

        var hour = int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
        var minute = match.Groups["m"].Success ? int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
        var suffix = match.Groups["ampm"].Value;
        if (suffix.Length > 0)
        {
            if (hour is < 1 or > 12)
            {
                return null;
            }

            hour %= 12;
            if (suffix[0] == 'p')
            {
                hour += 12;
            }
        }

        return hour <= 23 && minute <= 59 ? new TimeSpan(hour, minute, 0) : null;
    }

    /// <summary>How long from <paramref name="now"/> (local time) until the next <paramref name="timeOfDay"/>: today, or tomorrow if it has passed.</summary>
    public static TimeSpan Until(TimeSpan timeOfDay, DateTime now)
    {
        var target = now.Date + timeOfDay;
        if (target <= now)
        {
            target = target.AddDays(1);
        }

        return target - now;
    }

    private static bool TryNumber(string? text, out int value)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            value = 0;
            return true;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 24 * 60;
    }

    // "23:30", "23.30", "23 h 30", "2330", "730", "7", each optionally followed by am/pm.
    [GeneratedRegex(@"^(?<h>\d{1,2})(?:\s*[:.h]\s*(?<m>\d{2})|(?<m>\d{2}))?\s*(?<ampm>am|pm|a\.m\.|p\.m\.|a|p)?$")]
    private static partial Regex TimeOfDayPattern();
}
