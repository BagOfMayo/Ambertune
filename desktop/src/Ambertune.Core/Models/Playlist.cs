using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ambertune.Core.Models;

/// <summary>
/// A user playlist: an ordered list of songs. A smart playlist (<see cref="Rules"/> set) fills itself with the songs that
/// match its rules, and keeps up as songs, likes, ratings and plays change; nothing is added to it by hand.
/// </summary>
public sealed partial class Playlist : ObservableObject
{
    [ObservableProperty]
    private string _name = "";

    /// <summary>When the user liked the playlist (UTC ticks), or null. Change it through the playlist service.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLiked))]
    private long? _likedUtcTicks;

    /// <summary>
    /// A picture chosen for the playlist itself (an id in the cover store), or null to show its first song's cover. It
    /// lives in Ambertune only; the songs keep their covers. Change it through the playlist service.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverId))]
    private string? _ownCoverId;

    /// <summary>A smart playlist's rules; null for a playlist whose songs the user chooses. Change them through the playlist service.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSmart))]
    private SmartRules? _rules;

    public Playlist(long id, string name)
    {
        Id = id;
        Name = name;
        Entries.CollectionChanged += (_, e) =>
        {
            if (e.Action != NotifyCollectionChangedAction.Move)
            {
                OnPropertyChanged(nameof(SongCountText));
            }

            OnPropertyChanged(nameof(CoverId)); // the first song may be another one now
        };
    }

    public long Id { get; }

    public bool IsLiked => LikedUtcTicks is not null;

    /// <summary>The playlist fills itself from its <see cref="Rules"/>.</summary>
    public bool IsSmart => Rules is not null;

    /// <summary>The picture to show: the playlist's own, else the cover of its first song that has one (null: placeholder).</summary>
    public string? CoverId => OwnCoverId ?? Entries.FirstOrDefault(e => !e.IsMissing && e.Track.CoverId is not null)?.Track.CoverId;

    /// <summary>"1 song", "12 songs" (missing files included, as the list shows them).</summary>
    public string SongCountText => Entries.Count == 1 ? "1 song" : $"{Entries.Count:N0} songs";

    /// <summary>
    /// Entries in playlist order (hidden songs left out). Change them through the playlist service so they get saved.
    /// </summary>
    public ObservableCollection<PlaylistEntry> Entries { get; } = new();

    /// <summary>
    /// The playlist as it's stored: every song in order, hidden ones included (<see cref="Entries"/> leaves those out).
    /// The playlist service keeps it, so a hidden song keeps its place for when it comes back.
    /// </summary>
    internal List<string> StoredPaths { get; set; } = [];

    /// <summary>The songs that can actually be played (files that exist), in order.</summary>
    public IReadOnlyList<Track> PlayableTracks => Entries.Where(e => !e.IsMissing).Select(e => e.Track).ToList();

    public TimeSpan Duration => TimeSpan.FromTicks(Entries.Where(e => !e.IsMissing).Sum(e => e.Track.Duration.Ticks));

    /// <summary>Songs got new covers or files went missing or came back: the picture shown may have changed.</summary>
    public void RefreshCover() => OnPropertyChanged(nameof(CoverId));

    public override string ToString() => Name;
}

/// <summary>
/// One song in a playlist. Stored by file path; if the file is not in the library (moved, deleted, drive unplugged)
/// the entry stays in the playlist as "missing" and comes back to life when the file returns.
/// </summary>
public sealed partial class PlaylistEntry : ObservableObject
{
    [ObservableProperty]
    private Track _track = null!;

    [ObservableProperty]
    private bool _isMissing;

    public PlaylistEntry(string filePath, Track? track)
    {
        FilePath = filePath;
        Resolve(track);
    }

    public string FilePath { get; private set; }

    /// <summary>The song's file was renamed: point at the new path.</summary>
    public void Repoint(string filePath, Track track)
    {
        FilePath = filePath;
        Resolve(track);
    }

    /// <summary>Links the entry to its library song, or shows it as missing when <paramref name="track"/> is null.</summary>
    public void Resolve(Track? track)
    {
        Track = track ?? new Track
        {
            FilePath = FilePath,
            Title = Path.GetFileNameWithoutExtension(FilePath),
            Artist = "Missing file",
            Album = "",
        };
        IsMissing = track is null;
    }

    public override string ToString() => Track.ToString();
}
