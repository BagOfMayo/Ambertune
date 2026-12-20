using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;
using Ambertune.Core.Library;

namespace Ambertune.App.Views;

public partial class ArtistsView : UserControl
{
    // The list's full width, and its width with only the pictures: 28 px margin + the row's 10 px, 44 px picture, 10 px,
    // the list's 4 px margin and the 1 px line.
    private const double FullWidth = 300;
    private const double CompactWidth = 110; // a little room past the highlight, whatever the display scaling
    private static readonly Duration Slide = new(TimeSpan.FromMilliseconds(180));

    private ArtistsViewModel? _viewModel;

    public ArtistsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelChanged;
            }

            _viewModel = DataContext as ArtistsViewModel;
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged += OnViewModelChanged;
            }

            ShowListWidth(animate: false);
        };
        Loaded += (_, _) => ShowListWidth(animate: false);
        ArtistList.ContextMenu = new ContextMenu(); // filled per right-click
        ArtistList.ContextMenuOpening += OnArtistMenuOpening;
        ArtistList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && ArtistList.SelectedItem is ArtistGroup artist)
            {
                SongClipboard.Copy(artist.Name);
                e.Handled = true;
            }
        };
    }

    private void OnArtistSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // A newly selected artist starts at the top of their page.
        DetailScroller.ScrollToTop();
        AlbumsRow.ScrollToLeftEnd();
        FeaturedRow.ScrollToLeftEnd();
        if (ArtistList.SelectedItem is { } item)
        {
            ArtistList.ScrollIntoView(item);
        }
    }

    // An album row: the wheel scrolls the page (the row would take it otherwise), Shift+wheel scrolls the row.
    private void OnAlbumRowWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        var row = (ScrollViewer)sender;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            row.ScrollToHorizontalOffset(row.HorizontalOffset - e.Delta);
        }
        else
        {
            DetailScroller.ScrollToVerticalOffset(DetailScroller.VerticalOffset - e.Delta);
        }
    }

    /// <summary>
    /// Clicking the artist that is already open narrows the list to the pictures (and closes an album opened from them,
    /// back to their page); it doesn't deselect them. Choosing another artist leaves the list as it is.
    /// </summary>
    private void OnArtistPressed(object sender, MouseButtonEventArgs e)
    {
        if (WindowHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { } row
            || DataContext is not ArtistsViewModel vm)
        {
            return;
        }

        if (!row.IsSelected)
        {
            return; // another artist: they open, and the list stays as it is
        }

        vm.CloseAlbum();
        e.Handled = true; // the list mustn't select it again
        vm.CompactList();
    }

    /// <summary>
    /// On the narrowed list: a click on another artist's picture opens that artist and the list stays narrow; a click on
    /// the open artist's picture opens the list again, and so does the search button (with the cursor in the search box).
    /// </summary>
    private void OnListPanelPressed(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is not { ShowCompactList: true } vm)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        var search = WindowHelpers.FindAncestor<Button>(source) == CompactSearchButton;
        if (!search && WindowHelpers.FindAncestor<ListBoxItem>(source) is not { IsSelected: true })
        {
            return; // another artist: the list selects them, and stays narrow
        }

        e.Handled = true; // the list mustn't take this click
        vm.CloseAlbum();
        vm.ExpandList();
        if (search)
        {
            Dispatcher.BeginInvoke(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            });
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ArtistsViewModel.ShowCompactList))
        {
            ShowListWidth(animate: IsLoaded);
        }
    }

    // The list slides to its width; the title, count, order chips and search box fade out while it's narrow.
    private void ShowListWidth(bool animate)
    {
        var compact = _viewModel?.ShowCompactList == true;
        var width = compact ? CompactWidth : FullWidth;
        var opacity = compact ? 0.0 : 1.0;
        if (animate)
        {
            ListPanel.BeginAnimation(WidthProperty, new DoubleAnimation(width, Slide) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            foreach (var part in new UIElement[] { ListTitle, ListCount, ListTools })
            {
                part.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, new Duration(TimeSpan.FromMilliseconds(compact ? 90 : 220))));
            }
        }
        else
        {
            ListPanel.BeginAnimation(WidthProperty, null);
            ListPanel.Width = width;
            foreach (var part in new UIElement[] { ListTitle, ListCount, ListTools })
            {
                part.BeginAnimation(OpacityProperty, null);
                part.Opacity = opacity;
            }
        }

        foreach (var part in new UIElement[] { ListTitle, ListCount, ListTools })
        {
            part.IsHitTestVisible = !compact;
        }

        // No scroll bar over the pictures while narrow (the wheel still scrolls).
        if (FindScroller(ArtistList) is { } scroller)
        {
            scroller.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        }

        if (compact && ArtistList.SelectedItem is { } item)
        {
            ArtistList.ScrollIntoView(item);
        }
    }

    private static ScrollViewer? FindScroller(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScroller(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Right-click an artist: play or queue their songs, add them to a playlist, pictures and covers.</summary>
    private void OnArtistMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (WindowHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not ArtistGroup artist
            || DataContext is not ArtistsViewModel vm
            || ArtistList.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }

        var label = $"\"{artist.Name}\"";
        menu.Items.Clear();
        menu.Items.Add(Menus.Item("Play", "", () => vm.PlayArtist(artist)));
        SongMenu.AddQueueAndPlaylistItems(menu.Items, vm.Actions, artist.Tracks, label);
        menu.Items.Add(new Separator());
        SongMenu.AddArtistPictureItems(menu.Items, vm.Actions, artist);
        menu.Items.Add(Menus.Item("Copy name", "\uE8C8", () => SongClipboard.Copy(artist.Name)));
        SongMenu.AddEditInfoItem(menu.Items, vm.Actions, artist.Tracks, label, "Edit info of all songs…");
    }

    /// <summary>Esc in the artist's search box clears it.</summary>
    private void OnArtistSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is ArtistsViewModel vm && vm.ArtistSearchText.Length > 0)
        {
            vm.ClearArtistSearch();
            e.Handled = true;
        }
    }

    /// <summary>The picture button on the artist page: the artist's own picture, a cover for all songs, saving.</summary>
    private void OnSetCoverClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is ArtistsViewModel { SelectedArtist: { } artist } vm)
        {
            Menus.OpenBelow((FrameworkElement)sender, items => SongMenu.AddArtistPictureItems(items, vm.Actions, artist));
        }
    }
}
