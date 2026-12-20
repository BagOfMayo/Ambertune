using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>What an album tile can do. Implemented by pages that show album tiles.</summary>
public interface IAlbumActions
{
    void OpenAlbum(AlbumGroup album);

    void PlayAlbum(AlbumGroup album);

    /// <summary>Queue and playlist actions (shared with every song menu).</summary>
    SongActions SongActions { get; }
}

internal static class AlbumPlayback
{
    /// <summary>Plays the album from its first song (or a random one when shuffle is on).</summary>
    public static void Play(PlayerService player, AlbumGroup album)
    {
        if (album.Tracks.Count > 0)
        {
            _ = player.PlayAsync(album.Tracks, player.Shuffle ? Random.Shared.Next(album.Tracks.Count) : 0);
        }
    }
}
