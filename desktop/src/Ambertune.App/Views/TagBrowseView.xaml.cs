using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;
using Ambertune.Core.Library;

namespace Ambertune.App.Views;

/// <summary>The Genres and Years pages.</summary>
public partial class TagBrowseView : UserControl
{
    public TagBrowseView()
    {
        InitializeComponent();
        GroupList.ContextMenu = new ContextMenu(); // filled per right-click
        GroupList.ContextMenuOpening += OnGroupMenuOpening;
        GroupList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && GroupList.SelectedItem is TagGroup group)
            {
                SongClipboard.Copy(group.Name);
                e.Handled = true;
            }
        };
        DataContextChanged += (_, _) =>
        {
            // The genre page doesn't need a Genre column (every song has that genre).
            GenreColumn.Visibility = DataContext is GenresViewModel ? Visibility.Collapsed : Visibility.Visible;
        };
    }

    private void OnGroupSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        AlbumScroller.ScrollToHorizontalOffset(0);
        if (GroupList.SelectedItem is { } item)
        {
            GroupList.ScrollIntoView(item);
        }
    }

    /// <summary>Clicking the genre or year that is already selected closes an album opened from it.</summary>
    private void OnGroupPressed(object sender, MouseButtonEventArgs e)
    {
        if (WindowHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { IsSelected: true }
            || DataContext is not TagBrowseViewModel vm)
        {
            return;
        }

        // An open album goes back to the genre's (year's) page first; on that page, a second click deselects it.
        if (vm.AlbumDetail is not null)
        {
            vm.CloseAlbum();
            return;
        }

        e.Handled = true; // the list mustn't select it again
        vm.SelectedGroup = null;
    }

    /// <summary>Right-click a genre or year: play or queue its songs, add them to a playlist, edit their info.</summary>
    private void OnGroupMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (WindowHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not TagGroup group
            || DataContext is not TagBrowseViewModel vm
            || GroupList.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }

        var label = $"\"{group.Name}\"";
        menu.Items.Clear();
        menu.Items.Add(Menus.Item("Play", "", () => vm.PlayGroup(group)));
        SongMenu.AddQueueAndPlaylistItems(menu.Items, vm.Actions, group.Tracks, label);
        menu.Items.Add(new Separator());
        SongMenu.AddTagGroupCoverItems(menu.Items, vm.Actions, group);
        menu.Items.Add(Menus.Item("Copy name", "", () => SongClipboard.Copy(group.Name)));
        SongMenu.AddEditInfoItem(menu.Items, vm.Actions, group.Tracks, label, "Edit info of all songs…");
    }

    /// <summary>The picture button: the genre's or year's own cover, or saving the cover.</summary>
    private void OnSetCoverClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is TagBrowseViewModel { SelectedGroup: { } group } vm)
        {
            Menus.OpenBelow((FrameworkElement)sender, items => SongMenu.AddTagGroupCoverItems(items, vm.Actions, group));
        }
    }

    // The album tiles scroll sideways: the mouse wheel does that while it's over them.
    private void OnAlbumsWheel(object sender, MouseWheelEventArgs e)
    {
        if (AlbumScroller.ScrollableWidth <= 0)
        {
            return;
        }

        AlbumScroller.ScrollToHorizontalOffset(AlbumScroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }
}
