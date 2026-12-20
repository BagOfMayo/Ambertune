using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;
using Ambertune.Core.Profiles;

namespace Ambertune.App.Views;

/// <summary>
/// The profiles to choose from, or a new one to make, before Ambertune opens. Closing it closes Ambertune. A tile's
/// menu (right-click, its ⋯ button or the menu key) renames it, gives it a picture or deletes it; F2 and Delete work
/// on the focused tile too.
/// </summary>
public partial class ProfilePickerWindow : Window
{
    private readonly ProfilePickerViewModel _viewModel;

    public ProfilePickerWindow(ProfilePickerViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.Done += (_, _) => DialogResult = true;
        viewModel.PageShown += (_, _) => FocusPage();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProfilePickerViewModel.NewFolder))
            {
                ShowFolderEnd();
            }
        };
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        Loaded += (_, _) => FocusPage();
    }

    /// <summary>Shows the profiles; returns the one chosen or made, or null when the window was closed.</summary>
    public static Profile? Choose(ProfilePickerViewModel viewModel)
    {
        var window = new ProfilePickerWindow(viewModel);
        return window.ShowDialog() == true ? viewModel.Chosen : null;
    }

    /// <summary>The button of a tile (null until it's shown).</summary>
    public Button? TileButton(object tile) =>
        TileList.ItemContainerGenerator.ContainerFromItem(tile) is ContentPresenter presenter && VisualTreeHelper.GetChildrenCount(presenter) > 0
            ? VisualTreeHelper.GetChild(presenter, 0) as Button
            : null;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !_viewModel.IsProfilesPage)
        {
            _viewModel.BackCommand.Execute(null);
            e.Handled = true;
        }
        else if (_viewModel.IsProfilesPage && e.OriginalSource is Button { DataContext: ProfileTile tile })
        {
            if (e.Key == Key.F2)
            {
                _viewModel.Rename(tile);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                _viewModel.Delete(tile);
                e.Handled = true;
            }
        }
    }

    // The keyboard starts on the profile opened last, in the name box, or on Choose folder.
    private void FocusPage() => Dispatcher.BeginInvoke(() =>
    {
        switch (_viewModel.Page)
        {
            case PickerPage.Profiles:
                var tile = (_viewModel.LastTile is { } last ? TileButton(last) : null) ?? _viewModel.Tiles.Select(TileButton).FirstOrDefault(b => b is not null);
                tile?.Focus();
                break;
            case PickerPage.NewName:
                NameBox.Focus();
                NameBox.SelectAll();
                break;
            default:
                ChooseFolderButton.Focus();
                break;
        }
    }, DispatcherPriority.Loaded);

    // A path longer than its box shows its end: the folder's own name, not the drive it's on.
    private void ShowFolderEnd() => Dispatcher.BeginInvoke(() =>
    {
        FolderBox.CaretIndex = FolderBox.Text.Length;
        FolderBox.ScrollToHorizontalOffset(double.MaxValue);
    }, DispatcherPriority.Loaded);

    private void OnTileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Button { DataContext: ProfileTile tile, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }

        FillMenu(menu.Items, tile);
    }

    private void OnTileMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProfileTile tile } anchor)
        {
            Menus.OpenBelow(anchor, items => FillMenu(items, tile));
        }

        e.Handled = true;
    }

    private void FillMenu(ItemCollection items, ProfileTile tile)
    {
        items.Clear();
        items.Add(Menus.Item("Open", "", () => _viewModel.OpenCommand.Execute(tile)));
        items.Add(new Separator());
        items.Add(Menus.Item("Rename…", "", () => _viewModel.Rename(tile)));
        items.Add(Menus.ProfilePictureSubmenu(
            new RelayCommand(() => _viewModel.ChangePicture(tile)),
            new RelayCommand(() => _viewModel.PastePicture(tile), _viewModel.Dialogs.ClipboardHasPicture),
            tile.Picture is not null ? new RelayCommand(() => _viewModel.RemovePicture(tile)) : null));

        items.Add(new Separator());
        items.Add(Menus.Item("Delete…", "", () => _viewModel.Delete(tile)));
    }
}
