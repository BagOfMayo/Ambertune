using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Ambertune.Core.Models;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Set <c>PlaylistReorder.Move</c> on a playlist list: a playlist dragged up or down the list (or left and right, in the
/// top bar's row of playlists) is put where it's dropped (an accent line shows where), and the list scrolls near its edges. The action gets the playlist and its
/// new index. Songs, files and pictures dropped on a playlist are left to <see cref="SongDrop"/> and <see cref="CoverDrop"/>.
/// </summary>
public static class PlaylistReorder
{
    private const string Format = "Ambertune.Playlist";
    private const double AutoScrollMargin = 24;

    public static readonly DependencyProperty MoveProperty = DependencyProperty.RegisterAttached(
        "Move", typeof(Func<Playlist, int, bool>), typeof(PlaylistReorder), new PropertyMetadata(null, OnMoveChanged));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(DragState), typeof(PlaylistReorder));

    public static Func<Playlist, int, bool>? GetMove(DependencyObject element) => (Func<Playlist, int, bool>?)element.GetValue(MoveProperty);

    public static void SetMove(DependencyObject element, Func<Playlist, int, bool>? value) => element.SetValue(MoveProperty, value);

    private static void OnMoveChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not ListBox list || e.OldValue is not null || e.NewValue is null)
        {
            return;
        }

        list.SetValue(StateProperty, new DragState());
        list.AllowDrop = true;
        list.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        list.PreviewMouseMove += OnPreviewMouseMove;
        list.DragOver += OnDragOver;
        list.DragLeave += OnDragLeave;
        list.Drop += OnDrop;
    }

    private static DragState State(ListBox list) => (DragState)list.GetValue(StateProperty);

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        var state = State(list);
        state.Candidate = WindowHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as Playlist;
        state.Start = e.GetPosition(list);
    }

    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        var list = (ListBox)sender;
        var state = State(list);
        if (state.Candidate is not { } playlist || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var offset = e.GetPosition(list) - state.Start;
        if (Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance
            && Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance)
        {
            return;
        }

        state.Candidate = null;
        state.Dragging = playlist;
        try
        {
            DragDrop.DoDragDrop(list, new DataObject(Format, playlist), DragDropEffects.Move);
        }
        finally
        {
            state.Dragging = null;
            HideLine(list);
        }
    }

    /// <summary>The playlist being dragged in this list, or null when the drag is something else.</summary>
    private static Playlist? Dragged(ListBox list, DragEventArgs e) =>
        e.Data.GetDataPresent(Format) && e.Data.GetData(Format) is Playlist playlist && ReferenceEquals(playlist, State(list).Dragging)
            ? playlist
            : null;

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        var list = (ListBox)sender;
        if (Dragged(list, e) is null)
        {
            HideLine(list);
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        var along = Along(list, e.GetPosition(list));
        ShowLine(list, Target(list, along).LineY);
        AutoScroll(list, along);
    }

    private static void OnDragLeave(object sender, DragEventArgs e)
    {
        var list = (ListBox)sender;
        var point = e.GetPosition(list);
        if (point.X < 0 || point.Y < 0 || point.X > list.ActualWidth || point.Y > list.ActualHeight)
        {
            HideLine(list);
        }
    }

    private static void OnDrop(object sender, DragEventArgs e)
    {
        var list = (ListBox)sender;
        HideLine(list);
        if (Dragged(list, e) is not { } playlist)
        {
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        var from = list.Items.IndexOf(playlist);
        var to = Target(list, Along(list, e.GetPosition(list))).Index;
        if (from < 0)
        {
            return;
        }

        if (to > from)
        {
            to--; // it leaves its old place first
        }

        if (GetMove(list)?.Invoke(playlist, to) == true)
        {
            list.ScrollIntoView(playlist);
        }
    }

    /// <summary>The list lays its playlists out left to right (the top bar).</summary>
    private static bool IsSideways(ListBox list) =>
        list.Items.Count > 0 && list.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem first
        && VisualTreeHelper.GetParent(first) is StackPanel { Orientation: Orientation.Horizontal };

    /// <summary>The position along the list: down it, or across it when it's sideways.</summary>
    private static double Along(ListBox list, Point point) => IsSideways(list) ? point.X : point.Y;

    /// <summary>Where a drop at <paramref name="y"/> (along the list) puts the playlist, and where to draw the line.</summary>
    internal static (int Index, double LineY) Target(ListBox list, double y)
    {
        var sideways = IsSideways(list);
        var lastBottom = 0d;
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem row || !row.IsVisible)
            {
                continue; // scrolled away
            }

            var origin = row.TranslatePoint(new Point(0, 0), list);
            var top = sideways ? origin.X : origin.Y;
            var size = sideways ? row.ActualWidth : row.ActualHeight;
            if (y < top + (size / 2))
            {
                return (i, top);
            }

            lastBottom = top + size;
        }

        return (list.Items.Count, lastBottom);
    }

    private static void ShowLine(ListBox list, double y)
    {
        var state = State(list);
        if (state.Line is null && AdornerLayer.GetAdornerLayer(list) is { } layer)
        {
            state.Line = new InsertionAdorner(list, IsSideways(list));
            layer.Add(state.Line);
        }

        state.Line?.MoveTo(y);
    }

    private static void HideLine(ListBox list)
    {
        var state = State(list);
        if (state.Line is not null)
        {
            AdornerLayer.GetAdornerLayer(list)?.Remove(state.Line);
            state.Line = null;
        }
    }

    private static void AutoScroll(ListBox list, double y)
    {
        if (IsSideways(list))
        {
            // The top bar's playlists scroll in a ScrollViewer around the list.
            if (WindowHelpers.FindAncestor<ScrollViewer>(list) is { } bar)
            {
                var x = y - bar.HorizontalOffset; // the list's x, as seen in the bar
                if (x < AutoScrollMargin)
                {
                    bar.LineLeft();
                }
                else if (x > bar.ViewportWidth - AutoScrollMargin)
                {
                    bar.LineRight();
                }
            }

            return;
        }

        if (FindScrollViewer(list) is not { } scroller)
        {
            return;
        }

        if (y < AutoScrollMargin)
        {
            scroller.LineUp();
        }
        else if (y > list.ActualHeight - AutoScrollMargin)
        {
            scroller.LineDown();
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

        public Playlist? Candidate { get; set; }

        public Playlist? Dragging { get; set; }

        public InsertionAdorner? Line { get; set; }
    }
}
