using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;
using Ambertune.Core.Models;

namespace Ambertune.App.Controls;

/// <summary>
/// Song list used on every page: double-click or Enter plays, right-click on a row opens the song menu, and songs can be
/// dragged onto a playlist in the sidebar. Its DataContext must be a <see cref="TrackListViewModel"/>. Rows are songs,
/// or rows that stand for one (<see cref="ITrackItem"/>: a play count, a history entry).
/// </summary>
public class TrackDataGrid : DataGrid
{
    // A drag that may start: where the button went down, on which row, and the selection it had then.
    private Point _dragStart;
    private object? _dragItem;
    private List<object>? _dragSelection;

    // A plain click on the only selected song: it's deselected when the button comes up without a drag.
    private object? _deselectOnRelease;

    /// <summary>Pass mouse-wheel scrolling to the parent (for grids placed inside a page-level ScrollViewer).</summary>
    public static readonly DependencyProperty ForwardMouseWheelProperty = DependencyProperty.Register(
        nameof(ForwardMouseWheel), typeof(bool), typeof(TrackDataGrid), new PropertyMetadata(false));

    /// <summary>
    /// A sort from a column header. The title column's two headers (<see cref="SortPartsHeader"/>, Title and Artist) sort
    /// by the one clicked: switching between them starts again at A to Z.
    /// </summary>
    protected override void OnSorting(DataGridSortingEventArgs eventArgs)
    {
        if (eventArgs.Column.Header is SortPartsHeader header)
        {
            var path = header.TakePressedPath() ?? eventArgs.Column.SortMemberPath ?? header.FirstPath;
            if (path != eventArgs.Column.SortMemberPath)
            {
                eventArgs.Column.SortDirection = null;
                eventArgs.Column.SortMemberPath = path;
            }
        }

        base.OnSorting(eventArgs);
        ShowSortParts();
    }

    /// <summary>The Title or Artist header of the title column was clicked: sorts by it (again: the other way round).</summary>
    public void SortByPart(DataGridColumn column, string path)
    {
        if (column.Header is SortPartsHeader header)
        {
            header.Press(path);
        }

        OnSorting(new DataGridSortingEventArgs(column));
    }

    /// <summary>Shows on the title column's Title and Artist headers which one the list is sorted by (and which way).</summary>
    public void ShowSortParts()
    {
        foreach (var column in Columns)
        {
            if (column.Header is SortPartsHeader header)
            {
                header.ShowActive(column.SortDirection is null ? null : column.SortMemberPath, column.SortDirection);
            }
        }
    }

    /// <summary>Room each star-width column (title, album) keeps, up to <see cref="MinStarSpace"/> in all.</summary>
    public const double MinStarColumnSpace = 85;

    /// <summary>The most room the star-width columns keep between them (title and album: 170).</summary>
    public const double MinStarSpace = 170;

    /// <summary>
    /// The narrowest the list lays out: its fixed columns (cover, heart, time…) plus room for the title and album. Given
    /// less (a narrow page, the Artists details beside the queue panel), it keeps this width and is cut off on the right,
    /// like the Songs page under the queue panel: the cover, title and album stay readable. (Squeezed, WPF shrank every
    /// column, cover included, to 20 px and the rows looked empty.)
    /// </summary>
    private double NarrowestWidth()
    {
        var shown = Columns.Where(c => c.Visibility == Visibility.Visible).ToList();
        var stars = shown.Count(c => c.Width.IsStar);
        if (stars == 0)
        {
            return 0;
        }

        return shown.Where(c => !c.Width.IsStar).Sum(c => c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth)
               + Math.Min(MinStarSpace, MinStarColumnSpace * stars);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var narrowest = NarrowestWidth();
        var size = base.MeasureOverride(constraint.Width < narrowest ? new Size(narrowest, constraint.Height) : constraint);
        return size.Width < narrowest ? new Size(narrowest, size.Height) : size;
    }

    protected override Size ArrangeOverride(Size arrangeBounds)
    {
        var narrowest = NarrowestWidth();
        return base.ArrangeOverride(arrangeBounds.Width < narrowest ? new Size(narrowest, arrangeBounds.Height) : arrangeBounds);
    }

