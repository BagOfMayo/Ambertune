using System.Windows.Controls;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// The parts of song, album and artist menus that must be identical everywhere, built in one place: "Play next",
/// "Add to queue ▸ (beginning / end / mixed in)", "Add to playlist ▸", the cover items, and the groups every song
/// menu ends with (<see cref="AddSongGroups"/>).
/// </summary>
/// <remarks>
/// A song menu has three groups, split by separators (its artist and album are links in the lists and the player bar):
/// <list type="number">
/// <item>playing: Play (or Play from here / Play now), Play next, Add to queue ▸, Add to playlist ▸;</item>
/// <item>the song: Set cover ▸, Save cover ▸, Copy ▸, Like, Edit info…, and Remove from playlist / queue where that applies;</item>
/// <item>Show in File Explorer, Hide song.</item>
/// </list>
/// Album, artist and playlist menus follow the same order where they have the same kind of item.
/// </remarks>
internal static class SongMenu
{
    /// <summary>
    /// Groups 2 and 3 of a song menu (see the class remarks). <paramref name="clicked"/> is the song right-clicked (its
    /// cover is the one "Save cover" saves; "Show in File Explorer" uses it); null for a missing file, which leaves out
    /// group 3. <paramref name="remove"/> ("Remove from playlist" / "Remove from queue") ends group 2.
    /// </summary>
    public static void AddSongGroups(ItemCollection items, SongActions actions, IReadOnlyList<Track> tracks, Track? clicked, MenuItem? remove = null)
    {
        BeginGroup(items);
        if (tracks.Count > 0)
        {
            AddCoverItems(items, actions, tracks, clicked ?? tracks[0]);
            items.Add(SongClipboard.CopyMenu(tracks));
            AddLikeItem(items, actions.Likes, tracks);
            AddEditInfoItem(items, actions, tracks);
        }

        if (remove is not null)
        {
            items.Add(remove);
        }

        if (clicked is null)
        {
            return;
        }

        BeginGroup(items);
        items.Add(Menus.Item("Show in File Explorer", "\uE838", () => actions.ShowInExplorer(clicked)));

        // Last: hidden, the songs leave Ambertune (not the music folder) until the eye button at the bottom left brings them back.
        IReadOnlyList<Track> hiding = tracks.Count > 0 ? tracks : [clicked];
        items.Add(Menus.Item(hiding.Count == 1 ? "Hide song" : $"Hide {hiding.Count:N0} songs", Menus.CrossedIcon("\uE890"), () => actions.Hide(hiding)));
    }

    /// <summary>A separator before the next group (none at the top, and never two in a row).</summary>
    public static void BeginGroup(ItemCollection items)
    {
        if (items.Count > 0 && items[^1] is not Separator)
        {
            items.Add(new Separator());
        }
    }

    public static void AddQueueAndPlaylistItems(ItemCollection items, SongActions actions, IReadOnlyList<Track> tracks, string? label = null)
    {
        AddQueueItems(items, actions, tracks, label);
        AddPlaylistItems(items, actions, tracks, label);
    }

    public static void AddQueueItems(ItemCollection items, SongActions actions, IReadOnlyList<Track> tracks, string? label = null)
    {
        var count = CountSuffix(tracks, label);
        items.Add(Menus.Item("Play next" + count, "", () => actions.Queue(tracks, QueuePosition.Next, label)));

        var queue = Menus.Submenu("Add to queue" + count, "");
        queue.Items.Add(Menus.Item("At the beginning", "", () => actions.Queue(tracks, QueuePosition.Next, label)));
        queue.Items.Add(Menus.Item("At the end", "", () => actions.Queue(tracks, QueuePosition.End, label)));
        queue.Items.Add(Menus.Item(tracks.Count > 1 ? "Mixed in randomly" : "At a random spot", "",
            () => actions.Queue(tracks, QueuePosition.Random, label)));
        items.Add(queue);
    }

