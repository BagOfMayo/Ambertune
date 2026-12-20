using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;
using Ambertune.Core.Models;

namespace Ambertune.App.Views;

/// <summary>The Playlists page: a tile per playlist. A click opens it, its round button plays it, F2 renames, Delete deletes.</summary>
public partial class PlaylistsView : UserControl
{
    public PlaylistsView()
    {
        InitializeComponent();
        Tiles.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnTileClick));
        Tiles.ContextMenu = new ContextMenu(); // filled per right-click
        Tiles.ContextMenuOpening += OnTileMenuOpening;
        Tiles.PreviewKeyDown += OnTileKeyDown;
    }

    private PlaylistsViewModel? ViewModel => DataContext as PlaylistsViewModel;

    private void OnTileClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || e.OriginalSource is not FrameworkElement { DataContext: Playlist playlist } button)
        {
            return;
        }

        if (Equals(button.Tag, AlbumTiles.PlayTag))
        {
            vm.Play(playlist, shuffle: false);
        }
        else
        {
            vm.Open(playlist);
        }

        e.Handled = true;
    }

    // The same menu as a playlist in the sidebar, with "Open playlist" first.
    private void OnTileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ViewModel is not { } vm || Tiles.ContextMenu is not { } menu
            || (e.OriginalSource as FrameworkElement)?.DataContext is not Playlist playlist)
        {
            e.Handled = true;
            return;
        }

        var actions = vm.Actions;
        menu.Items.Clear();
        menu.Items.Add(Menus.Item("Open playlist", "", () => vm.Open(playlist)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Menus.Item("Play", "", () => vm.Play(playlist, shuffle: false)));
        menu.Items.Add(Menus.Item("Shuffle", "", () => vm.Play(playlist, shuffle: true)));
        if (playlist.PlayableTracks is { Count: > 0 } tracks)
        {
            SongMenu.AddQueueItems(menu.Items, actions, tracks, $"\"{playlist.Name}\"");
        }

        menu.Items.Add(new Separator());
        SongMenu.AddPlaylistCoverItems(menu.Items, actions, playlist);
        menu.Items.Add(Menus.Item("Copy playlist name", "", () => SongClipboard.Copy(playlist.Name)));
        SongMenu.AddPlaylistLikeItem(menu.Items, actions, playlist);
        menu.Items.Add(new Separator());
        menu.Items.Add(Menus.Item("Export as .m3u file…", "", () => vm.Export(playlist)));
        if (playlist.IsSmart)
        {
            menu.Items.Add(Menus.Item("Edit rules…", "", () => vm.EditRules(playlist)));
        }

        menu.Items.Add(Menus.Item("Rename…", "", () => vm.Rename(playlist)));
        menu.Items.Add(Menus.Item("Delete…", "", () => vm.Delete(playlist)));
    }

    // F2 renames and Delete deletes the playlist whose tile has the keyboard focus.
    private void OnTileKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm || Keyboard.Modifiers != ModifierKeys.None
            || (Keyboard.FocusedElement as FrameworkElement)?.DataContext is not Playlist playlist)
        {
            return;
        }

        if (e.Key == Key.F2)
        {
            vm.Rename(playlist);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            vm.Delete(playlist);
            e.Handled = true;
        }
    }
}