    public TrackDataGrid()
    {
        Loaded += (_, _) => ShowSortParts();
        // A menu instance must exist for ContextMenuOpening to fire; its items are rebuilt for each right-click.
        ContextMenu = new ContextMenu();

        // A page opened for one of its songs (the player bar's song name, "Go to album"): scroll to it once it shows.
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is TrackListViewModel old)
            {
                old.PropertyChanged -= OnHostPropertyChanged;
            }

            if (e.NewValue is TrackListViewModel host)
            {
                host.PropertyChanged += OnHostPropertyChanged;
            }

            // The same list showing other songs (another album's page): it starts at the top, not where the last one was.
            if (e.OldValue is not null && e.NewValue is not null && FindDescendant<ScrollViewer>(this) is { } viewer)
            {
                viewer.ScrollToTop();
            }

            RevealWhenShown();
        };
        Loaded += (_, _) => RevealWhenShown();
    }

    private void OnHostPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrackListViewModel.RevealTrack))
        {
            RevealWhenShown();
        }
    }

    // After the rows are laid out: select the song asked for and scroll it to the middle of the list.
    private void RevealWhenShown()
    {
        if (!IsLoaded || Host is not { RevealTrack: not null } host)
        {
            return;
        }

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            if (!ReferenceEquals(Host, host) || host.RevealTrack is not { } wanted)
            {
                return;
            }

            host.RevealTrack = null;
            var item = Items.Cast<object>().FirstOrDefault(i => TrackOf(i) is { } track
                && (ReferenceEquals(track, wanted) || string.Equals(track.FilePath, wanted.FilePath, StringComparison.OrdinalIgnoreCase)));
            if (item is null)
            {
                return;
            }

            SelectedItem = item;
            ScrollIntoView(item);
            UpdateLayout();
            if (ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row && FindDescendant<ScrollViewer>(this) is { } viewer
                && VirtualizingPanel.GetScrollUnit(this) == ScrollUnit.Pixel)
            {
                // ScrollIntoView leaves the row at the list's bottom edge: move it up to the middle.
                var rows = viewer.Template?.FindName("PART_ScrollContentPresenter", viewer) as UIElement ?? viewer;
                var top = row.TranslatePoint(new Point(0, 0), rows).Y;
                viewer.ScrollToVerticalOffset(Math.Max(0, viewer.VerticalOffset + top - (viewer.ViewportHeight - row.ActualHeight) / 2));
            }
        });
    }

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as T ?? FindDescendant<T>(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    public bool ForwardMouseWheel
    {
        get => (bool)GetValue(ForwardMouseWheelProperty);
        set => SetValue(ForwardMouseWheelProperty, value);
    }

    private TrackListViewModel? Host => DataContext as TrackListViewModel;

    /// <summary>The song a row stands for.</summary>
    public static Track? TrackOf(object? item) => item as Track ?? (item as ITrackItem)?.Track;

    protected override void OnMouseDoubleClick(MouseButtonEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.ChangedButton == MouseButton.Left
            && WindowHelpers.FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(e.OriginalSource as DependencyObject) is null // two quick clicks on the heart
            && TrackOf(WindowHelpers.FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item) is { } track)
        {
            Host?.PlayTrackCommand.Execute(track);
            e.Handled = true;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && TrackOf(SelectedItem) is { } track)
        {
            Host?.PlayTrackCommand.Execute(track);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && SelectedItems.Count > 0)
        {
            SongClipboard.Copy(SongClipboard.Lines(SelectedTracksInListOrder())); // "Artist - Title", one per line
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F2 && SelectedItems.Count > 0 && Host is { } host)
        {
            _ = host.Actions.Info.EditAsync(SelectedTracksInListOrder()); // F2: edit the selected songs' info
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        var row = WindowHelpers.FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
        if (TrackOf(row?.Item) is not { } track || Host is not { } host || ContextMenu is not { } menu)
        {
            e.Handled = true; // header, empty space, or no host: no menu
            return;
        }

        if (!row!.IsSelected)
        {
            SelectedItem = row.Item; // right-click outside the selection acts on that song only
        }

        // Most items act on every selected song, in the order the list shows them; "Save cover", "Go to" and
        // "Show in File Explorer" use the song that was right-clicked.
        var songs = SelectedTracksInListOrder();
        var actions = host.Actions;

        menu.Items.Clear();
        menu.Items.Add(Menus.Item("Play", "\uE768", host.PlayTrackCommand, track));
        SongMenu.AddQueueAndPlaylistItems(menu.Items, actions, songs);
        SongMenu.AddSongGroups(menu.Items, actions, songs, track);
        base.OnContextMenuOpening(e);
    }

    /// <summary>The selected songs in the order the list shows them (each once: a history can list a song more than once).</summary>
    internal List<Track> SelectedTracksInListOrder() =>
        SelectedItems.Cast<object>()
            .Select(item => (Track: TrackOf(item), Index: Items.IndexOf(item)))
            .Where(entry => entry.Track is not null)
            .OrderBy(entry => entry.Index)
            .Select(entry => entry.Track!)
            .Distinct(ReferenceEqualityComparer.Instance)
            .Cast<Track>()
            .ToList();

    // ----- Dragging songs (onto a playlist) -----

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragItem = null;
        _dragSelection = null;
        _deselectOnRelease = null;
        var source = e.OriginalSource as DependencyObject;
        if (e.ClickCount == 1
            && WindowHelpers.FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(source) is null
            && WindowHelpers.FindAncestor<DataGridRow>(source) is { } row
            && TrackOf(row.Item) is not null)
        {
            _dragStart = e.GetPosition(this);
            _dragItem = row.Item;

            // Shift+click outside the selection stretches it to the clicked song (3-5 selected, Shift+click 1: 1-5).
            if (Keyboard.Modifiers == ModifierKeys.Shift && SelectionRange.Extend(Items, SelectedItems, row.Item) is { } range)
            {
                BeginUpdateSelectedItems();
                SelectedItems.Clear();
                foreach (var selected in range)
                {
                    SelectedItems.Add(selected);
                }

                EndUpdateSelectedItems();
                if (Columns.Count > 0)
                {
                    CurrentCell = new DataGridCellInfo(row.Item, Columns[0]);
                }

                row.Focus();
                e.Handled = true;
                return;
            }

            // Pressing a song of a multi-selection selects just that song (as a click does), but dragging from there
            // carries the whole selection: it's kept to come back when the drag starts.
            if (row.IsSelected && SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
            {
                _dragSelection = SelectedItems.Cast<object>().ToList();
            }

            // A click on the song that's already the only one selected deselects it (on release: a drag still carries it).
            if (row.IsSelected && SelectedItems.Count == 1 && Keyboard.Modifiers == ModifierKeys.None)
            {
                _deselectOnRelease = row.Item;
            }
        }

        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if (_deselectOnRelease is not { } item)
        {
            return;
        }

        _deselectOnRelease = null;
        if (WindowHelpers.FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item == item && SelectedItems.Contains(item))
        {
            Deselect(item);
        }
    }

    /// <summary>Takes <paramref name="item"/> out of the selection (what a second click on a selected song does).</summary>
    internal void Deselect(object item)
    {
        SelectedItems.Remove(item);
        if (SelectedItems.Count == 0)
        {
            SelectedItem = null;
        }
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_dragItem is not { } item)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragItem = null;
            _dragSelection = null;
            return;
        }

        var offset = e.GetPosition(this) - _dragStart;
        if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragItem = null;
        _deselectOnRelease = null; // a drag, not a click
        var songs = SongsToDrag(item);
        if (songs.Count == 0)
        {
            return;
        }

        e.Handled = true;
        Mouse.Capture(null); // ends the grid's own drag-to-select
        SongDrag.Start(this, songs);
    }

    /// <summary>
    /// What a drag starting on <paramref name="item"/> carries: the selection it's part of (brought back when the press
    /// narrowed it to this song), in list order, or else just this song.
    /// </summary>
    internal List<Track> SongsToDrag(object item)
    {
        if (_dragSelection is { } selection)
        {
            _dragSelection = null;
            foreach (var selected in selection.Where(s => !SelectedItems.Contains(s) && Items.Contains(s)))
            {
                SelectedItems.Add(selected);
            }
        }

        return SelectedItems.Contains(item) ? SelectedTracksInListOrder() : TrackOf(item) is { } track ? [track] : [];
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (ForwardMouseWheel && !e.Handled && VisualTreeHelper.GetParent(this) is UIElement parent)
        {
            e.Handled = true;
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = MouseWheelEvent,
                Source = this,
            });
            return;
        }

        base.OnPreviewMouseWheel(e);
    }
}
