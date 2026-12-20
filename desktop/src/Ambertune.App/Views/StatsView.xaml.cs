using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;

namespace Ambertune.App.Views;

/// <summary>Stats page. The song lists are regular <see cref="Controls.TrackDataGrid"/>s; this opens the period menu.</summary>
public partial class StatsView : UserControl
{
    public StatsView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is StatsViewModel old)
            {
                old.PropertyChanged -= OnViewModelChanged;
            }

            if (e.NewValue is StatsViewModel vm)
            {
                vm.PropertyChanged += OnViewModelChanged;
                ShowMeasure(vm);
            }
        };
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StatsViewModel.Measure) && sender is StatsViewModel vm)
        {
            ShowMeasure(vm);
            ShowSort(TopSongsGrid, vm.SongsSort, vm.SongsSortDirection);
        }
    }

    // The song list's number column: plays, or the time played.
    private void ShowMeasure(StatsViewModel vm)
    {
        if (vm.ByTime)
        {
            AmountColumn.Header = "Time listened";
            AmountColumn.Binding = new System.Windows.Data.Binding(nameof(Core.Library.SongPlays.Listened)) { Converter = (System.Windows.Data.IValueConverter)FindResource("ListenedText") };
            AmountColumn.SortMemberPath = nameof(Core.Library.SongPlays.Listened);
        }
        else
        {
            AmountColumn.Header = "Plays";
            AmountColumn.Binding = new System.Windows.Data.Binding(nameof(Core.Library.SongPlays.Plays)) { StringFormat = "N0" };
            AmountColumn.SortMemberPath = nameof(Core.Library.SongPlays.Plays);
        }
    }

    private void OnMeasureClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not StatsViewModel vm)
        {
            return;
        }

        Menus.OpenBelow(MeasureButton, items =>
        {
            foreach (var measure in StatsViewModel.Measures)
            {
                // A tick marks the one shown now.
                items.Add(Menus.Item(StatsViewModel.Describe(measure), measure == vm.Measure ? "\uE73E" : "", () => vm.Measure = measure));
            }
        });
    }

    // Column headers sort. Text columns go A to Z, then Z to A, then back to the list's own order (most plays first, or
    // newest first for the history); the number and date columns start with the biggest / newest.
    private void OnSongsSorting(object sender, DataGridSortingEventArgs e)
    {
        if (DataContext is StatsViewModel vm)
        {
            Sort(TopSongsGrid, e, vm.SongsDefaultSort, vm.SortSongs);
        }
    }

    private void OnHistorySorting(object sender, DataGridSortingEventArgs e)
    {
        if (DataContext is StatsViewModel vm)
        {
            Sort(HistoryGrid, e, StatsViewModel.HistoryDefaultSort, vm.SortHistory);
        }
    }

    private static void Sort(DataGrid grid, DataGridSortingEventArgs e, string defaultSort, Action<string, ListSortDirection> sort)
    {
        e.Handled = true;
        var by = e.Column.SortMemberPath;
        var first = by.StartsWith("Track.", StringComparison.Ordinal) ? ListSortDirection.Ascending : ListSortDirection.Descending;
        ListSortDirection? next = e.Column.SortDirection switch
        {
            null => first,
            var current when current == first => Opposite(first),
            _ => by == defaultSort ? first : null, // the third click: back to the list's own order
        };

        if (next is null)
        {
            by = defaultSort;
            next = ListSortDirection.Descending;
        }

        sort(by, next.Value);
        ShowSort(grid, by, next.Value);
    }

    private static ListSortDirection Opposite(ListSortDirection direction) =>
        direction == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;

    // The arrow on the header of the column the list is sorted by (the page is built anew each time it's shown).
    private static void ShowSort(DataGrid grid, string by, ListSortDirection direction)
    {
        foreach (var column in grid.Columns)
        {
            // "Title · Artist" sorts by either part: it takes the part the list is sorted by.
            if (column.Header is Controls.SortPartsHeader parts && (by == parts.FirstPath || by == parts.SecondPath))
            {
                column.SortMemberPath = by;
            }

            column.SortDirection = column.SortMemberPath == by ? direction : null;
        }

        (grid as Controls.TrackDataGrid)?.ShowSortParts();
    }

    private void OnSongsLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is StatsViewModel vm)
        {
            ShowSort(TopSongsGrid, vm.SongsSort, vm.SongsSortDirection);
        }
    }

    private void OnHistoryLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is StatsViewModel vm)
        {
            ShowSort(HistoryGrid, vm.HistorySort, vm.HistorySortDirection);
        }
    }

    private void OnPeriodClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not StatsViewModel vm)
        {
            return;
        }

        Menus.OpenBelow(PeriodButton, items =>
        {
            foreach (var period in StatsViewModel.Periods)
            {
                // A tick marks the period shown now.
                items.Add(Menus.Item(StatsViewModel.Describe(period), period == vm.Period ? "" : "", () => vm.Period = period));
            }
        });
    }
}
