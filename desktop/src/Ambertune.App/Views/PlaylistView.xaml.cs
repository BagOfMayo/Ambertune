using System.Windows;
using System.Windows.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;
using Ambertune.Core.Models;

namespace Ambertune.App.Views;

/// <summary>Playlist page. Reordering, removing and playing are handled by <see cref="EditableList"/>; this adds the row menu.</summary>
public partial class PlaylistView : UserControl
{
    public PlaylistView()
    {
        InitializeComponent();
        EntriesList.ContextMenu = new ContextMenu(); // filled per right-click
        EntriesList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.C && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            {
                SongClipboard.Copy(SongClipboard.Lines(Selected().Where(entry => !entry.IsMissing).Select(entry => entry.Track)));
                e.Handled = true;
            }
        };
    }

    // The selected entries in list order.
    private List<PlaylistEntry> Selected() =>
        EntriesList.SelectedItems.OfType<PlaylistEntry>().OrderBy(e => EntriesList.Items.IndexOf(e)).ToList();

    private PlaylistViewModel? ViewModel => DataContext as PlaylistViewModel;

    /// <summary>The picture button: the playlist's own cover (its songs keep theirs), or saving the cover.</summary>
    private void OnCoverOptionsClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { Playlist: { } playlist } vm)
        {
            Menus.OpenBelow((FrameworkElement)sender, items => SongMenu.AddPlaylistCoverItems(items, vm.Actions, playlist));
        }
    }

    private void OnListContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (WindowHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not PlaylistEntry entry
            || ViewModel is not { } vm
            || EntriesList.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }

        if (!EntriesList.SelectedItems.Contains(entry))
        {
            EntriesList.SelectedItem = entry; // right-click outside the selection acts on that song only
        }

        var entries = Selected();
        var tracks = entries.Where(e => !e.IsMissing).Select(e => e.Track).ToList();
        var actions = vm.Actions;
        menu.Items.Clear();
        menu.Items.Add(Menus.Item("Play from here", "\uE768", () => vm.Activate(entry)));
        if (tracks.Count > 0)
        {
            SongMenu.AddQueueItems(menu.Items, actions, tracks);
            SongMenu.AddPlaylistItems(menu.Items, actions, tracks, exclude: vm.Playlist);
        }

        // A smart playlist's songs are chosen by its rules: nothing to remove by hand.
        var remove = vm.IsSmart ? null
            : Menus.Item(entries.Count > 1 ? $"Remove {entries.Count} songs from playlist" : "Remove from playlist", "\uE711", () => vm.Remove(entries));

        // A missing file has nothing to go to or show.
        SongMenu.AddSongGroups(menu.Items, actions, tracks, entry.IsMissing ? null : entry.Track, remove);
    }
}
