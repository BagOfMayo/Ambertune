using System.Globalization;
using System.IO;
using System.Windows.Input;
using Ambertune.App.Converters;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>One line of facts about a song: "Plays" — "12 times". With <see cref="Open"/>, the value is a link (the album).</summary>
public sealed record SongFact(string Label, string Value, ICommand? Open = null, string Tip = "Open the album", string? Help = null)
{
    public bool IsLink => Open is not null;
}

/// <summary>The facts about a song shown under the big cover and at the bottom of its page.</summary>
public static class SongFacts
{
    /// <summary>The song's plays: how many, the time listened in all, the first and the last.</summary>
    public static (int Count, TimeSpan Listened, long FirstUtcTicks, long LastUtcTicks) PlaysOf(Track song, IEnumerable<PlayRecord> plays)
    {
        var count = 0;
        long ms = 0, first = 0, last = 0;
        foreach (var play in plays)
        {
            if (!string.Equals(play.Path, song.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            count++;
            ms += play.ListenedMs;
            first = first == 0 ? play.PlayedUtcTicks : Math.Min(first, play.PlayedUtcTicks);
            last = Math.Max(last, play.PlayedUtcTicks);
        }

        return (count, TimeSpan.FromMilliseconds(ms), first, last);
    }

    public const string TimePlayedLabel = "Time listened";

    /// <summary>What "Plays" means (the "?" next to it on the song's page).</summary>
    public const string PlaysHelp =
        "How many times the song was really played. A play counts once you've listened to half the song, or 4 minutes "
        + "if that comes first. Only time it's actually playing counts: pauses and jumping ahead don't. Playing it again "
        + "(repeat, or Previous to start it over) is a new play.";

    /// <summary>What "Time listened" means (the "?" next to it on the song's page).</summary>
    public const string TimeListenedHelp =
        "All the time you've spent listening to this song, added up. Pauses and jumping ahead don't count. Listens too "
        + "short to be a play count too, once they reach 10 seconds; anything shorter is left out. While the song "
        + "plays, the time goes up as you listen.";

    /// <summary>
    /// The song's time played changed while it plays: the "Time listened" line in <paramref name="facts"/> gets the new
    /// time (only that line is replaced).
    /// </summary>
    public static void UpdateTimePlayed(IList<SongFact> facts, TimeSpan listened)
    {
        var text = ListenedText(listened);
        for (var i = 0; i < facts.Count; i++)
        {
            if (facts[i].Label == TimePlayedLabel && facts[i].Value != text)
            {
                facts[i] = facts[i] with { Value = text };
            }
        }
    }

    /// <summary>"Not played yet", "Once", "12 times".</summary>
    public static string PlaysText(int count) => count switch { 0 => "Not played yet", 1 => "Once", _ => $"{count:N0} times" };

    /// <summary>The time listened: "45 s", "12 min 5 s", "3 h 20 min".</summary>
    public static string ListenedText(TimeSpan time) => time.TotalSeconds < 1 ? "None yet"
        : time.TotalMinutes < 1 ? $"{time.Seconds} s"
        : time.TotalHours < 1 ? $"{time.Minutes} min {time.Seconds} s"
        : $"{(int)time.TotalHours:N0} h {time.Minutes} min";

    /// <summary>"Today 14:05", "Yesterday 09:12", or "3 Nov 2026".</summary>
    public static string When(long utcTicks)
    {
        var time = new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime();
        var days = (DateTime.Today - time.Date).Days;
        return days switch
        {
            0 => $"Today {time:t}",
            1 => $"Yesterday {time:t}",
            _ => time.ToString("d MMM yyyy", CultureInfo.CurrentCulture),
        };
    }

    /// <summary>"4.2 MB", "820 KB".</summary>
    public static string Size(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / (1024.0 * 1024):0.#} MB"
        : $"{Math.Max(1, bytes / 1024):N0} KB";

    /// <summary>"FLAC", "MP3".</summary>
    public static string Kind(Track song) => Path.GetExtension(song.FilePath).TrimStart('.').ToUpperInvariant();

    public static bool HasAlbum(Track song) => !string.IsNullOrWhiteSpace(song.Album) && song.Album != Track.UnknownAlbum;

    /// <summary>"3 of 12" (· disc 2), or the number alone.</summary>
    public static string TrackText(Track song, AlbumGroup? album)
    {
        var count = album?.Tracks.Count ?? 0;
        var number = count >= song.TrackNumber ? $"{song.TrackNumber} of {count}" : song.TrackNumber.ToString(CultureInfo.CurrentCulture);
        return song.DiscNumber > 1 ? $"{number} · disc {song.DiscNumber}" : number;
    }

    /// <summary>Everything about the song and its file, for the bottom of its page.</summary>
    public static List<SongFact> Details(Track song, AlbumGroup? album, IEnumerable<PlayRecord> plays, TimeSpan listened, ICommand? openAlbum, ICommand? showFile = null)
    {
        var facts = new List<SongFact>();
        var culture = CultureInfo.CurrentCulture;
        if (HasAlbum(song))
        {
            facts.Add(new("Album", song.Album, openAlbum));
        }

        if (!string.IsNullOrWhiteSpace(song.AlbumArtist))
        {
            facts.Add(new("Album artist", song.AlbumArtist));
        }

        if (song.TrackNumber > 0)
        {
            facts.Add(new("Track", TrackText(song, album)));
        }

        if (song.Year > 0)
        {
            facts.Add(new("Year", song.Year.ToString(culture)));
        }

        if (!string.IsNullOrWhiteSpace(song.Genre))
        {
            facts.Add(new("Genre", song.Genre.Replace(";", ",")));
        }

        if (song.Duration > TimeSpan.Zero)
        {
            facts.Add(new("Length", TimeFormat.Format(song.Duration)));
        }

        facts.Add(new("Rating", song.Rating > 0 ? new string('★', song.Rating) + new string('☆', 5 - song.Rating) : "Not rated"));
        facts.Add(new("Liked", song.LikedUtcTicks is { } liked ? When(liked) : "No"));

        var (count, _, first, last) = PlaysOf(song, plays);
        facts.Add(new("Plays", PlaysText(count), Help: PlaysHelp));
        facts.Add(new(TimePlayedLabel, ListenedText(listened), Help: TimeListenedHelp));
        if (first > 0)
        {
            facts.Add(new("First played", When(first)));
        }

        if (last > 0)
        {
            facts.Add(new("Last played", When(last)));
        }

        if (song.DateAddedUtcTicks > 0)
        {
            facts.Add(new("Added", When(song.DateAddedUtcTicks)));
        }

        if (song.ModifiedUtcTicks > 0)
        {
            facts.Add(new("File changed", When(song.ModifiedUtcTicks)));
        }

        facts.Add(new("File type", Kind(song)));
        if (song.FileSize > 0)
        {
            facts.Add(new("Size", Size(song.FileSize)));
            if (song.Duration.TotalSeconds >= 1)
            {
                facts.Add(new("Bitrate", $"about {song.FileSize * 8 / 1000 / song.Duration.TotalSeconds:N0} kbps"));
            }
        }

        if (song.Loudness is { } lufs && lufs > LoudnessService.NotMeasurable)
        {
            facts.Add(new("Loudness", $"{lufs:0.0} LUFS"));
        }

        facts.Add(new("File name", song.FileName));
        var folder = Path.GetDirectoryName(song.FilePath) ?? "";
        facts.Add(new("Folder", folder, showFile, "Open the folder with the song selected"));
        return facts;
    }
}
