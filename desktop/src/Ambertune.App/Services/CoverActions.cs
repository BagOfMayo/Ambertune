using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Ambertune.Core;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.Services;

/// <summary>
/// Cover art from the user's side. Pictures can be chosen, pasted or dropped onto songs (they are written into the song
/// files, with a preview before existing covers are replaced), or onto an album, artist or playlist (they become its own
/// picture, kept in Ambertune, and the songs stay as they are). Covers can be saved as a file or copied. Also writes covers that
/// were waiting for a file (the song that was playing) once the player has moved on.
/// </summary>
public sealed class CoverActions
{
    private readonly CoverService _covers;
    private readonly ArtworkService _artwork;
    private readonly PlaylistService _playlists;
    private readonly CoverStore _store;
    private readonly NotificationService _notifications;
    private readonly IDialogService _dialogs;
    private readonly DispatcherTimer _retryTimer;

    public CoverActions(
        CoverService covers,
        ArtworkService artwork,
        CoverStore store,
        NotificationService notifications,
        IDialogService dialogs,
        PlayerService player,
        PlaylistService playlists)
    {
        _covers = covers;
        _artwork = artwork;
        _playlists = playlists;
        _store = store;
        _notifications = notifications;
        _dialogs = dialogs;

        _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _retryTimer.Tick += async (_, _) =>
        {
            _retryTimer.Stop();
            await RetryWaitingAsync();
        };

        // A new song (or stopping) releases the previous song's file: write any cover that was waiting for it.
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.CurrentTrack) or nameof(PlayerService.State) && _covers.HasWaitingWrites)
            {
                _retryTimer.Stop();
                _retryTimer.Start();
            }
        };
    }

    public Task ChooseImageAsync(CoverTarget target) =>
        _dialogs.PickImageFile("Choose a picture") is { } path ? ApplyAsync(target, new PictureSource(path, null)) : Task.CompletedTask;

    public Task PasteImageAsync(CoverTarget target)
    {
        if (CoverImages.ReadClipboard() is { } picture)
        {
            return ApplyAsync(target, picture);
        }

        _notifications.Show("The clipboard doesn't contain a picture. Copy one first (for example from a web page).", isError: true);
        return Task.CompletedTask;
    }

    /// <summary>Tells the user a dropped item couldn't be read as a picture.</summary>
    public void ReportUnreadableDrop(string? reason = null) =>
        _notifications.Show(reason ?? "Ambertune couldn't read that picture. Try saving it as a JPG or PNG file and drop the file.", isError: true);

    /// <summary>Uses a picture (a file, or bytes from a drop or the clipboard) for <paramref name="target"/>.</summary>
    public async Task ApplyAsync(CoverTarget target, PictureSource picture)
    {
        PreparedCover cover;
        try
        {
            var raw = picture.Data ?? await Task.Run(() => CoverImages.ReadFile(picture.FilePath!));
            cover = await Task.Run(() => CoverImages.Prepare(raw));
        }
        catch (CoverImageException ex)
        {
            _notifications.Show(ex.Message, isError: true);
            return;
        }

        switch (target)
        {
            case SongsCoverTarget songs:
                await SetSongCoversAsync(songs, cover);
                break;
            case AlbumCoverTarget album:
                await SetArtworkAsync(ArtworkKind.Album, album.Album.Key, cover, $"Album cover set for {target.Name}. Its songs keep their own covers");
                break;
            case ArtistPictureTarget artist:
                await SetArtworkAsync(ArtworkKind.Artist, artist.Artist.Key, cover, $"Picture set for {target.Name}");
                break;
            case TagGroupCoverTarget tag:
                await SetArtworkAsync(tag.Group.ArtworkKind, tag.Group.Key, cover, $"Cover set for {target.Name}. Its songs keep their own covers");
                break;
            case PlaylistCoverTarget playlist:
                await SetPlaylistCoverAsync(playlist.Playlist, cover);
                break;
        }
    }

    /// <summary>Removes an album's, artist's, genre's, year's or playlist's own picture, so it shows its songs' cover again.</summary>
    public void RemoveOwnPicture(CoverTarget target)
    {
        try
        {
            switch (target)
            {
                case AlbumCoverTarget album:
                    _artwork.Clear(ArtworkKind.Album, album.Album.Key);
                    _notifications.Show($"Removed the album cover of {target.Name}; it shows its songs' cover again");
                    break;
                case ArtistPictureTarget artist:
                    _artwork.Clear(ArtworkKind.Artist, artist.Artist.Key);
                    _notifications.Show($"Removed the picture of {target.Name}");
                    break;
                case TagGroupCoverTarget tag:
                    _artwork.Clear(tag.Group.ArtworkKind, tag.Group.Key);
                    _notifications.Show($"Removed the cover of {target.Name}; it shows its songs' cover again");
                    break;
                case PlaylistCoverTarget playlist:
                    _playlists.SetCover(playlist.Playlist, null);
                    _notifications.Show($"Removed the cover of {target.Name}; it shows its first song's cover again");
                    break;
            }
        }
        catch (SqliteException ex)
        {
            Log.Error("Removing a picture failed.", ex);
            _notifications.Show($"Couldn't remove the picture: {ex.Message}", isError: true);
        }
    }

    /// <summary>Saves a cover, exactly as stored, as a picture file the user picks.</summary>
    public void SaveToFile(string? coverId, string suggestedName)
    {
        if (!HasStoredCover(coverId))
        {
            return;
        }

        var extension = Path.GetExtension(coverId!);
        if (_dialogs.PickSaveFile("Save cover", CoverImages.SafeFileName(suggestedName) + extension) is not { } path)
        {
            return;
        }

        try
        {
            File.Copy(_store.GetPath(coverId!), path, overwrite: true);
            _notifications.Show($"Saved the cover as \"{Path.GetFileName(path)}\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications.Show($"Couldn't save the cover: {ex.Message}", isError: true);
        }
    }

    /// <summary>Puts a cover on the clipboard, ready to paste into other programs (or onto another song).</summary>
    public void CopyToClipboard(string? coverId)
    {
        if (!HasStoredCover(coverId))
        {
            return;
        }

        try
        {
            Clipboard.SetDataObject(CoverImages.ToClipboardData(File.ReadAllBytes(_store.GetPath(coverId!))), copy: true);
            _notifications.Show("Copied the cover to the clipboard");
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            _notifications.Show("The clipboard is busy (another program is using it). Try again in a moment.", isError: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CoverImageException)
        {
            _notifications.Show($"Couldn't copy the cover: {ex.Message}", isError: true);
        }
    }

    /// <summary>Writes covers that were waiting for their file. Errors are logged; the writes stay queued.</summary>
    public async Task RetryWaitingAsync()
    {
        try
        {
            await _covers.RetryWaitingAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Warn("Writing covers that were waiting for their file failed.", ex);
        }
    }

    private bool HasStoredCover(string? coverId)
    {
        if (coverId is not null && _store.Exists(coverId))
        {
            return true;
        }

        _notifications.Show("There's no cover to save yet.", isError: true);
        return false;
    }

    private async Task SetSongCoversAsync(SongsCoverTarget target, PreparedCover cover)
    {
        var tracks = target.Tracks;
        if (tracks.Count == 0)
        {
            return;
        }

        // Existing artwork is only replaced after a preview.
        var replaced = tracks.Where(t => t.CoverId is not null && t.CoverId != cover.CoverId).ToList();
        if (replaced.Count > 0 && !ConfirmReplace(target, replaced, cover))
        {
            return;
        }

        var progress = new Progress<CoverProgress>(p =>
        {
            if (p.Total > 1 && p.Done < p.Total)
            {
                _notifications.Show($"Saving the cover into the music files… {p.Done + 1} of {p.Total}");
            }
        });

        try
        {
            var result = await _covers.SetCoverAsync(tracks, cover.Data, progress);
            if (result.Songs > 0)
            {
                _notifications.Show(Summary(result, target.Name), isError: result.NotWritable > 0);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Error("Setting a cover failed.", ex);
            _notifications.Show($"Couldn't set the cover: {ex.Message}", isError: true);
        }
    }

    private async Task SetArtworkAsync(ArtworkKind kind, string key, PreparedCover cover, string message)
    {
        try
        {
            await _artwork.SetAsync(kind, key, cover.Data);
            _notifications.Show(message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Error("Setting an album, artist, genre or year picture failed.", ex);
            _notifications.Show($"Couldn't set the picture: {ex.Message}", isError: true);
        }
    }

    private async Task SetPlaylistCoverAsync(Playlist playlist, PreparedCover cover)
    {
        try
        {
            var coverId = await Task.Run(() => _store.Save(cover.Data));
            _playlists.SetCover(playlist, coverId);
            _notifications.Show($"Cover set for \"{playlist.Name}\". Its songs keep their own covers");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Error("Setting a playlist cover failed.", ex);
            _notifications.Show($"Couldn't set the picture: {ex.Message}", isError: true);
        }
    }

    private bool ConfirmReplace(SongsCoverTarget target, List<Track> replaced, PreparedCover cover)
    {
        var current = CoverImages.LoadPreview(_store.GetPath(replaced[0].CoverId!));
        var count = target.Tracks.Count;
        var of = target.Label is null ? "" : $" of {target.Label}";
        var which = count == 1 ? $"{target.Label ?? $"\"{target.Tracks[0].Title}\""} already has a cover."
            : replaced.Count == count ? $"All {count} songs{of} already have a cover."
            : $"{replaced.Count} of the {count} songs{of} already have a cover.";
        const string where = "The new picture will be saved into the music files, replacing the one stored in them.";
        return _dialogs.ConfirmCover("Replace the cover?", $"{which} {where}", current, cover.Preview, "Replace cover");
    }

    private static string Summary(CoverResult result, string what)
    {
        if (result.Written + result.Waiting == 0)
        {
            return result.Songs == 1
                ? $"Couldn't save the cover of {what}: its file can't be changed (it's read-only or damaged)"
                : $"Couldn't save the cover of {what}: the files can't be changed (read-only or damaged)";
        }

        var text = $"Cover saved for {what}";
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
