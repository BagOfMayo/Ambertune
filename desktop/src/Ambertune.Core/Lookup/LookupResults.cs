namespace Ambertune.Core.Lookup;

/// <summary>Why a lookup failed.</summary>
public enum LookupFailure
{
    /// <summary>No internet connection, or MusicBrainz couldn't be reached or didn't answer in time.</summary>
    NoConnection,

    /// <summary>MusicBrainz stayed busy (it limits how many questions it answers).</summary>
    Busy,

    /// <summary>MusicBrainz doesn't know the release (any more).</summary>
    NotFound,

    /// <summary>Another error, or an answer Ambertune couldn't read.</summary>
    Failed,
}

/// <summary>A lookup failed; <see cref="Exception.Message"/> is a complete sentence for the user.</summary>
public sealed class LookupException(LookupFailure reason, string message, Exception? inner = null) : Exception(message, inner)
{
    public LookupFailure Reason { get; } = reason;
}

/// <summary>What a question to MusicBrainz is doing while the user waits.</summary>
public enum LookupStatus
{
    /// <summary>Waiting its turn: MusicBrainz answers one question a second.</summary>
    Waiting,

    /// <summary>MusicBrainz said it's busy: asking again after a pause.</summary>
    Busy,
}

/// <summary>
/// A search result to choose from: a song on a release (when one song is looked up) or a release (when an album is).
/// </summary>
public sealed record LookupCandidate
{
    public required string ReleaseId { get; init; }

    public string? ReleaseGroupId { get; init; }

    /// <summary>The song's recording (song searches only).</summary>
    public string? RecordingId { get; init; }

    /// <summary>The song's title on this release (song searches), or the release's title (album searches).</summary>
    public required string Title { get; init; }

    /// <summary>Who's credited for the song (song searches) or the release (album searches).</summary>
    public required string Artist { get; init; }

    /// <summary>The release's title.</summary>
    public required string Album { get; init; }

    /// <summary>When this release came out (0 when MusicBrainz doesn't know).</summary>
    public int Year { get; init; }

    /// <summary>"Album", "Single", "EP", "Compilation", "Live", "Soundtrack"... (null when unknown).</summary>
    public string? Kind { get; init; }

    /// <summary>"Official", "Promotion", "Bootleg"... (null when unknown).</summary>
    public string? Status { get; init; }

    /// <summary>Where it came out ("GB", "XW" for worldwide...).</summary>
    public string? Country { get; init; }

    /// <summary>"CD", "2×CD", "Digital Media", "12\" Vinyl"...</summary>
    public string? Format { get; init; }

    public int TrackCount { get; init; }

    /// <summary>The song's length (song searches).</summary>
    public TimeSpan? Length { get; init; }

    /// <summary>Where the song is on the release (song searches; 0 when unknown).</summary>
    public int Disc { get; init; }

    /// <summary>The song's track number on its disc (song searches; 0 when unknown).</summary>
    public int TrackNumber { get; init; }

    /// <summary>How well it fits what was searched for, by Ambertune's own measure (higher is better).</summary>
    public double Rank { get; init; }
}

/// <summary>An album (a release) as MusicBrainz has it.</summary>
/// <param name="Year">When the music first came out (the release group's first date), else the release's year; 0 if unknown.</param>
/// <param name="ReleaseYear">When this release (edition) came out; 0 if unknown.</param>
/// <param name="Genre">The genre most people chose for the album (null when none), like "Synth-pop".</param>
/// <param name="HasFrontCover">The Cover Art Archive has a front cover for this very release.</param>
public sealed record AlbumInfo(
    string ReleaseId,
    string? ReleaseGroupId,
    string Title,
    string AlbumArtist,
    int Year,
    int ReleaseYear,
    string? Genre,
    bool HasFrontCover,
    int DiscCount,
    IReadOnlyList<AlbumTrack> Tracks);

/// <summary>A track of an album: its disc, number on that disc, title, artist and length.</summary>
public sealed record AlbumTrack(int Disc, int Number, string Title, string Artist, TimeSpan? Length, string? RecordingId, string? Genre);

/// <summary>A song being looked up, with what it says about itself now (for matching it to a track).</summary>
public sealed record SongToMatch(string Title, string? Artist, int TrackNumber, int DiscNumber, TimeSpan Length, string FileName);

/// <summary>
/// The info a lookup has for one song: what its fields would become. Null for a field MusicBrainz has nothing for
/// (that field stays as it is).
/// </summary>
/// <param name="NoAlbum">The song is from a single, which isn't an album: its album, album artist and track and disc
/// numbers are emptied, not filled with the single's.</param>
public sealed record SongProposal(
    string Title,
    string Artist,
    string Album,
    string AlbumArtist,
    int TrackNumber,
    int? DiscNumber,
    int? Year,
    string? Genre,
    bool NoAlbum = false)
{
    /// <summary>The same song as from a single: no album, album artist, track or disc number.</summary>
    public SongProposal AsSingle() => this with { Album = "", AlbumArtist = "", TrackNumber = 0, DiscNumber = null, NoAlbum = true };
}
