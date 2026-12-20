using System.Text.Json.Serialization;

namespace Ambertune.Core.Lookup;

// The parts of MusicBrainz's JSON answers that Ambertune reads (https://musicbrainz.org/doc/MusicBrainz_API).
// A search lists a medium's matching tracks under "track"; looking up a release lists all of them under "tracks".

internal sealed class MbRecordingList
{
    [JsonPropertyName("recordings")]
    public List<MbRecording> Recordings { get; set; } = [];
}

internal sealed class MbReleaseList
{
    [JsonPropertyName("releases")]
    public List<MbRelease> Releases { get; set; } = [];
}

internal sealed class MbRecording
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("score")]
    public int Score { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    /// <summary>Milliseconds.</summary>
    [JsonPropertyName("length")]
    public int? Length { get; set; }

    [JsonPropertyName("artist-credit")]
    public List<MbArtistCredit>? ArtistCredit { get; set; }

    [JsonPropertyName("first-release-date")]
    public string? FirstReleaseDate { get; set; }

    [JsonPropertyName("releases")]
    public List<MbRelease>? Releases { get; set; }

    [JsonPropertyName("genres")]
    public List<MbGenre>? Genres { get; set; }
}

internal sealed class MbArtistCredit
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("joinphrase")]
    public string? JoinPhrase { get; set; }
}

internal sealed class MbRelease
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("score")]
    public int Score { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    /// <summary>"Official", "Promotion", "Bootleg"...; often missing.</summary>
    [JsonPropertyName("status")]
    public string? Status { get; set; }

    /// <summary>"2011", "2011-05" or "2011-05-17".</summary>
    [JsonPropertyName("date")]
    public string? Date { get; set; }

    [JsonPropertyName("country")]
    public string? Country { get; set; }

    [JsonPropertyName("artist-credit")]
    public List<MbArtistCredit>? ArtistCredit { get; set; }

    [JsonPropertyName("release-group")]
    public MbReleaseGroup? ReleaseGroup { get; set; }

    [JsonPropertyName("track-count")]
    public int TrackCount { get; set; }

    [JsonPropertyName("media")]
    public List<MbMedium>? Media { get; set; }

    [JsonPropertyName("genres")]
    public List<MbGenre>? Genres { get; set; }

    [JsonPropertyName("cover-art-archive")]
    public MbCoverArt? CoverArtArchive { get; set; }
}

internal sealed class MbReleaseGroup
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>"Album", "Single", "EP", "Broadcast", "Other".</summary>
    [JsonPropertyName("primary-type")]
    public string? PrimaryType { get; set; }

    /// <summary>"Compilation", "Live", "Soundtrack", "Remix", "DJ-mix"...</summary>
    [JsonPropertyName("secondary-types")]
    public List<string>? SecondaryTypes { get; set; }

    [JsonPropertyName("first-release-date")]
    public string? FirstReleaseDate { get; set; }

    [JsonPropertyName("genres")]
    public List<MbGenre>? Genres { get; set; }
}

internal sealed class MbMedium
{
    /// <summary>The disc number (1 for the first).</summary>
    [JsonPropertyName("position")]
    public int Position { get; set; }

    /// <summary>"CD", "Digital Media", "12\" Vinyl"...</summary>
    [JsonPropertyName("format")]
    public string? Format { get; set; }

    [JsonPropertyName("track-count")]
    public int TrackCount { get; set; }

    /// <summary>In a search: how many tracks of this medium come before the ones listed.</summary>
    [JsonPropertyName("track-offset")]
    public int? TrackOffset { get; set; }

    /// <summary>A search's matching tracks.</summary>
    [JsonPropertyName("track")]
    public List<MbTrack>? Track { get; set; }

    /// <summary>A looked-up release's tracks.</summary>
    [JsonPropertyName("tracks")]
    public List<MbTrack>? Tracks { get; set; }
}

internal sealed class MbTrack
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    /// <summary>The track's place on its medium (1 for the first); not in search answers.</summary>
    [JsonPropertyName("position")]
    public int? Position { get; set; }

    /// <summary>The number printed on the release: "7", or "A1" on a vinyl.</summary>
    [JsonPropertyName("number")]
    public string? Number { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    /// <summary>Milliseconds.</summary>
    [JsonPropertyName("length")]
    public int? Length { get; set; }

    [JsonPropertyName("artist-credit")]
    public List<MbArtistCredit>? ArtistCredit { get; set; }

    [JsonPropertyName("recording")]
    public MbRecording? Recording { get; set; }
}

internal sealed class MbGenre
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>How many people chose it.</summary>
    [JsonPropertyName("count")]
    public int Count { get; set; }
}

internal sealed class MbCoverArt
{
    /// <summary>The Cover Art Archive has a front cover for this release.</summary>
    [JsonPropertyName("front")]
    public bool Front { get; set; }
}
