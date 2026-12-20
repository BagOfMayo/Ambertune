using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.Views;

/// <summary>Liked page. The song list is a regular <see cref="Controls.TrackDataGrid"/>; this handles the playlist and album tiles.</summary>
public partial class LikedView : UserControl
{
    public LikedView()
    {
        InitializeComponent();
        PlaylistTiles.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnTileClick));
        PlaylistTiles.ContextMenu = new ContextMenu(); // filled per right-click
        PlaylistTiles.ContextMenuOpening += OnTileMenuOpening;
        LikedGrid.Sorting += OnSorting;
    }

    private LikedViewModel? ViewModel => DataContext as LikedViewModel;

    // A click on a tile opens the playlist or album; its round button plays it.
    private void OnTileClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || e.OriginalSource is not FrameworkElement button)
        {
            return;
        }

        var play = Equals(button.Tag, AlbumTiles.PlayTag);
        switch (button.DataContext)
        {
            case Playlist playlist when play:
                vm.PlayPlaylist(playlist, shuffle: false);
                break;
            case Playlist playlist:
                vm.OpenPlaylist(playlist);
                break;
            case AlbumGroup album when play:
                vm.PlayAlbum(album);
                break;
            case AlbumGroup album:
                vm.OpenAlbum(album);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnTileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var item = (e.OriginalSource as FrameworkElement)?.DataContext;
        if (ViewModel is not { } vm || PlaylistTiles.ContextMenu is not { } menu || item is not (Playlist or AlbumGroup))
        {
            e.Handled = true;
            return;
        }

        menu.Items.Clear();
        if (item is AlbumGroup album)
        {
            AlbumTiles.FillMenu(menu.Items, vm, album);
            return;
        }

        var playlist = (Playlist)item;
        var actions = vm.Actions;
        menu.Items.Add(Menus.Item("Open playlist", "", () => vm.OpenPlaylist(playlist)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Menus.Item("Play", "", () => vm.PlayPlaylist(playlist, shuffle: false)));
        menu.Items.Add(Menus.Item("Shuffle", "", () => vm.PlayPlaylist(playlist, shuffle: true)));
        if (playlist.PlayableTracks is { Count: > 0 } tracks)
        {
            SongMenu.AddQueueItems(menu.Items, actions, tracks, $"\"{playlist.Name}\"");
        }

        menu.Items.Add(new Separator());
        SongMenu.AddPlaylistCoverItems(menu.Items, actions, playlist);
        menu.Items.Add(Menus.Item("Copy playlist name", "\uE8C8", () => SongClipboard.Copy(playlist.Name)));
        SongMenu.AddPlaylistLikeItem(menu.Items, actions, playlist);
    }

    // Column headers sort ascending, then descending, then back to the liked order (most recently liked first).
    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        if (e.Column.SortDirection == System.ComponentModel.ListSortDirection.Descending && ViewModel is { } vm)
        {
            e.Handled = true;
            e.Column.SortDirection = null;
            vm.SortByLikedTime();
        }
    }

    // The tiles scroll sideways: turn the mouse wheel into sideways scrolling while it's over them.
    private void OnPlaylistsWheel(object sender, MouseWheelEventArgs e)
    {
        if (PlaylistScroller.ScrollableWidth <= 0)
        {
            return; // nothing to scroll: let the wheel do nothing special
        }

        PlaylistScroller.ScrollToHorizontalOffset(PlaylistScroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }
}
