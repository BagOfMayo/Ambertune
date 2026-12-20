using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.Services;

/// <summary>What a picture is for: songs, or an album's or an artist's own picture.</summary>
public abstract record CoverTarget
{
    /// <summary>How to name it in messages, e.g. "Ocean Drive" (with quotes) or "3 songs".</summary>
    public abstract string Name { get; }
}

/// <summary>Songs: the picture becomes each song's cover, written into the song files.</summary>
public sealed record SongsCoverTarget(IReadOnlyList<Track> Tracks, string? Label = null) : CoverTarget
{
    public override string Name => Label is null
        ? Tracks.Count == 1 ? $"\"{Tracks[0].Title}\"" : $"{Tracks.Count} songs"
        : Tracks.Count == 1 ? Label : $"{Label} ({Tracks.Count} songs)";
}

/// <summary>An album's own cover: shown for the album only, while its songs keep their own covers.</summary>
public sealed record AlbumCoverTarget(AlbumGroup Album) : CoverTarget
{
    public override string Name => $"\"{Album.Title}\"";
}

/// <summary>An artist's own picture: shown for the artist only.</summary>
public sealed record ArtistPictureTarget(ArtistGroup Artist) : CoverTarget
{
    public override string Name => $"\"{Artist.Name}\"";
}

/// <summary>A genre's, year's or decade's own cover: shown for it only, while its songs keep their own covers.</summary>
public sealed record TagGroupCoverTarget(TagGroup Group) : CoverTarget
{
    public override string Name => $"\"{Group.Name}\"";
}

/// <summary>A playlist's own cover: shown for the playlist only, while its songs keep their own covers.</summary>
public sealed record PlaylistCoverTarget(Playlist Playlist) : CoverTarget
{
    public override string Name => $"\"{Playlist.Name}\"";
}

/// <summary>A picture to use: a file (read later, off the UI thread) or bytes taken from a drop or the clipboard.</summary>
public sealed record PictureSource(string? FilePath, byte[]? Data);
