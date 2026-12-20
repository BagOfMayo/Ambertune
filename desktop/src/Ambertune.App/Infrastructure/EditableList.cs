using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ambertune.App.ViewModels;

namespace Ambertune.App.Infrastructure;

/// <summary>The view model behind an editable list (the queue, a playlist).</summary>
public interface IEditableList
{
    /// <summary>Double-click or Enter: play this item.</summary>
    void Activate(object item);

    /// <summary>Moves the item to <paramref name="newIndex"/>; returns false if nothing changed.</summary>
    bool Move(object item, int newIndex);

    /// <summary>
    /// Moves several items together (in the list's order) to <paramref name="insertAt"/>, an index in the list as it is
    /// (where the insertion line is); returns false if nothing changed.
    /// </summary>
    bool MoveMany(IReadOnlyList<object> items, int insertAt);

    /// <summary>Removes these items (the ✕ on a row: one; Delete: every selected one), as one change that can be undone.</summary>
    void Remove(IReadOnlyList<object> items);

    /// <summary>Whether rows can be dragged into a new place now (not while a playlist shows sorted by a column).</summary>
    bool CanReorder => true;

    /// <summary>
    /// Songs dragged here from elsewhere (a song list, a playlist) go in at <paramref name="insertAt"/> (an index in the
    /// list as it is); false: the list doesn't take songs.
    /// </summary>
    bool InsertSongs(IReadOnlyList<Ambertune.Core.Models.Track> songs, int insertAt) => false;

    /// <summary>Whether songs dragged from <paramref name="songs"/>' source are taken (by <see cref="InsertSongs"/>).</summary>
    bool TakesSongs(DraggedSongs songs) => false;
}

/// <summary>
/// Set <c>EditableList.IsEnabled="True"</c> on a ListBox whose DataContext implements <see cref="IEditableList"/>:
/// drag-and-drop reordering (with an insertion line and auto-scroll), Alt+Up/Down to move, Delete to remove,
/// double-click/Enter to play, and buttons tagged "remove" inside rows. Dragging a selected row drags every selected one.
/// Above or below the list (over the page's header, the player bar) the drag still counts: the list scrolls that way and
/// a drop there goes to the top or bottom of what shows. A dragged item also carries its song, so it can be dropped on a
/// playlist in the sidebar.
/// </summary>
public static class EditableList
{
    public const string RemoveTag = "remove";
    private const string DragFormat = "Ambertune.EditableListItem";

