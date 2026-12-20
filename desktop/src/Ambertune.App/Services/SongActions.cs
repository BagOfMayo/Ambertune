using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Ambertune.Core;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.Services;

/// <summary>
/// Song actions shared by every menu (songs, albums, queue, playlists): queueing, adding to playlists, covers and
/// navigation, each confirmed with a short toast.
/// </summary>
public sealed class SongActions
{
    private readonly PlayerService _player;
    private readonly PlaylistService _playlists;
    private readonly LibraryBrowser _browser;
    private readonly NavigationService _navigation;
    private readonly NotificationService _notifications;
    private readonly IDialogService _dialogs;
    private readonly UndoActions _undo;
    private readonly LibraryService _library;

    public SongActions(
        PlayerService player,
        PlaylistService playlists,
        LibraryBrowser browser,
        NavigationService navigation,
        NotificationService notifications,
        IDialogService dialogs,
        CoverActions covers,
        SongInfoActions info,
        LikeActions likes,
        UndoActions undo,
        LibraryService library)
    {
        _library = library;
        _undo = undo;
        _player = player;
        _playlists = playlists;
        _browser = browser;
        _navigation = navigation;
        _notifications = notifications;
        _dialogs = dialogs;
        Covers = covers;
        Info = info;
        Likes = likes;
    }

    public IReadOnlyList<Playlist> Playlists => _playlists.Playlists;

    /// <summary>Choosing, pasting and dropping cover pictures.</summary>
    public CoverActions Covers { get; }

    /// <summary>Editing song info (title, artist, album...) in the files.</summary>
    public SongInfoActions Info { get; }

    /// <summary>Liking songs and playlists.</summary>
    public LikeActions Likes { get; }

    /// <param name="label">How to name the songs in the toast (e.g. an album title); defaults to the title or count.</param>
    public void Queue(IReadOnlyList<Track> tracks, QueuePosition position, string? label = null)
    {
        if (tracks.Count == 0)
        {
            return;
        }

        _player.AddToQueue(tracks, position);
        var what = Describe(tracks, label);
        _notifications.Show(position switch
        {
            QueuePosition.Next => $"{what} will play next",
            QueuePosition.Random => $"Mixed {what} into the queue",
            _ => $"Added {what} to the end of the queue",
        });
    }

    /// <summary>Adds songs to <paramref name="playlist"/>, or to a new playlist (asking for its name) when it is null.</summary>
    public void AddToPlaylist(IReadOnlyList<Track> tracks, Playlist? playlist, string? label = null)
    {
        if (tracks.Count == 0)
        {
            return;
        }

        var created = playlist is null;
        playlist ??= CreatePlaylist();
        if (playlist is null)
        {
            return; // cancelled
        }

        // A playlist holds each song once.
        var wanted = tracks.DistinctBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        var added = _playlists.Add(playlist, wanted);
        var skipped = wanted.Count - added.Count;
        if (added.Count == 0)
        {
            _notifications.Show(wanted.Count == 1 || label is not null
                ? $"{Describe(wanted, label)} is already in \"{playlist.Name}\""
                : $"All {wanted.Count} songs are already in \"{playlist.Name}\"");
            return;
        }

        var message = skipped == 0
            ? $"Added {Describe(added, label)} to \"{playlist.Name}\""
            : $"Added {Describe(added, null)} to \"{playlist.Name}\" ({skipped} {(skipped == 1 ? "was" : "were")} already there)";
        var what = Describe(added, label);
        var paths = added.Select(t => t.FilePath).ToList();
        var id = playlist.Id;
        var name = playlist.Name;
        _undo.Done(message, $"Add {what} to “{name}”", () =>
        {
            if (_playlists.Find(id) is not { } target)
            {
                return $"\"{name}\" was deleted already";
            }

            // A playlist made for these songs goes again, unless other songs went into it since.
            var others = target.Entries.Any(e => !paths.Contains(e.FilePath, StringComparer.OrdinalIgnoreCase));
            if (created && !others)
            {
                _playlists.Delete(target);
                return $"Deleted the new playlist \"{target.Name}\"";
            }

            _playlists.RemoveSongs(target, paths);
            return $"Took {what} out of \"{target.Name}\" again";
        });
    }