    /// <param name="exclude">A playlist not to offer (the one being viewed).</param>
    public static void AddPlaylistItems(ItemCollection items, SongActions actions, IReadOnlyList<Track> tracks, string? label = null, Playlist? exclude = null)
    {
        var playlistMenu = Menus.Submenu("Add to playlist" + CountSuffix(tracks, label), "");
        playlistMenu.Items.Add(Menus.Item("New playlist…", "", () => actions.AddToPlaylist(tracks, null, label)));

        // Not smart playlists: they choose their songs by their rules.
        var targets = actions.Playlists.Where(p => !ReferenceEquals(p, exclude) && !p.IsSmart).ToList();
        if (targets.Count > 0)
        {
            playlistMenu.Items.Add(new Separator());
        }

        foreach (var target in targets)
        {
            playlistMenu.Items.Add(Menus.Item(Menus.Escape(target.Name), "", () => actions.AddToPlaylist(tracks, target, label)));
        }

        items.Add(playlistMenu);
    }

    /// <summary>"Like" for the given songs, or "Remove from Liked" when they're all liked already.</summary>
    public static void AddLikeItem(ItemCollection items, LikeActions? likes, IReadOnlyList<Track> tracks, string? label = null)
    {
        if (likes is null || tracks.Count == 0)
        {
            return;
        }

        var count = CountSuffix(tracks, label);
        items.Add(tracks.All(t => t.IsLiked)
            ? Menus.Item("Remove from Liked" + count, "\uEB52", () => likes.SetLiked(tracks, false, label))
            : Menus.Item("Like" + count, "\uEB51", () => likes.SetLiked(tracks, true, label)));
    }

    /// <summary>"Like album", or "Remove from Liked" when it's liked already.</summary>
    public static void AddAlbumLikeItem(ItemCollection items, SongActions actions, AlbumGroup album) =>
        items.Add(album.IsLiked
            ? Menus.Item("Remove from Liked", "\uEB52", () => actions.Likes.SetLiked(album, false))
            : Menus.Item("Like album", "\uEB51", () => actions.Likes.SetLiked(album, true)));

    /// <summary>"Like playlist", or "Remove from Liked" when it's liked already.</summary>
    public static void AddPlaylistLikeItem(ItemCollection items, SongActions actions, Playlist playlist) =>
        items.Add(playlist.IsLiked
            ? Menus.Item("Remove from Liked", "\uEB52", () => actions.Likes.SetLiked(playlist, false))
            : Menus.Item("Like playlist", "\uEB51", () => actions.Likes.SetLiked(playlist, true)));

    /// <summary>
    /// Playlist menus (right-click, and the playlist page's picture button): the playlist's own cover (its songs keep
    /// theirs) and saving the cover.
    /// </summary>
    public static void AddPlaylistCoverItems(ItemCollection items, SongActions actions, Playlist playlist)
    {
        items.Add(CoverSubmenu(actions, new PlaylistCoverTarget(playlist), "Set playlist cover"));
        AddSaveItems(items, actions, playlist.CoverId, playlist.Name);
    }

    /// <summary>
    /// Song menus: "Set cover ▸" (for every selected song) and "Save cover ▸" (the cover of the song that was clicked).
    /// </summary>
    public static void AddCoverItems(ItemCollection items, SongActions actions, IReadOnlyList<Track> tracks, Track clicked, string? label = null)
    {
        items.Add(CoverSubmenu(actions, new SongsCoverTarget(tracks, label), "Set cover" + CountSuffix(tracks, label)));
        AddSaveItems(items, actions, clicked.CoverId, $"{clicked.Artist} - {clicked.Title}");
    }

    /// <summary>
    /// Album menus (right-click, and the album page's picture button): the album's own cover (its songs keep theirs),
    /// one cover for all its songs, and saving the cover.
    /// </summary>
    public static void AddAlbumCoverItems(ItemCollection items, SongActions actions, AlbumGroup album)
    {
        items.Add(CoverSubmenu(actions, new AlbumCoverTarget(album), "Set album cover"));
        items.Add(CoverSubmenu(actions, new SongsCoverTarget(album.Tracks, $"\"{album.Title}\""), "Set cover for all songs"));
        AddSaveItems(items, actions, album.CoverId, $"{album.Artist} - {album.Title}");
    }