    // Holding a dragged song near the list's top or bottom edge scrolls it: within this far of the edge, and past it
    // (over the page's header, the player bar), the further out the faster, at a steady pace while the mouse holds still.
    private const double AutoScrollZone = 80;
    private const double SlowestScroll = 120;   // pixels a second, at the zone's inner end
    private const double ScrollPerPixelOut = 8; // pixels a second more for every pixel further out
    private const double FastestScroll = 3000;

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(EditableList), new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(DragState), typeof(EditableList));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not ListBox list || e.NewValue is not true)
        {
            return;
        }

        list.SetValue(StateProperty, new DragState());
        list.AllowDrop = true;
        list.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        list.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
        list.PreviewMouseMove += OnPreviewMouseMove;
        list.DragEnter += OnDragOver;
        list.DragOver += OnDragOver;
        list.DragLeave += OnDragLeave;
        list.Drop += OnDrop;
        list.MouseDoubleClick += OnMouseDoubleClick;
        list.PreviewKeyDown += OnPreviewKeyDown;
        list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnButtonClick));

        // The window watches this list's drags too: above or below the list (over the page's header, the player bar)
        // they still reorder. Only while the list shows.
        DragEventHandler over = (_, args) => OnWindowDragOver(list, args);
        DragEventHandler drop = (_, args) => OnWindowDrop(list, args);
        Window? hooked = null;
        list.Loaded += (_, _) =>
        {
            hooked?.RemoveHandler(UIElement.PreviewDragOverEvent, over);
            hooked?.RemoveHandler(UIElement.PreviewDropEvent, drop);
            hooked = Window.GetWindow(list);
            hooked?.AddHandler(UIElement.PreviewDragOverEvent, over);
            hooked?.AddHandler(UIElement.PreviewDropEvent, drop);
        };
        list.Unloaded += (_, _) =>
        {
            hooked?.RemoveHandler(UIElement.PreviewDragOverEvent, over);
            hooked?.RemoveHandler(UIElement.PreviewDropEvent, drop);
            hooked = null;
        };
    }

    private static DragState State(ListBox list) => (DragState)list.GetValue(StateProperty);

    private static IEditableList? Owner(ListBox list) => list.DataContext as IEditableList;

    private static object? ItemAt(object? source) =>
        WindowHelpers.FindAncestor<ListBoxItem>(source as DependencyObject)?.DataContext;

    private static bool IsOnButton(object? source) =>
        WindowHelpers.FindAncestor<ButtonBase>(source as DependencyObject) is not null;

    private static void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is ListBox list && e.OriginalSource is FrameworkElement { Tag: RemoveTag, DataContext: { } item })
        {
            Owner(list)?.Remove([item]);
            e.Handled = true;
        }
    }

    private static void OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox list && e.ChangedButton == MouseButton.Left && !IsOnButton(e.OriginalSource) && ItemAt(e.OriginalSource) is { } item)
        {
            Owner(list)?.Activate(item);
            e.Handled = true;
        }
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ListBox list || list.SelectedItem is not { } item || Owner(list) is not { } owner)
        {
            return;
        }

        var index = list.Items.IndexOf(item);
        var key = e.Key == Key.System ? e.SystemKey : e.Key; // Alt+key arrives as Key.System
        var alt = Keyboard.Modifiers == ModifierKeys.Alt;
        switch (key)
        {
            case Key.Enter:
                owner.Activate(item);
                break;
            case Key.Delete:
            {
                // Every selected item goes, in list order; the item after them is selected next.
                var selected = list.SelectedItems.Cast<object>().OrderBy(list.Items.IndexOf).ToList();
                var first = selected.Count == 0 ? index : list.Items.IndexOf(selected[0]);
                owner.Remove(selected);

                if (list.Items.Count > 0)
                {
                    Reselect(list, list.Items[Math.Clamp(first, 0, list.Items.Count - 1)]!);
                }

                break;
            }

            case Key.Up when alt && list.SelectedItems.Count == 1:
                MoveTo(list, item, index - 1);
                break;
            case Key.Down when alt && list.SelectedItems.Count == 1:
                MoveTo(list, item, index + 1);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // ----- Drag and drop -----

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        var state = State(list);
        state.Candidate = IsOnButton(e.OriginalSource) ? null : ItemAt(e.OriginalSource);
        state.Start = e.GetPosition(list);
        state.SelectOnRelease = null;
        state.DeselectOnRelease = null;

        // A click on the row that's already the only one selected deselects it, when released without a drag.
        if (state.Candidate is { } only && e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None
            && list.SelectedItems.Count == 1 && list.SelectedItems.Contains(only))
        {
            state.DeselectOnRelease = only;
        }

        // A click on one of several selected rows keeps them selected, so they can be dragged together; released
        // without a drag, it selects just that row (as a click does).
        if (state.Candidate is { } picked && Keyboard.Modifiers == ModifierKeys.None && list.SelectedItems.Count > 1 && list.SelectedItems.Contains(picked))
        {
            state.SelectOnRelease = picked;
            (list.ItemContainerGenerator.ContainerFromItem(picked) as ListBoxItem)?.Focus();
            e.Handled = true;
            return;
        }

        if (state.Candidate is { } item && Keyboard.Modifiers == ModifierKeys.Shift
            && SelectionRange.Extend(list.Items, list.SelectedItems, item) is { } range)
        {
            list.SelectedItems.Clear();
            foreach (var selected in range)
            {
                list.SelectedItems.Add(selected);
            }

            (list.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private static void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        var state = State(list);
        if (state.SelectOnRelease is { } item)
        {
            state.SelectOnRelease = null;
            list.SelectedItems.Clear();
            list.SelectedItem = item;
        }

        if (state.DeselectOnRelease is { } selected)
        {
            state.DeselectOnRelease = null;
            if (ItemAt(e.OriginalSource) == selected)
            {
                list.SelectedItems.Remove(selected);
            }
        }
    }

    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        var list = (ListBox)sender;
        var state = State(list);
        if (state.Candidate is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var offset = e.GetPosition(list) - state.Start;
        if (Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance
            && Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance)
        {
            return;
        }

        var item = state.Candidate;
        state.Candidate = null;
        state.SelectOnRelease = null;
        state.DeselectOnRelease = null;
        state.Dragging = item;

        // A selected row brings every selected one along (in the list's order).
        state.DraggingAll = list.SelectedItems.Contains(item) && list.SelectedItems.Count > 1
            ? list.SelectedItems.Cast<object>().OrderBy(list.Items.IndexOf).ToList()
            : [item];

        try
        {
            var data = new DataObject(DragFormat, item);
            var songs = state.DraggingAll.Select(SongOf).OfType<Ambertune.Core.Models.Track>().ToList();
            if (songs.Count > 0)
            {
                SongDrag.Add(data, new DraggedSongs(songs, (list.DataContext as PlaylistViewModel)?.Playlist, list.DataContext is QueueViewModel));
            }

            DragDrop.DoDragDrop(list, data, DragDropEffects.Move | DragDropEffects.Copy);
        }
        finally
        {
            state.Dragging = null;
            state.DraggingAll = [];
            HideInsertionLine(list);
        }
    }

    // Is the mouse above or below the list (within its width)? Then the drag is still this list's.
    private static bool IsAboveOrBelow(ListBox list, Point point) =>
        point.X >= 0 && point.X <= list.ActualWidth && (point.Y < 0 || point.Y > list.ActualHeight);

    private static bool IsOver(ListBox list, Point point) =>
        point.X >= 0 && point.X <= list.ActualWidth && point.Y >= 0 && point.Y <= list.ActualHeight;

    // Over the whole window: a drag this list takes (its own rows, or songs for the queue) is still its own above or
    // below it (over the page's or panel's header, the player bar): the line stays at that edge and the list scrolls.
    // Beside it (back on the page it came from, the sidebar) the line goes.
    private static void OnWindowDragOver(ListBox list, DragEventArgs e)
    {
        var point = e.GetPosition(list);
        var own = IsOwnDrag(list, e);
        if (!list.IsVisible || (!own && SongsFromElsewhere(list, e) is null))
        {
            return;
        }

        if (!IsAboveOrBelow(list, point))
        {
            if (!IsOver(list, point))
            {
                HideInsertionLine(list); // beside the list: not for it any more
            }

            return; // over the list: it handles it
        }

        e.Handled = true;
        e.Effects = own ? DragDropEffects.Move : DragDropEffects.Copy;
        ShowInsertionLine(list, DropTarget(list, point.Y).LineY);
        AutoScroll(list, point.Y);
    }

    private static void OnWindowDrop(ListBox list, DragEventArgs e)
    {
        var point = e.GetPosition(list);
        var own = IsOwnDrag(list, e);
        var songs = own ? null : SongsFromElsewhere(list, e);
        if (!IsOver(list, point))
        {
            HideInsertionLine(list); // dropped somewhere else: the line goes either way
        }

        if (!list.IsVisible || (!own && songs is null) || !IsAboveOrBelow(list, point))
        {
            return;
        }

        e.Handled = true;
        var index = DropTarget(list, point.Y).Index;
        if (own)
        {
            e.Effects = DragDropEffects.Move;
            DropAt(list, index);
            return;
        }

        e.Effects = DragDropEffects.Copy;
        list.Dispatcher.BeginInvoke(() => Owner(list)?.InsertSongs(songs!.Songs, index)); // after the drag source is done
    }

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        var list = (ListBox)sender;
        if (!IsOwnDrag(list, e))
        {
            if (SongsFromElsewhere(list, e) is not null)
            {
                // Songs from a song list or a playlist: the line shows where they'll go in.
                e.Handled = true;
                e.Effects = DragDropEffects.Copy;
                var at = e.GetPosition(list).Y;
                ShowInsertionLine(list, DropTarget(list, at).LineY);
                AutoScroll(list, at);
                return;
            }

            HideInsertionLine(list);
            return; // not a reorder: songs or files may still be for the playlist page or the window
        }

        e.Handled = true;
        e.Effects = DragDropEffects.Move;
        var y = e.GetPosition(list).Y;
        ShowInsertionLine(list, DropTarget(list, y).LineY);
        AutoScroll(list, y);
    }

    private static void OnDragLeave(object sender, DragEventArgs e)
    {
        var list = (ListBox)sender;
        var point = e.GetPosition(list);
        if (point.X < 0 || point.Y < 0 || point.X > list.ActualWidth || point.Y > list.ActualHeight)
        {
            HideInsertionLine(list);
        }
    }

    private static void OnDrop(object sender, DragEventArgs e)
    {
        var list = (ListBox)sender;
        HideInsertionLine(list);
        if (!IsOwnDrag(list, e))
        {
            if (SongsFromElsewhere(list, e) is { } songs)
            {
                e.Handled = true;
                e.Effects = DragDropEffects.Copy;
                var index = DropTarget(list, e.GetPosition(list).Y).Index;
                list.Dispatcher.BeginInvoke(() => Owner(list)?.InsertSongs(songs.Songs, index)); // after the drag source is done
            }

            return;
        }

        e.Handled = true;
        DropAt(list, DropTarget(list, e.GetPosition(list).Y).Index);
    }

    // The dragged rows go to the insertion index (in the list as it is).
    private static void DropAt(ListBox list, int target)
    {
        var state = State(list);
        var items = state.DraggingAll.Where(i => list.Items.IndexOf(i) >= 0).ToList();
        if (items.Count == 0)
        {
            return;
        }

        if (items.Count > 1)
        {
            if (Owner(list)?.MoveMany(items, target) == true)
            {
                Reselect(list, items);
            }

            return;
        }

        var item = items[0];
        var from = list.Items.IndexOf(item);
        if (target > from)
        {
            target--; // the item leaves its old slot first
        }

        MoveTo(list, item, target);
    }

    // The song a queue item or playlist entry stands for (none for a playlist entry whose file is missing).
    private static Ambertune.Core.Models.Track? SongOf(object item) => item switch
    {
        Ambertune.Core.Playback.QueueItem queued => queued.Track,
        Ambertune.Core.Models.PlaylistEntry { IsMissing: false } entry => entry.Track,
        _ => null,
    };

    // Only reorder items dragged from this same list (and only while it can be reordered).
    private static bool IsOwnDrag(ListBox list, DragEventArgs e) =>
        e.Data.GetDataPresent(DragFormat) && State(list).Dragging is { } dragging && ReferenceEquals(e.Data.GetData(DragFormat), dragging)
        && Owner(list)?.CanReorder != false;

    // Songs from elsewhere that this list takes (the queue: songs from a song list or a playlist).
    private static DraggedSongs? SongsFromElsewhere(ListBox list, DragEventArgs e) =>
        State(list).Dragging is null && SongDrag.SongsIn(e.Data) is { Songs.Count: > 0 } songs && Owner(list)?.TakesSongs(songs) == true ? songs : null;

    /// <summary>
    /// Insertion index for the mouse position (in list coordinates), plus where to draw the line. Above the list counts
    /// as its top edge, below it as its bottom edge: the rows showing there.
    /// </summary>
    private static (int Index, double LineY) DropTarget(ListBox list, double y)
    {
        y = Math.Clamp(y, 1, Math.Max(1, list.ActualHeight - 1));
        var lastBottom = 0d;
        var lastShown = -1;
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem row || !row.IsVisible)
            {
                continue; // not realized (scrolled far away)
            }

            lastShown = i;

            var top = row.TranslatePoint(new Point(0, 0), list).Y;
            if (top > list.ActualHeight)
            {
                return (i, lastBottom); // made ahead of scrolling, not showing: after the last row that shows
            }

            if (y < top + (row.ActualHeight / 2))
            {
                return (i, top);
            }

            lastBottom = top + row.ActualHeight;
        }

        // Below every row that's made: right after the last one (the end of the list only when that's the last song;
        // rows further down may not be made yet when the ones showing fill the list exactly).
        return (lastShown < 0 ? list.Items.Count : lastShown + 1, lastBottom);
    }

    private static void MoveTo(ListBox list, object item, int index)
    {
        if (index >= 0 && index < list.Items.Count && Owner(list)?.Move(item, index) == true)
        {
            Reselect(list, item);
        }
    }

    // Lists may be rebuilt after a change; select the item again and give its row keyboard focus.
    private static void Reselect(ListBox list, object item) => list.Dispatcher.BeginInvoke(() =>
    {
        list.SelectedItem = item;
        list.ScrollIntoView(item);
        list.UpdateLayout();
        (list.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
    }, DispatcherPriority.Loaded);

    // After moving several rows: they stay selected.
    private static void Reselect(ListBox list, IReadOnlyList<object> items) => list.Dispatcher.BeginInvoke(() =>
    {
        list.SelectedItems.Clear();
        foreach (var item in items.Where(list.Items.Contains))
        {
            list.SelectedItems.Add(item);
        }

        if (list.SelectedItems.Count > 0)
        {
            list.ScrollIntoView(items[0]);
            list.UpdateLayout();
            (list.ItemContainerGenerator.ContainerFromItem(items[0]) as ListBoxItem)?.Focus();
        }
    }, DispatcherPriority.Loaded);

    private static void ShowInsertionLine(ListBox list, double y)
    {
        y = Math.Clamp(y, 1, Math.Max(1, list.ActualHeight - 1)); // never outside the list (over its header or the player bar)
        var state = State(list);
        if (state.Line is null && AdornerLayer.GetAdornerLayer(list) is { } layer)
        {
            state.Line = new InsertionAdorner(list);
            layer.Add(state.Line);
        }

        state.Line?.MoveTo(y);
    }

    private static void HideInsertionLine(ListBox list)
    {
        var state = State(list);
        state.ScrollTimer?.Stop();
        if (state.Line is not null)
        {
            AdornerLayer.GetAdornerLayer(list)?.Remove(state.Line);
            state.Line = null;
        }
    }

    // Where the mouse is now (list coordinates); a timer does the scrolling, so its speed depends on how far out the mouse
    // is, not on how often it moves.
    private static void AutoScroll(ListBox list, double y)
    {
        var state = State(list);
        state.ScrollY = y;
        state.LastDragOver = Environment.TickCount64;
        if (ScrollSpeed(list, y) == 0)
        {
            state.ScrollTimer?.Stop();
            return;
        }

        if (state.ScrollTimer is null)
        {
            state.ScrollTimer = new DispatcherTimer(DispatcherPriority.Input, list.Dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
            state.ScrollTimer.Tick += (_, _) => ScrollTick(list);
        }

        if (!state.ScrollTimer.IsEnabled)
        {
            state.ScrollCarry = 0;
            state.LastTick = Environment.TickCount64;
            state.ScrollTimer.Start();
        }
    }

    /// <summary>Pixels a second to scroll for the mouse at <paramref name="y"/>: negative up, positive down, 0 away from the edges.</summary>
    public static double ScrollSpeed(ListBox list, double y)
    {
        var zone = Math.Min(AutoScrollZone, list.ActualHeight / 3);
        var depth = y < zone ? zone - y : y > list.ActualHeight - zone ? y - (list.ActualHeight - zone) : 0;
        if (depth <= 0)
        {
            return 0;
        }

        var speed = Math.Min(FastestScroll, SlowestScroll + (depth * ScrollPerPixelOut));
        return y < zone ? -speed : speed;
    }

    private static void ScrollTick(ListBox list)
    {
        var state = State(list);
        var now = Environment.TickCount64;
        var elapsed = Math.Clamp((now - state.LastTick) / 1000.0, 0, 0.1);
        state.LastTick = now;
        var speed = ScrollSpeed(list, state.ScrollY);
        if (now - state.LastDragOver > 1500 || speed == 0 || !list.IsVisible || FindScrollViewer(list) is not { } scroller)
        {
            state.ScrollTimer?.Stop(); // the drag ended or went elsewhere
            return;
        }

        // Rows or pixels: a list scrolling by rows moves a row at a time once enough has piled up.
        var byRows = scroller.CanContentScroll && VirtualizingPanel.GetScrollUnit(list) != ScrollUnit.Pixel;
        var rowHeight = list.ItemContainerGenerator.ContainerFromIndex((int)Math.Min(scroller.VerticalOffset, Math.Max(0, list.Items.Count - 1))) is FrameworkElement row
            && row.ActualHeight > 0 ? row.ActualHeight : 56;
        state.ScrollCarry += speed * elapsed / (byRows ? rowHeight : 1);
        var step = byRows ? Math.Truncate(state.ScrollCarry) : state.ScrollCarry;
        if (step == 0)
        {
            return;
        }

        state.ScrollCarry -= step;
        var before = scroller.VerticalOffset;
        scroller.ScrollToVerticalOffset(Math.Clamp(before + step, 0, scroller.ScrollableHeight));
        scroller.UpdateLayout();
        if (scroller.VerticalOffset != before && state.Line is not null)
        {
            ShowInsertionLine(list, DropTarget(list, state.ScrollY).LineY); // the rows moved under the mouse
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroller)
            {
                return scroller;
            }

            if (FindScrollViewer(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private sealed class DragState
    {
        public Point Start { get; set; }

        public object? Candidate { get; set; }

        public object? Dragging { get; set; }

        /// <summary>Every row being dragged (the selected ones when a selected row was dragged), in list order.</summary>
        public List<object> DraggingAll { get; set; } = [];

        /// <summary>A click on one of several selected rows: selects just it when released without a drag.</summary>
        public object? SelectOnRelease { get; set; }

        /// <summary>A click on the only selected row: deselects it when released without a drag.</summary>
        public object? DeselectOnRelease { get; set; }

        public InsertionAdorner? Line { get; set; }

        public DispatcherTimer? ScrollTimer { get; set; }

        /// <summary>The mouse's height in the list at the last drag event, and when that was.</summary>
        public double ScrollY { get; set; }

        public long LastDragOver { get; set; }

        public long LastTick { get; set; }

        /// <summary>Scrolling not done yet (part of a row).</summary>
        public double ScrollCarry { get; set; }
    }
}
