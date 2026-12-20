using System.IO;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Ambertune.Core;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Lookup;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.Services;

/// <summary>
/// Editing song info from the user's side: reads the files' tags, shows the editor (one song or many), and saves only
/// what differs in each file, with progress and a short summary. An album's own cover and an artist's own picture
/// follow when an album or artist is renamed. Edits waiting for a file (the song playing) are written once the player
/// has moved on. A cover chosen in "Find online" is saved into the files along with the info.
/// </summary>
public sealed class SongInfoActions
{
    private readonly TagEditService _edits;
    private readonly LibraryService _library;
    private readonly LibraryBrowser _browser;
    private readonly ArtworkService _artwork;
    private readonly LikeService _likes;
    private readonly NotificationService _notifications;
    private readonly IDialogService _dialogs;
    private readonly UndoActions _undo;
    private readonly MusicBrainzClient _online;
    private readonly CoverService _covers;
    private readonly DispatcherTimer _retryTimer;

    public SongInfoActions(
        TagEditService edits,
        LibraryService library,
        LibraryBrowser browser,
        ArtworkService artwork,
        NotificationService notifications,
        IDialogService dialogs,
        PlayerService player,
        LikeService likes,
        UndoActions undo,
        MusicBrainzClient online,
        CoverService covers)
    {
        _likes = likes;
        _undo = undo;
        _online = online;
        _covers = covers;
        _edits = edits;
        _library = library;
        _browser = browser;
        _artwork = artwork;
        _notifications = notifications;
        _dialogs = dialogs;

        _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _retryTimer.Tick += async (_, _) =>
        {
            _retryTimer.Stop();
            await RetryWaitingAsync();
        };

        // A new song (or stopping) releases the previous song's file: write any edit that was waiting for it.
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.CurrentTrack) or nameof(PlayerService.State) && _edits.HasWaitingWrites)
            {
                _retryTimer.Stop();
                _retryTimer.Start();
            }
        };
    }

    /// <param name="label">How to name the songs in messages (e.g. an album title in quotes); defaults to the title or count.</param>
    /// <param name="focusLyrics">Start in the lyrics box (from the lyrics page).</param>
    /// <param name="findOnline">Start "Find online" at once (Tidy up's missing covers).</param>
    /// <remarks>
    /// Never throws: it's started without being awaited (from menus and keys), so an error is logged and shown here
    /// instead of getting lost.
    /// </remarks>
    public async Task EditAsync(IReadOnlyList<Track> tracks, string? label = null, bool focusLyrics = false, bool findOnline = false)
    {
        try
        {
            await EditCoreAsync(tracks, label, focusLyrics, findOnline);
        }
        catch (Exception ex)
        {
            Log.Error("Editing song info failed.", ex);
            _notifications.Show($"Something went wrong while saving the song info: {ex.Message} (details are in the log)", isError: true);
        }
    }

    private async Task EditCoreAsync(IReadOnlyList<Track> tracks, string? label, bool focusLyrics, bool findOnline)
    {
        // Library songs only (a playlist's missing entry is just a placeholder), each once.
        var songs = tracks.Where(t => ReferenceEquals(_library.FindTrack(t.FilePath), t)).Distinct().ToList();
        if (songs.Count == 0)
        {
            _notifications.Show("This song's file is missing, so its info can't be edited.", isError: true);
            return;
        }

        var before = await _edits.ReadTagsAsync(songs);
        var form = new SongInfoForm(songs, before) { RenamePattern = _edits.RenamePattern, FocusLyrics = focusLyrics, StartFindOnline = findOnline, Online = _online };
        if (!_dialogs.EditSongInfo(form))
        {
            return;
        }

        var edits = songs.Select((song, i) => (song, form.ChangesFor(i))).ToList();
        var changed = edits.Count(e => !e.Item2.IsEmpty);
        var cover = form.NewCover;
        if (changed == 0 && !form.RenameFiles && cover is null)
        {
            _notifications.Show("Nothing to save: the files already have this info.");
            return;
        }

        var what = label ?? (changed == 1 ? $"\"{edits.First(e => !e.Item2.IsEmpty).song.Title}\""
            : changed == 0 ? (songs.Count == 1 ? $"\"{songs[0].Title}\"" : $"{songs.Count} songs") : $"{changed} songs");
        if (changed == 0 && !form.RenameFiles)
        {
            // Only the cover from "Find online" is new.
            if (await SaveCoverAsync(songs, cover!) is { } coverOnly)
            {
                _notifications.Show(CoverSummary(coverOnly, what), isError: coverOnly.NotWritable > 0);
            }

            return;
        }

        // How to take it back: each changed field gets its old value, and a renamed file its old name.
        var undo = songs.Select((song, i) => (song, edits[i].Item2.Undoing(before[i]) with
        {
            FileName = form.RenameFiles ? Path.GetFileNameWithoutExtension(song.FilePath) : null,
        })).ToList();
        var result = await SaveAsync(edits, form.RenameFiles);
        if (result is null)
        {
            return;
        }

        var covered = cover is null ? null : await SaveCoverAsync(songs, cover);
        if (result.Saved + result.Waiting == 0)
        {
            // Nothing was saved: don't say "Saved".
            _notifications.Show(NothingSaved(result, what, covered), isError: true);
            return;
        }

        var summary = Summary(result, what, covered);

        _undo.Done(summary, $"Edit the info of {what}", async () =>
        {
            var undone = await SaveAsync(undo, renameFiles: false);
            return undone is null ? $"Couldn't put back the old info of {what}"
                : $"Put back the old info of {what}" + (undone.Renamed == 0 ? "" : undone.Renamed == 1 ? " and its file name" : " and their file names");
        });
    }

    /// <summary>
    /// Saves changes made without the editor (Tidy up's capitalisation fixes), with undo: each changed field gets its old
    /// value back. <paramref name="what"/> names them in messages ("12 songs"). Returns how many songs were saved (0 when
    /// nothing could be).
    /// </summary>
    public async Task<int> SaveChangesAsync(IReadOnlyList<(Track Track, TagChanges Changes)> edits, string what, string undoDescription)
    {
        var songs = edits.Select(e => e.Track).ToList();
        var before = await _edits.ReadTagsAsync(songs);
        var undo = edits.Select((e, i) => (e.Track, e.Changes.Undoing(before[i]))).ToList();
        var result = await SaveAsync(edits, renameFiles: false);
        if (result is null)
        {
            return 0;
        }

        if (result.Saved + result.Waiting == 0)
        {
            _notifications.Show(NothingSaved(result, what, null), isError: true);
            return 0;
        }

        _undo.Done(Summary(result, what), undoDescription, async () =>
        {
            var undone = await SaveAsync(undo, renameFiles: false);
            return undone is null ? $"Couldn't put back the old info of {what}" : $"Put back the old info of {what}";
        });
        return result.Saved + result.Waiting;
    }

    // Saves the edits (with progress), lets album, artist, genre and year pictures follow a rename, and returns what
    // happened; null (after an error toast) when it failed.
    private async Task<TagEditResult?> SaveAsync(IReadOnlyList<(Track Track, TagChanges Changes)> edits, bool renameFiles)
    {
        var pictures = PicturesThatMayMove(edits.Select(e => e.Track).ToList());
        var progress = new Progress<CoverProgress>(p =>
        {
            if (p.Total > 1 && p.Done < p.Total)
            {
                _notifications.Show($"Saving song info… {p.Done + 1} of {p.Total}");
            }
        });

        TagEditResult result;
        try
        {
            result = await _edits.SaveAsync(edits, progress, renameFiles);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Error("Saving song info failed.", ex);
            _notifications.Show($"Couldn't save the song info: {ex.Message}", isError: true);
            return null;
        }

        _browser.Rebuild();
        FollowRenames(pictures);
        return result;
    }

    // Saves the cover from "Find online" into the songs' files (with progress); null (after an error toast) when it failed.
    private async Task<CoverResult?> SaveCoverAsync(IReadOnlyList<Track> songs, byte[] cover)
    {
        var progress = new Progress<CoverProgress>(p =>
        {
            if (p.Total > 1 && p.Done < p.Total)
            {
                _notifications.Show($"Saving the cover into the music files… {p.Done + 1} of {p.Total}");
            }
        });

        try
        {
            return await _covers.SetCoverAsync(songs, cover, progress);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Error("Saving a cover from Find online failed.", ex);
            _notifications.Show($"Couldn't save the cover: {ex.Message}", isError: true);
            return null;
        }
    }

    /// <summary>Writes edits that were waiting for their file. Errors are logged; the edits stay queued.</summary>
    public async Task RetryWaitingAsync()
    {
        try
        {
            await _edits.RetryWaitingAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Warn("Writing song info that was waiting for its file failed.", ex);
        }
        catch (Exception ex)
        {
            Log.Error("Updating Ambertune after writing waiting song info failed.", ex);
        }
    }

    // Albums, artists, genres and years of these songs that have a picture of their own (it should follow them if they're renamed).
    private List<(ArtworkKind Kind, string Key, List<Track> Tracks)> PicturesThatMayMove(IReadOnlyList<Track> songs)
    {
        var edited = songs.ToHashSet();
        var index = _browser.Index;
        return index.Albums.Where(a => (a.OwnCoverId is not null || a.IsLiked) && a.Tracks.Any(edited.Contains))
            .Select(a => (ArtworkKind.Album, a.Key, a.Tracks.ToList()))
            .Concat(index.Artists.Where(a => a.OwnCoverId is not null && a.Tracks.Any(edited.Contains))
                .Select(a => (ArtworkKind.Artist, a.Key, a.Tracks.ToList())))
            .Concat(index.Genres.Concat(index.Years).Where(g => g.OwnCoverId is not null && g.Tracks.Any(edited.Contains))
                .Select(g => (g.ArtworkKind, g.Key, g.Tracks.ToList())))
            .ToList();
    }

    // An album, artist, genre or year that is gone after the edit, because all its songs moved to another name together,
    // takes its picture along.
    private void FollowRenames(List<(ArtworkKind Kind, string Key, List<Track> Tracks)> pictures)
    {
        var index = _browser.Index;
        foreach (var (kind, key, tracks) in pictures)
        {
            string? newKey;
            if (kind == ArtworkKind.Album)
            {
                newKey = index.FindAlbum(key) is null && index.FindAlbumOf(tracks[0]) is { } album && tracks.All(album.Tracks.Contains)
                    ? album.Key
                    : null;
            }
            else if (kind is ArtworkKind.Genre or ArtworkKind.Year)
            {
                // The same kind of group (genre, year or decade) that now holds all of its songs.
                var prefix = TagGroup.KeyPrefix(key);
                newKey = index.FindTagGroup(key) is null
                    ? (kind == ArtworkKind.Genre ? index.Genres : index.Years)
                        .FirstOrDefault(g => g.Key.StartsWith(prefix, StringComparison.Ordinal) && tracks.All(g.Tracks.Contains))?.Key
                    : null;
            }
            else
            {
                newKey = index.FindArtist(key) is null
                    ? index.Artists.FirstOrDefault(a => tracks.All(a.Tracks.Contains))?.Key
                    : null;
            }

            if (newKey is not null)
            {
                _artwork.Rename(kind, key, newKey);
                if (kind == ArtworkKind.Album)
                {
                    _likes.RenameAlbum(key, newKey); // a liked album stays liked under its new name
                }
            }
        }
    }

    // No file got the new info: either they can't be changed, or the songs changed meanwhile (rescanned, renamed or hidden
    // while the editor was open) and weren't touched.
    private static string NothingSaved(TagEditResult result, string what, CoverResult? cover)
    {
        var text = result.NotWritable switch
        {
            0 => $"Nothing was saved for {what}: the song changed while its info was open. Please try again",
            1 => $"Couldn't save the info of {what}: its file can't be changed (it's read-only or damaged)",
            _ => $"Couldn't save the info of {what}: {result.NotWritable} files can't be changed (read-only or damaged)",
        };

        if (cover is { } c && c.Written + c.Waiting > 0)
        {
            text += ". The cover was saved";
        }

        return text;
    }

    private static string Summary(TagEditResult result, string what, CoverResult? cover = null)
    {
        var coverSaved = cover is { } c && c.Written + c.Waiting > 0;
        var text = coverSaved ? $"Saved the info and the cover of {what}" : $"Saved the info of {what}";
        if (result.Renamed > 0)
        {
            text += result.Renamed == 1 ? " and renamed its file" : $" and renamed {result.Renamed} files";
        }

        if (result.Waiting > 0)
        {
            text += result.Waiting == 1
                ? ". One file is in use (probably playing); it gets the new info as soon as it's free"
                : $". {result.Waiting} files are in use; they get the new info as soon as they're free";
        }

        if (result.NotWritable > 0)
        {
            text += result.NotWritable == 1
                ? ". One file can't be changed (it's read-only or damaged), so it keeps its old info"
                : $". {result.NotWritable} files can't be changed (read-only or damaged), so they keep their old info";
        }

        if (cover is not null && !coverSaved && cover.Songs > 0)
        {
            text += ". The cover couldn't be saved: the files can't be changed";
        }

        return text;
    }

    private static string CoverSummary(CoverResult result, string what)
    {
        if (result.Written + result.Waiting == 0)
        {
            return result.Songs == 1
                ? $"Couldn't save the cover of {what}: its file can't be changed (it's read-only or damaged)"
                : $"Couldn't save the cover of {what}: the files can't be changed (read-only or damaged)";
        }

        var text = $"Saved the cover of {what}";
        if (result.Waiting > 0)
        {
            text += result.Waiting == 1
                ? ". One file is in use (probably playing); it gets the cover as soon as it's free"
                : $". {result.Waiting} files are in use; they get the cover as soon as they're free";
        }

        if (result.NotWritable > 0)
        {
            text += result.NotWritable == 1
                ? ". One file can't be changed (it's read-only or damaged), so it keeps its old cover"
                : $". {result.NotWritable} files can't be changed (read-only or damaged), so they keep their old covers";
        }

        return text;
    }
}