    /// <summary>Artist menus: the artist's own picture, one cover for all their songs, and saving the picture.</summary>
    public static void AddArtistPictureItems(ItemCollection items, SongActions actions, ArtistGroup artist)
    {
        items.Add(CoverSubmenu(actions, new ArtistPictureTarget(artist), "Set artist picture"));
        items.Add(CoverSubmenu(actions, new SongsCoverTarget(artist.Tracks, $"\"{artist.Name}\""), "Set cover for all songs"));
        AddSaveItems(items, actions, artist.CoverId, artist.Name, "Save picture");
    }

    /// <summary>Genre and year menus (right-click, and the page's picture button): its own cover, and saving the cover.</summary>
    public static void AddTagGroupCoverItems(ItemCollection items, SongActions actions, TagGroup group)
    {
        items.Add(CoverSubmenu(actions, new TagGroupCoverTarget(group), $"Set {group.KindName} cover"));
        AddSaveItems(items, actions, group.CoverId, group.Name);
    }

    /// <summary>"Choose image…", "Paste image" (when the clipboard holds a picture) and, for an album, artist or playlist
    /// with a picture of its own, "Remove …" to go back to the songs' cover.</summary>
    public static void AddCoverChoices(ItemCollection items, SongActions actions, CoverTarget target)
    {
        var covers = actions.Covers;
        items.Add(Menus.Item("Choose image…", "", () => _ = covers.ChooseImageAsync(target)));
        items.Add(new MenuItem
        {
            Header = "Paste image",
            Icon = Menus.Icon(""),
            Command = new RelayCommand(() => _ = covers.PasteImageAsync(target), CoverImages.ClipboardHasImage),
        });

        var remove = target switch
        {
            AlbumCoverTarget { Album.OwnCoverId: not null } => "Remove album cover",
            ArtistPictureTarget { Artist.OwnCoverId: not null } => "Remove artist picture",
            PlaylistCoverTarget { Playlist.OwnCoverId: not null } => "Remove playlist cover",
            TagGroupCoverTarget { Group.OwnCoverId: not null } tag => $"Remove {tag.Group.KindName} cover",
            _ => null,
        };
        if (remove is not null)
        {
            items.Add(new Separator());
            items.Add(Menus.Item(remove, "", () => covers.RemoveOwnPicture(target)));
        }
    }

    /// <summary>"Edit info…" (title, artist, album... of every given song, saved into the files).</summary>
    public static void AddEditInfoItem(ItemCollection items, SongActions actions, IReadOnlyList<Track> tracks, string? label = null, string? header = null)
    {
        header ??= tracks.Count > 1 && label is null ? $"Edit info ({tracks.Count} songs)…" : "Edit info…";
        items.Add(Menus.Item(header, "\uE70F", () => _ = actions.Info.EditAsync(tracks, label)));
    }

    /// <summary>"Save cover ▸ Save as file… / Copy to clipboard"; greyed out when there is no cover.</summary>
    public static void AddSaveItems(ItemCollection items, SongActions actions, string? coverId, string suggestedName, string header = "Save cover")
    {
        var covers = actions.Covers;
        var menu = Menus.Submenu(header, "");
        menu.Items.Add(Menus.Item("Save as file…", "", () => covers.SaveToFile(coverId, suggestedName)));
        menu.Items.Add(Menus.Item("Copy to clipboard", "", () => covers.CopyToClipboard(coverId)));
        menu.IsEnabled = coverId is not null;
        items.Add(menu);
    }

    private static MenuItem CoverSubmenu(SongActions actions, CoverTarget target, string header)
    {
        var menu = Menus.Submenu(header, "");
        AddCoverChoices(menu.Items, actions, target);
        return menu;
    }

    // "(3 songs)" for multi-selections; albums already name themselves.
    private static string CountSuffix(IReadOnlyList<Track> tracks, string? label) =>
        label is null && tracks.Count > 1 ? $" ({tracks.Count} songs)" : "";
}