    /// <summary>Asks for a name and creates the playlist; null if the user cancels.</summary>
    /// <param name="offerSmart">
    /// Offer a smart playlist too (the New playlist buttons); not when songs are about to go into it.
    /// </param>
    /// <param name="smart">Start with "Smart playlist" chosen.</param>
    public Playlist? CreatePlaylist(bool offerSmart = false, bool smart = false)
    {
        if (!offerSmart)
        {
            var name = _dialogs.Prompt("New playlist", "Give your playlist a name.", _playlists.SuggestName(), "Create");
            return name is null ? null : _playlists.Create(name);
        }

        if (_dialogs.NewPlaylist(_playlists.SuggestName(), smart, rules => _playlists.Match(rules).Count) is not { } draft)
        {
            return null;
        }

        return draft.Rules is { } rules ? _playlists.CreateSmart(draft.Name, rules) : _playlists.Create(draft.Name);
    }

    /// <summary>Changes a smart playlist's name and rules (asking); undo brings back the old ones.</summary>
    public void EditSmartPlaylist(Playlist playlist)
    {
        if (playlist.Rules is not { } before
            || _dialogs.EditSmartPlaylist(playlist.Name, before, rules => _playlists.Match(rules).Count) is not { Rules: { } rules } draft)
        {
            return;
        }

        var oldName = playlist.Name;
        _playlists.Rename(playlist, draft.Name);
        _playlists.SetRules(playlist, rules);
        var id = playlist.Id;
        var name = playlist.Name;
        _undo.Done($"Changed \"{name}\"", $"Change the rules of “{name}”", () =>
        {
            if (_playlists.Find(id) is not { } target)
            {
                return $"\"{name}\" was deleted already";
            }

            _playlists.Rename(target, oldName);
            _playlists.SetRules(target, before);
            return $"\"{target.Name}\" has its old rules again";
        });
    }

    public void GoToArtist(Track track) => _navigation.ShowArtist(LibraryIndex.MainArtist(track));

    public void GoToAlbum(Track track)
    {
        if (_browser.Index.FindAlbumOf(track) is { } album)
        {
            _navigation.ShowAlbum(album.Key, track);
        }
    }

    public void ShowInExplorer(Track track)
    {
        if (!File.Exists(track.FilePath))
        {
            _notifications.Show($"\"{track.Title}\" is not on disk any more.", isError: true);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{track.FilePath}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Warn("Could not open File Explorer.", ex);
        }
    }

    /// <summary>
    /// Hides songs: as if their files were deleted, but the files stay. They leave the library, the playlists and the
    /// queue (a song playing plays to its end); the eye button at the bottom left lists them and brings them back. Undo
    /// brings them back at once, also to their places in the queue.
    /// </summary>
    public void Hide(IReadOnlyList<Track> tracks)
    {
        var hidden = _library.Hide(tracks);
        if (hidden.Count == 0)
        {
            return;
        }

        var paths = hidden.Select(t => t.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unqueued = _player.RemoveFromQueue(_player.Queue.Items.Where(i => paths.Contains(i.Track.FilePath)).ToList());
        var what = Describe(hidden, null);
        _undo.Done($"Hid {what}. The eye button at the bottom left shows your hidden songs.", $"Hide {what}", () =>
        {
            var back = _library.Unhide(paths);
            _player.PutBackInQueue(unqueued);
            return back.Count == 0 ? $"{what} {(hidden.Count == 1 ? "isn't" : "aren't")} hidden any more" : $"Brought back {Describe(back, null)}";
        });
    }

    private static string Describe(IReadOnlyList<Track> tracks, string? label) =>
        label ?? (tracks.Count == 1 ? $"\"{tracks[0].Title}\"" : $"{tracks.Count} songs");
}
