using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Ambertune.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>true ↔ false (a radio button for the "off" side of a bool).</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>TimeSpan → "3:45" (empty when unknown).</summary>
public sealed class DurationConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is TimeSpan time && time > TimeSpan.Zero ? TimeFormat.Format(time) : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Seconds (double) → "3:45".</summary>
public sealed class SecondsToTimeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        TimeFormat.Format(TimeSpan.FromSeconds(value is double seconds && double.IsFinite(seconds) ? Math.Max(0, seconds) : 0));

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>True when both bound values are the same non-null object (e.g. "is this row the playing track?").</summary>
public sealed class ReferenceEqualsConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Length >= 2 && values[0] is not null && ReferenceEquals(values[0], values[1]);

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Null → Collapsed, anything else → Visible (or the reverse with <see cref="Invert"/>).</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value is not null) ^ Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A positive number → Visible; zero or no value → Collapsed (or the reverse with <see cref="Invert"/>).</summary>
public sealed class CountToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value is int count && count > 0) ^ Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Track numbers: shows positive numbers, blank for 0 (unknown).</summary>
public sealed class PositiveNumberConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int number && number > 0 ? number.ToString(culture) : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Binds a RadioButton's IsChecked to an enum value named in ConverterParameter.</summary>
public sealed class EnumMatchConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not null && string.Equals(value.ToString(), parameter as string, StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is string name ? Enum.Parse(targetType, name) : Binding.DoNothing;
}

public static class TimeFormat
{
    /// <summary>"3:45" or "1:02:03".</summary>
    public static string Format(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    /// <summary>"1 hr 23 min", "45 min" or "40 sec".</summary>
    public static string FormatLong(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours} hr {time.Minutes} min"
        : time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes} min"
        : $"{time.Seconds} sec";
}

/// <summary>
/// When a song was played (UTC ticks) → "Today 14:32", "Yesterday 09:10", "Monday 18:00", "17 Nov 18:00", "17/11/2025 18:00".
/// With the parameter "day", only the day ("Today", "17 Nov").
/// </summary>
public sealed class PlayedAtConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is long ticks && ticks > 0
            ? Describe(new DateTime(ticks, DateTimeKind.Utc).ToLocalTime(), DateTime.Now, withTime: !Equals(parameter, "day"))
            : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public static string Describe(DateTime played, DateTime now, bool withTime)
    {
        var culture = CultureInfo.CurrentCulture;
        var days = (now.Date - played.Date).Days;
        var day = days switch
        {
            0 => "Today",
            1 => "Yesterday",
            > 1 and < 7 => played.ToString("dddd", culture),
            _ when played.Year == now.Year => played.ToString(culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM"), culture),
            _ => played.ToString("d", culture),
        };
        return withTime ? $"{day} {played.ToString("t", culture)}" : day;
    }
}

/// <summary>A play count → "1 play" / "12 plays".</summary>
public sealed class PlaysTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int plays ? plays == 1 ? "1 play" : $"{plays:N0} plays" : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A time listened → "2 hr 10 min" (Stats' time played).</summary>
public sealed class ListenedTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is TimeSpan time ? TimeFormat.FormatLong(time) : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// The second line of a Stats artist or album row: "[Artist · ]3 songs · 12 min listened". As a multi-binding (the row,
/// then its Listened) it goes up while the row's song plays.
/// </summary>
public sealed class StatsRowDetailConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture) =>
        Convert(values.Length > 0 ? values[0] : null, targetType, parameter, culture);

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        Ambertune.Core.Library.ArtistPlays artist => Detail(artist.Songs, artist.Listened),
        Ambertune.Core.Library.AlbumPlays album => $"{album.Album.Artist} · {Detail(album.Songs, album.Listened)}",
        _ => "",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static string Detail(int songs, TimeSpan listened) =>
        $"{(songs == 1 ? "1 song" : $"{songs:N0} songs")} · {TimeFormat.FormatLong(listened)} listened";
}
