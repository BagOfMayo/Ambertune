using Microsoft.Data.Sqlite;
using Ambertune.Core;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.Services;

/// <summary>Liking songs, albums and playlists from the user's side (heart buttons and menus), each confirmed with a short toast.</summary>
public sealed class LikeActions(LikeService likes, PlaylistService playlists, NotificationService notifications, UndoActions undo)
{
    /// <summary>A heart button was clicked: likes or unlikes its song or playlist.</summary>
    public void Toggle(object item)
    {
        switch (item)
        {
            case Track track:
                SetLiked([track], !track.IsLiked);
                break;
            case PlaylistEntry { IsMissing: false } entry:
                SetLiked([entry.Track], !entry.Track.IsLiked);
                break;
            case QueueItem queued:
                SetLiked([queued.Track], !queued.Track.IsLiked);
                break;
            case Playlist playlist:
                SetLiked(playlist, !playlist.IsLiked);
                break;
            case AlbumGroup album:
                SetLiked(album, !album.IsLiked);
                break;
        }
    }

    public void SetLiked(AlbumGroup album, bool liked)
    {
        var key = album.Key;
        var before = likes.AlbumLikes.TryGetValue(key, out var ticks) ? ticks : (long?)null;
        try
        {
            likes.SetLiked(album, liked);
        }
        catch (SqliteException ex)
        {
            Log.Error("Saving an album like failed.", ex);
            notifications.Show($"Couldn't save that: {ex.Message}", isError: true);
            return;
        }

        var title = album.Title;
        Done(liked ? $"Added \"{title}\" to Liked" : $"Removed \"{title}\" from Liked", liked, $"\"{title}\"",
            () => likes.SetAlbumLikedTime(key, before));
    }

    /// <param name="label">How to name the songs in the toast (e.g. an album title); defaults to the title or count.</param>
    public void SetLiked(IReadOnlyList<Track> tracks, bool liked, string? label = null)
    {
        if (tracks.Count == 0)
        {
            return;
        }

        var before = tracks.Distinct().Select(t => (t, t.LikedUtcTicks)).ToList();
        try
        {
            likes.SetLiked(tracks, liked);
        }
        catch (SqliteException ex)
        {
            Log.Error("Saving a like failed.", ex);
            notifications.Show($"Couldn't save that: {ex.Message}", isError: true);
            return;
        }

        var what = label ?? (tracks.Count == 1 ? $"\"{tracks[0].Title}\"" : $"{tracks.Count} songs");
        Done(liked ? $"Added {what} to Liked" : $"Removed {what} from Liked", liked, what, () => likes.SetLikedTimes(before));
    }

    public void SetLiked(Playlist playlist, bool liked)
    {
        var before = playlist.LikedUtcTicks;
        var id = playlist.Id;
        try
        {
            playlists.SetLiked(playlist, liked);
        }
        catch (SqliteException ex)
        {
            Log.Error("Saving a playlist like failed.", ex);
            notifications.Show($"Couldn't save that: {ex.Message}", isError: true);
            return;
        }

        var name = playlist.Name;
        Done(liked ? $"Added \"{name}\" to Liked" : $"Removed \"{name}\" from Liked", liked, $"\"{name}\"", () =>
        {
            if (playlists.Find(id) is { } target)
            {
                playlists.SetLikedTime(target, before);
            }
        });
    }

    // The toast, with Undo putting the likes back as they were (with their old times, so the Liked list keeps its order).
    private void Done(string message, bool liked, string what, Action putBack) =>
        undo.Done(message, liked ? $"Like {what}" : $"Unlike {what}", () =>
        {
            putBack();
            return liked ? $"Took {what} out of Liked again" : $"Put {what} back in Liked";
        });
}
