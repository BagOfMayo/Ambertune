using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Ambertune.App.ViewModels;
using Ambertune.Core.Library;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Set <c>AlbumTiles.IsHost="True"</c> on an ItemsControl of album tiles. Clicks and the right-click menu are handled
/// once here, using the tile's data (the album) rather than per-tile command bindings, so tiles keep working while
/// the grid recycles or rebuilds them. The ItemsControl's DataContext must implement <see cref="IAlbumActions"/>.
/// </summary>
public static class AlbumTiles
{
    // The tile pressed (an album being dragged once the mouse moves far enough), and where.
    private static AlbumGroup? _dragAlbum;
    private static Point _dragStart;

    /// <summary>Tag on the tile's round play button (any other button in a tile opens the album).</summary>
    public const string PlayTag = "play";

    public static readonly DependencyProperty IsHostProperty = DependencyProperty.RegisterAttached(
        "IsHost", typeof(bool), typeof(AlbumTiles), new PropertyMetadata(false, OnIsHostChanged));

    public static bool GetIsHost(DependencyObject element) => (bool)element.GetValue(IsHostProperty);

    public static void SetIsHost(DependencyObject element, bool value) => element.SetValue(IsHostProperty, value);

    private static void OnIsHostChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not ItemsControl host || e.NewValue is not true)
        {
            return;
        }

        host.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnTileClick));

        // Dragging a tile: its songs, onto a playlist (or the "+" for a new one).
        host.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragAlbum = (e.OriginalSource as FrameworkElement)?.DataContext as AlbumGroup;
            _dragStart = e.GetPosition(host);
        };
        host.PreviewMouseLeftButtonUp += (_, _) => _dragAlbum = null;
        host.PreviewMouseMove += (_, e) =>
        {
            if (_dragAlbum is not { } album || e.LeftButton != MouseButtonState.Pressed)
            {
                _dragAlbum = null;
                return;
            }

            var moved = e.GetPosition(host) - _dragStart;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            _dragAlbum = null;
            var songs = album.Tracks.ToList();
            if (songs.Count == 0)
            {
                return;
            }

            e.Handled = true;
            Mouse.Capture(null); // the tile lets go, so it doesn't open the album when the mouse comes up
            SongDrag.Start(host, songs);
        };
        host.ContextMenu = new ContextMenu(); // must exist for ContextMenuOpening to fire; filled per right-click
        host.ContextMenuOpening += OnContextMenuOpening;
    }

    private static void OnTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ItemsControl { DataContext: IAlbumActions actions }
            || e.OriginalSource is not FrameworkElement { DataContext: AlbumGroup album } button)
        {
            return;
        }

        if (Equals(button.Tag, PlayTag))
        {
            actions.PlayAlbum(album);
        }
        else
        {
            actions.OpenAlbum(album);
        }

        e.Handled = true;
    }

    private static void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var host = (ItemsControl)sender;
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not AlbumGroup album
            || host.DataContext is not IAlbumActions actions
            || host.ContextMenu is not { } menu)
        {
            e.Handled = true; // right-click on empty space: no menu
            return;
        }

        menu.Items.Clear();
        FillMenu(menu.Items, actions, album);
    }

    /// <summary>An album tile's menu (also used by the Liked page, whose row mixes albums and playlists).</summary>
    internal static void FillMenu(ItemCollection items, IAlbumActions actions, AlbumGroup album)
    {
        items.Add(Menus.Item("Open album", "", () => actions.OpenAlbum(album)));
        items.Add(new Separator());
        items.Add(Menus.Item("Play", "\uE768", () => actions.PlayAlbum(album)));
        SongMenu.AddQueueAndPlaylistItems(items, actions.SongActions, album.Tracks, $"\"{album.Title}\"");
        items.Add(new Separator());
        SongMenu.AddAlbumCoverItems(items, actions.SongActions, album);
        items.Add(Menus.Item("Copy album name", "\uE8C8", () => SongClipboard.Copy(album.Title)));
        SongMenu.AddAlbumLikeItem(items, actions.SongActions, album);
        SongMenu.AddEditInfoItem(items, actions.SongActions, album.Tracks, $"\"{album.Title}\"", "Edit info of all songs…");
    }
}
