using System.Windows;
using System.Windows.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;

namespace Ambertune.App.Views;

public partial class SongPageView : UserControl
{
    public SongPageView()
    {
        InitializeComponent();

        // Another song's page starts at the top.
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SongPageViewModel old)
            {
                old.PropertyChanged -= OnSongChanged;
            }

            if (e.NewValue is SongPageViewModel page)
            {
                page.PropertyChanged += OnSongChanged;
            }
        };
    }

    private void OnSongChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SongPageViewModel.Song))
        {
            PageScroller.ScrollToTop();
            AlbumsScroller.ScrollToLeftEnd();
        }
    }

    // The albums row: the wheel scrolls the page (the row would take it otherwise), Shift+wheel scrolls the row.
    private void OnAlbumsWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift))
        {
            AlbumsScroller.ScrollToHorizontalOffset(AlbumsScroller.HorizontalOffset - e.Delta);
        }
        else
        {
            PageScroller.ScrollToVerticalOffset(PageScroller.VerticalOffset - e.Delta);
        }
    }

    /// <summary>The picture button: set this song's cover (a file, the clipboard), or save it.</summary>
    private void OnCoverClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is SongPageViewModel { Song: { } song } page)
        {
            Menus.OpenBelow((FrameworkElement)sender, items => SongMenu.AddCoverItems(items, page.Actions, [song], song));
        }
    }

    /// <summary>The pencil button: the song editor.</summary>
    private void OnEditInfoClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is SongPageViewModel { Song: { } song } page)
        {
            _ = page.Actions.Info.EditAsync([song]);
        }
    }

    /// <summary>The ⋯ button: the song's menu, as in a song list.</summary>
    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is SongPageViewModel { Song: { } song } page)
        {
            Menus.OpenBelow((FrameworkElement)sender, items =>
            {
                items.Add(Menus.Item(page.IsThisPlaying ? "Pause" : "Play", page.IsThisPlaying ? "" : "",
                    () => page.PlayCommand.Execute(null)));
                SongMenu.AddQueueAndPlaylistItems(items, page.Actions, [song]);
                SongMenu.AddSongGroups(items, page.Actions, [song], song);
            });
        }
    }
}
