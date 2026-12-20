using System.Windows;
using System.Windows.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;

namespace Ambertune.App.Views;

public partial class AlbumDetailView : UserControl
{
    public AlbumDetailView()
    {
        InitializeComponent();
    }

    private void OnCopyArtist(object sender, RoutedEventArgs e)
    {
        if (DataContext is AlbumDetailViewModel { Album: { } album })
        {
            SongClipboard.Copy(album.Artist);
        }
    }

    /// <summary>The pencil button: edit the info (album name, artist, year...) of every song on the album.</summary>
    private void OnEditInfoClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is AlbumDetailViewModel { Album: { } album } vm)
        {
            _ = vm.Actions.Info.EditAsync(album.Tracks, $"\"{album.Title}\"");
        }
    }

    /// <summary>The picture button: the album's own cover, one cover for all its songs, or saving the cover.</summary>
    private void OnSetCoverClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is AlbumDetailViewModel { Album: { } album } vm)
        {
            Menus.OpenBelow((FrameworkElement)sender, items => SongMenu.AddAlbumCoverItems(items, vm.Actions, album));
        }
    }
}
