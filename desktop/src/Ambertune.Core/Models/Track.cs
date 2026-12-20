using CommunityToolkit.Mvvm.ComponentModel;

namespace Ambertune.Core.Models;

/// <summary>
/// One audio file in the library. The library keeps exactly one instance per file, so every view
/// (songs, albums, queue, playlists) shares it and sees metadata changes immediately.
/// </summary>
public sealed partial class Track : ObservableObject
{
    public const string UnknownArtist = "Unknown Artist";
    public const string UnknownAlbum = "Unknown Album";

    /// <summary>Database id (0 until the track has been saved).</summary>
    public long Id { get; set; }

    private string _filePath = "";

    /// <summary>Full path of the audio file.</summary>
    public string FilePath
    {
        get => _filePath;
        init => _filePath = value;
    }

    public long FileSize { get; set; }

    public long ModifiedUtcTicks { get; set; }

    public long DateAddedUtcTicks { get; set; }

    [ObservableProperty]
    private string _title = "";

    [ObservableProperty]
    private string _artist = UnknownArtist;

    [ObservableProperty]
    private string _album = UnknownAlbum;

    [ObservableProperty]
    private string? _albumArtist;

    [ObservableProperty]
    private int _trackNumber;

    [ObservableProperty]
    private int _discNumber;

    [ObservableProperty]
    private int _year;

    [ObservableProperty]
    private string? _genre;

    [ObservableProperty]
    private TimeSpan _duration;

    /// <summary>The star rating, 0 (none) to 5: in the file's tags (see Library.SongRating), so other players see it.</summary>
    [ObservableProperty]
    private int _rating;

    /// <summary>Cover extracted from the file's own tags (an id in the cover store).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverId))]
    private string? _embeddedCoverId;

    /// <summary>
    /// A new cover waiting to be written into the file (it was in use, e.g. playing): shown meanwhile, instead of the
    /// embedded one. Null otherwise; a song's cover always ends up in its file.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverId))]
    private string? _customCoverId;

    /// <summary>
    /// Integrated loudness in LUFS (from the file's ReplayGain tags, or measured by Ambertune); null until known.
    /// <see cref="Playback.LoudnessService.NotMeasurable"/> for a song that couldn't be measured.
    /// </summary>
    public double? Loudness { get; set; }

    /// <summary>The highest sample level (1.0 = full scale), when the loudness is known.</summary>
    public double? Peak { get; set; }

    /// <summary>When the user liked this song (UTC ticks), or null. Kept up to date by the like service.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLiked))]
    private long? _likedUtcTicks;

    /// <summary>The song is in the user's Liked songs.</summary>
    public bool IsLiked => LikedUtcTicks is not null;

    /// <summary>The song has its own sound settings (equalizer, mono). Kept up to date by the song sound service.</summary>
    [ObservableProperty]
    private bool _hasOwnSound;

    /// <summary>The cover to display, or null for the placeholder.</summary>
    public string? CoverId => CustomCoverId ?? EmbeddedCoverId;

    public string FileName => Path.GetFileName(FilePath);

    /// <summary>The file was renamed (by Ambertune): the song now lives at <paramref name="filePath"/>.</summary>
    public void MoveTo(string filePath)
    {
        _filePath = filePath;
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(FileName));
    }

    /// <summary>Copies file-derived metadata from a freshly scanned instance, keeping identity and a waiting cover.</summary>
    public void UpdateFrom(Track scanned)
    {
        FileSize = scanned.FileSize;
        ModifiedUtcTicks = scanned.ModifiedUtcTicks;
        Title = scanned.Title;
        Artist = scanned.Artist;
        Album = scanned.Album;
        AlbumArtist = scanned.AlbumArtist;
        TrackNumber = scanned.TrackNumber;
        DiscNumber = scanned.DiscNumber;
        Year = scanned.Year;
        Genre = scanned.Genre;
        Rating = scanned.Rating;
        Duration = scanned.Duration;
        EmbeddedCoverId = scanned.EmbeddedCoverId;
        Loudness = scanned.Loudness;
        Peak = scanned.Peak;
    }

    public override string ToString() => $"{Artist} - {Title}";
}
