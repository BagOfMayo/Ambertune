using System.IO;
using Ambertune.Core;
using Ambertune.Core.Import;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.Services;

/// <summary>
/// What dropping on Ambertune does. Songs dragged inside Ambertune are added to the playlist they're dropped on. Music
/// files and folders from File Explorer join the library (copied into the folder for new songs), and also the playlist
/// when dropped on one; videos go to Video to MP3.
/// </summary>
public sealed class DropActions
{
    private const int ManySongs = 20;

    private readonly FileImporter _importer;
    private readonly SongActions _songs;
    private readonly PlaylistService _playlists;
    private readonly NotificationService _notifications;
    private readonly NavigationService _navigation;
    private readonly PlaylistFileActions _playlistFiles;

    public DropActions(FileImporter importer, SongActions songs, PlaylistService playlists, NotificationService notifications,
        NavigationService navigation, PlaylistFileActions playlistFiles)
    {
        _playlistFiles = playlistFiles;
        _importer = importer;
        _songs = songs;
        _playlists = playlists;
        _notifications = notifications;
        _navigation = navigation;
    }

    /// <summary>Songs dropped on a playlist, or on "New playlist" (<paramref name="playlist"/> null: it's named first).</summary>
    public void AddSongs(IReadOnlyList<Track> songs, Playlist? playlist) => _songs.AddToPlaylist(songs, playlist);

    /// <summary>
    /// Files and folders dropped from File Explorer: the songs join the library, and <paramref name="playlist"/> too
    /// (or a new playlist, named first, when <paramref name="newPlaylist"/>); videos open in Video to MP3.
    /// </summary>
    public async Task ImportAsync(IReadOnlyList<string> paths, Playlist? playlist = null, bool newPlaylist = false)
    {
        // Playlist files (.m3u) dropped on the window become playlists; anything else dropped with them is added as usual.
        if (playlist is null && !newPlaylist && paths.Any(M3uPlaylist.IsPlaylistFile))
        {
            await _playlistFiles.ImportFilesAsync(paths.Where(M3uPlaylist.IsPlaylistFile).ToList());
            paths = paths.Where(p => !M3uPlaylist.IsPlaylistFile(p)).ToList();
            if (paths.Count == 0)
            {
                return;
            }
        }

        FileImporter.Plan plan;
        try
        {
            plan = await Task.Run(() => FileImporter.MakePlan(paths)); // dropped folders are searched for songs
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Reading dropped files failed.", ex);
            _notifications.Show($"Couldn't read the dropped files: {ex.Message}", isError: true);
            return;
        }

        if (plan.IsEmpty)
        {
            _notifications.Show("Only songs (MP3, M4A, FLAC, WAV, WMA, AIFF) and videos to turn into MP3s can be added.", isError: true);
            return;
        }

        if (plan.Videos.Count > 0)
        {
            _navigation.ConvertVideos(plan.Videos);
        }

        if (plan.Songs.Count == 0)
        {
            return;
        }

        if (newPlaylist)
        {
            playlist = _songs.CreatePlaylist();
            if (playlist is null)
            {
                return; // cancelled: nothing is added
            }
        }

        if (plan.Songs.Count > ManySongs)
        {
            _notifications.Show($"Adding {plan.Songs.Count} songs to your library…");
        }

        FileImportResult result;
        try
        {
            result = await _importer.ImportAsync(plan);
        }
        catch (ImportException ex)
        {
            _notifications.Show(ex.Message, isError: true);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Adding dropped songs failed.", ex);
            _notifications.Show($"Couldn't add the songs: {ex.Message}", isError: true);
            return;
        }

        var addedToPlaylist = playlist is null ? null : _playlists.Add(playlist, result.Songs);
        _notifications.Show(Describe(result, playlist, addedToPlaylist), isError: result.Songs.Count == 0);
    }

    /// <summary>The message after a drop of songs, e.g. "Added 3 songs to your library".</summary>
    internal static string Describe(FileImportResult result, Playlist? playlist, IReadOnlyList<Track>? addedToPlaylist)
    {
        static string Songs(int count) => count == 1 ? "1 song" : $"{count} songs";
        string Name(IReadOnlyList<Track> songs, int count) => songs.Count == 1 && count == 1 ? $"\"{songs[0].Title}\"" : Songs(count);

        if (result.Songs.Count == 0)
        {
            return $"Couldn't add {(result.Failed.Count == 1 ? "the song" : $"the {result.Failed.Count} songs")}: they couldn't be copied or read.";
        }

        string message;
        if (playlist is not null && addedToPlaylist is not null)
        {
            var already = result.Songs.Count - addedToPlaylist.Count;
            message = addedToPlaylist.Count == 0
                ? result.Songs.Count == 1 ? $"\"{result.Songs[0].Title}\" is already in \"{playlist.Name}\"" : $"All {result.Songs.Count} songs are already in \"{playlist.Name}\""
                : $"Added {Name(addedToPlaylist, addedToPlaylist.Count)} to \"{playlist.Name}\"" + (already > 0 ? $" ({already} {(already == 1 ? "was" : "were")} already there)" : "");
            if (result.Added > 0)
            {
                message += $" · {Songs(result.Added)} new in your library";
            }
        }
        else if (result.Added == 0)
        {
            message = result.Songs.Count == 1 ? $"\"{result.Songs[0].Title}\" is already in your library" : $"All {result.Songs.Count} songs are already in your library";
        }
        else
        {
            message = $"Added {Name(result.Songs, result.Added)} to your library" +
                      (result.AlreadyThere > 0 ? $" ({result.AlreadyThere} {(result.AlreadyThere == 1 ? "was" : "were")} already there)" : "");
        }

        if (result.Failed.Count > 0)
        {
            message += $" · Couldn't add {Songs(result.Failed.Count)}";
        }

        if (result.Other > 0)
        {
            message += $" · Skipped {result.Other} {(result.Other == 1 ? "file that isn't a song" : "files that aren't songs")}";
        }

        return message;
    }
}
