using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Library;

/// <summary>Deletes a file the way the user can undo (the Recycle Bin).</summary>
public interface IFileRecycler
{
    /// <exception cref="IOException">The file couldn't be moved (in use, read-only, gone...); the message says why.</exception>
    void Recycle(string path);
}

/// <summary>What removing copies did: the copies that went, and the ones that couldn't (with the reason).</summary>
public sealed record DuplicateRemoval(IReadOnlyList<Track> Removed, IReadOnlyList<(Track Copy, string Reason)> Failed);

/// <summary>
/// Removes the extra copies of a song: their files go to the Recycle Bin, and what belonged to them moves to the copy
/// that stays (its like, its places in playlists, its plays); they leave the queue and the library. Use from the UI thread.
/// </summary>
public sealed class DuplicateRemover(
    LibraryService library,
    LikeService likes,
    PlaylistService playlists,
    PlayHistoryService history,
    PlayerService player,
    IFileRecycler recycler,
    SongSoundService? sounds = null)
{
    public DuplicateRemoval Remove(Track keep, IReadOnlyList<Track> copies)
    {
        var removed = new List<Track>();
        var failed = new List<(Track, string)>();
        foreach (var copy in copies.Where(c => !ReferenceEquals(c, keep)).Distinct())
        {
            if (ReferenceEquals(copy, player.CurrentTrack))
            {
                failed.Add((copy, "it's the song in the player (play another song, then try again)"));
                continue;
            }

            try
            {
                recycler.Recycle(copy.FilePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Couldn't move the duplicate '{copy.FilePath}' to the Recycle Bin.", ex);
                failed.Add((copy, ex.Message));
                continue;
            }

            likes.MoveLike(copy, keep);
            sounds?.Move(copy, keep);
            playlists.ReplaceSong(copy, keep);
            history.MovePlays(copy.FilePath, keep.FilePath);
            foreach (var item in player.Queue.Items.Where(i => ReferenceEquals(i.Track, copy)).ToList())
            {
                player.Queue.Remove(item);
            }

            removed.Add(copy);
        }

        if (removed.Count > 0)
        {
            library.ApplyDeleted(removed.Select(t => t.FilePath).ToList());
        }

        return new DuplicateRemoval(removed, failed);
    }
}
