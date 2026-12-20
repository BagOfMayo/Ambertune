using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ambertune.App.ViewModels;
using Ambertune.Core.Playback;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// What a list of upcoming songs (the Queue page, the queue panel) does beyond <see cref="EditableList"/>: the right-click
/// menu (play now, move to top or bottom, playlists, remove, the song's other actions) and Ctrl+C.
/// </summary>
public static class QueueMenu
{
    /// <summary>Gives <paramref name="list"/> the queue's menu and Ctrl+C; <paramref name="viewModel"/> is asked each time.</summary>
    public static void Attach(ListBox list, Func<QueueViewModel?> viewModel)
    {
        list.ContextMenu = new ContextMenu(); // filled per right-click
        list.ContextMenuOpening += (_, e) => Fill(list, viewModel(), e);
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SongClipboard.Copy(SongClipboard.Lines(Selected(list).Select(i => i.Track)));
                e.Handled = true;
            }
        };
    }

    // The selected songs in list order.
    private static List<QueueItem> Selected(ListBox list) =>
        list.SelectedItems.OfType<QueueItem>().OrderBy(i => list.Items.IndexOf(i)).ToList();

    private static void Fill(ListBox list, QueueViewModel? vm, ContextMenuEventArgs e)
    {
        if (WindowHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not QueueItem item
            || vm is null
            || list.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }

        if (!list.SelectedItems.Contains(item))
        {
            list.SelectedItem = item; // right-click outside the selection acts on that song only
        }

        var items = Selected(list);
        var tracks = items.Select(i => i.Track).ToList();
        var several = items.Count > 1;
        var actions = vm.Actions;
        menu.Items.Clear();
        menu.Items.Add(Menus.Item("Play now", "", vm.PlayItemCommand, item));
        menu.Items.Add(Menus.Item("Move to top", "", () =>
        {
            foreach (var selected in Enumerable.Reverse(items))
            {
                vm.MoveToTopCommand.Execute(selected);
            }
        }));
        menu.Items.Add(Menus.Item("Move to bottom", "", () =>
        {
            foreach (var selected in items)
            {
                vm.MoveToBottomCommand.Execute(selected);
            }
        }));
        SongMenu.AddPlaylistItems(menu.Items, actions, tracks);

        var remove = Menus.Item(several ? $"Remove {items.Count} songs from queue" : "Remove from queue", "", () => vm.Remove(items));
        SongMenu.AddSongGroups(menu.Items, actions, tracks, item.Track, remove);
    }
}
