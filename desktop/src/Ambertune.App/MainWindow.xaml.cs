using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ambertune.App.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.App.ViewModels;
using Ambertune.App.Views;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;
using Ambertune.Core.Settings;

namespace Ambertune.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly UndoActions _undo;
    private readonly AppSettings _settings;
    private readonly WindowsMediaControls _mediaControls;
    private readonly MiniPlayerSwitcher _miniPlayer;
    private readonly TrayIcon _tray;
    private bool _quitting; // Quit (not "close to the notification area")
    private readonly ProfileSwitch _profileSwitch;
    private readonly PlaylistFileActions _playlistFiles;

    public MainWindow(MainViewModel viewModel, AppSettings settings, WindowsMediaControls mediaControls, NavigationService navigation,
        UndoActions undo, PlaylistFileActions playlistFiles, GlobalHotkeys hotkeys, ProfileSwitch profileSwitch, ShortcutsViewModel shortcuts)
    {
        shortcuts.StartTour = () => StartTour();
        _profileSwitch = profileSwitch;
        _undo = undo;
        _playlistFiles = playlistFiles;
        _viewModel = viewModel;
        _settings = settings;
        _mediaControls = mediaControls;
        InitializeComponent();
        DataContext = viewModel;
        PlaylistList.ContextMenu = new ContextMenu(); // filled per right-click
        PlaylistsHeader.ContextMenu = new ContextMenu();
        PlaylistReorder.SetMove(PlaylistList, viewModel.MovePlaylist); // drag a playlist up or down the list
        PlaylistReorder.SetMove(TopPlaylistList, viewModel.MovePlaylist); // or left and right in the top bar
        ApplyNavigationPlace();
        NavigationPlace.Changed += OnNavigationPlaceChanged; // (let go when the window closes: a profile switch opens a new one)
        viewModel.NowPlaying.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerService.CurrentTrack))
            {
                Dispatcher.BeginInvoke(ShowBigCover);
            }
        };
        SongDrop.HookWindow(this, PageArea); // music files dropped anywhere join the library
        RestorePlacement();
        _miniPlayer = new MiniPlayerSwitcher(this, viewModel.NowPlaying, settings) { MainState = WindowState };
        _tray = new TrayIcon(_miniPlayer, viewModel.NowPlaying, settings, Quit);
        viewModel.SettingsApplied += (_, _) => _tray.Apply();
        if (Application.Current is { } app)
        {
            app.SessionEnding += (_, _) => _quitting = true; // Windows signs out or shuts down: Ambertune quits
        }
        navigation.MiniPlayerRequested += (_, _) => ShowMiniPlayer();
        HookQueuePanel(navigation);
        HookEqualizerPanel(viewModel.NowPlaying.Equalizer);
        SourceInitialized += (_, _) =>
        {
            Theme.ApplyTitleBar(this);
            mediaControls.Attach(this);
            TaskbarButtons.Attach(this, viewModel.NowPlaying);
            hotkeys.Attach(this); // global shortcuts: from any app, also while Ambertune is hidden behind the mini player
        };
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPage))
            {
                ShowBigCover(); // not over the song page
                ShowQueuePanel(); // not over the tool pages
            }

            if (e.PropertyName is nameof(MainViewModel.CurrentPage) or nameof(MainViewModel.SelectedPlaylist))
            {
                Dispatcher.BeginInvoke(RefreshAutomationTree, DispatcherPriority.Loaded);
            }
        };
    }

    // ----- The queue panel: slides in from the right (to the player bar's queue button); the page moves aside -----

    private NavigationService? _queueNavigation;

    private void HookQueuePanel(NavigationService navigation)
    {
        _queueNavigation = navigation;
        navigation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NavigationService.IsQueuePanelOpen))
            {
                ShowQueuePanel();
            }
        };
        QueuePanel.CloseRequested += (_, _) => navigation.IsQueuePanelOpen = false;
        QueuePanel.OpenPageRequested += (_, _) =>
        {
            // The panel hides on the Queue page (as on the tool pages) and comes back on the next page.
            if (!navigation.IsQueueOpen)
            {
                navigation.ToggleQueue();
            }
        };
        PageArea.SizeChanged += (_, _) =>
        {
            SizeQueuePanel();
            if (_queuePanelShown)
            {
                PageHost.BeginAnimation(MarginProperty, null);
                PageHost.Margin = new Thickness(0, 0, PageRoomFor(QueuePanel.Width), 0);
                EqualizerPanel.BeginAnimation(MarginProperty, null);
                EqualizerPanel.Margin = new Thickness(0, 0, QueuePanel.Width, 0);
            }
        };

        // It stays open whatever else is clicked (play, next, a like, another page); the queue button, its ✕ and Esc
        // (when nothing else wanted the key, a search box say) close it.
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && EqualizerPanel.IsOpen && !e.Handled)
            {
                EqualizerPanel.Cancel(); // the equalizer first (it's on top), without saving
                e.Handled = true;
            }

            if (e.Key == Key.Escape && _queuePanelShown && !e.Handled)
            {
                navigation.IsQueuePanelOpen = false;
                e.Handled = true;
            }
        };
    }

    /// <summary>The panel's width: from the queue button's left edge to the window's right edge (at least 340 px).</summary>
    internal double QueuePanelWidth()
    {
        if (PageArea.ActualWidth <= 0 || !PlayerBar.QueueButton.IsVisible)
        {
            return 360;
        }

        var left = PlayerBar.QueueButton.TranslatePoint(new Point(0, 0), PageArea).X;
        return Math.Clamp(PageArea.ActualWidth - left, Math.Min(340, PageArea.ActualWidth), PageArea.ActualWidth);
    }

    private void SizeQueuePanel() => QueuePanel.Width = QueuePanelWidth();

    private bool _queuePanelShown;

    /// <summary>The pages the queue panel stays out of (it shows again once another page opens, if it's still open).</summary>
    private bool PageTakesQueuePanel => _viewModel.CurrentPage?.Page is not (QueueViewModel or ShortcutsViewModel or ConvertViewModel or DuplicatesViewModel or TidyUpViewModel or HiddenSongsViewModel);

    /// <summary>Slides the queue panel in or out as it's open and the page takes it.</summary>
    private void ShowQueuePanel()
    {
        var show = _queueNavigation?.IsQueuePanelOpen == true && PageTakesQueuePanel;
        if (show != _queuePanelShown)
        {
            _queuePanelShown = show;
            SlideQueuePanel(show);
        }
    }

    /// <summary>The page moves aside for the queue panel only if it keeps at least this width beside it.</summary>
    private const double MinPageWidth = 560;

    /// <summary>
    /// How far the page moves aside for a queue panel <paramref name="panelWidth"/> wide: all the way while the page
    /// keeps <see cref="MinPageWidth"/>; otherwise not at all, and the panel lies over the page's right part. (Moving it
    /// part way squeezed the page: song lists trimmed titles and albums with "…" and left empty gaps.)
    /// </summary>
    private double PageRoomFor(double panelWidth) => PageArea.ActualWidth - panelWidth >= MinPageWidth ? panelWidth : 0;

    // The equalizer as a panel: shown for what EqualizerActions asks, slid away when it closes (saved or not).
    private void HookEqualizerPanel(EqualizerActions actions)
    {
        actions.PanelRequested += (_, request) =>
        {
            EqualizerPanel.Open(request);
            SlideEqualizerPanel(true);
        };
        actions.PanelCloseRequested += (_, _) => EqualizerPanel.Cancel();
        EqualizerPanel.Finished += (_, _) =>
        {
            if (!EqualizerPanel.IsOpen)
            {
                SlideEqualizerPanel(false);
            }
        };
    }

    private void SlideEqualizerPanel(bool open)
    {
        var slide = (TranslateTransform)EqualizerPanel.RenderTransform;
        EqualizerPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var height = Math.Max(EqualizerPanel.ActualHeight, EqualizerPanel.DesiredSize.Height) + 30; // past the bottom, shadow and all
        var animation = new System.Windows.Media.Animation.DoubleAnimation
        {
            To = open ? 0 : height,
            Duration = TimeSpan.FromMilliseconds(open ? 220 : 170),
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = open ? System.Windows.Media.Animation.EasingMode.EaseOut : System.Windows.Media.Animation.EasingMode.EaseIn,
            },
        };
        if (open)
        {
            if (EqualizerPanel.Visibility != Visibility.Visible)
            {
                slide.BeginAnimation(TranslateTransform.YProperty, null);
                slide.Y = height; // starts below the bottom edge
            }

            EqualizerPanel.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke(() => EqualizerPanel.FocusFirst(), DispatcherPriority.Loaded);
            Dispatcher.BeginInvoke(RefreshAutomationTree, DispatcherPriority.Loaded);
        }
        else
        {
            animation.Completed += (_, _) =>
            {
                if (!EqualizerPanel.IsOpen)
                {
                    EqualizerPanel.Visibility = Visibility.Collapsed;
                }
            };
        }

        slide.BeginAnimation(TranslateTransform.YProperty, animation);
    }

    private void SlideQueuePanel(bool open)
    {
        SizeQueuePanel();
        var slide = (TranslateTransform)QueuePanel.RenderTransform;
        var width = QueuePanel.Width;

        // The page moves aside for it (so nothing of the page is hidden behind it, while the window is wide enough), at
        // the same pace; the equalizer panel moves to its left.
        System.Windows.Media.Animation.ThicknessAnimation MarginTo(double right) => new()
        {
            To = new Thickness(0, 0, right, 0),
            Duration = TimeSpan.FromMilliseconds(open ? 220 : 170),
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = open ? System.Windows.Media.Animation.EasingMode.EaseOut : System.Windows.Media.Animation.EasingMode.EaseIn,
            },
        };
        PageHost.BeginAnimation(MarginProperty, MarginTo(open ? PageRoomFor(width) : 0));
        EqualizerPanel.BeginAnimation(MarginProperty, MarginTo(open ? width : 0));
        var animation = new System.Windows.Media.Animation.DoubleAnimation
        {
            To = open ? 0 : width,
            Duration = TimeSpan.FromMilliseconds(open ? 220 : 170),
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = open ? System.Windows.Media.Animation.EasingMode.EaseOut : System.Windows.Media.Animation.EasingMode.EaseIn,
            },
        };
        if (open)
        {
            if (QueuePanel.Visibility != Visibility.Visible)
            {
                slide.BeginAnimation(TranslateTransform.XProperty, null);
                slide.X = width; // starts off the right edge
            }

            QueuePanel.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke(RefreshAutomationTree, DispatcherPriority.Loaded);
        }
        else
        {
            animation.Completed += (_, _) =>
            {
                if (_queueNavigation?.IsQueuePanelOpen != true)
                {
                    QueuePanel.Visibility = Visibility.Collapsed;
                }
            };
        }

        slide.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    // ---- The navigation in the side panel or at the top, and the big cover (Settings › Appearance › Navigation).

    /// <summary>The side panel's width.</summary>
    public const double SidebarWidth = 200;

    private double _tabNamesWidth; // how wide the top bar must be for the tabs' names (known once they didn't fit)

    // Room kept for the playlists (Playlists button, + and a playlist or two) before the tabs drop their names.
    private const double TopPlaylistsMinWidth = 260;

    private void ApplyNavigationPlace()
    {
        var top = NavigationPlace.IsOnTop;
        SidebarColumn.Width = new GridLength(top ? 0 : SidebarWidth);
        var side = top ? Visibility.Collapsed : Visibility.Visible;
        SidebarBackground.Visibility = side;
        SidebarPanel.Visibility = side;
        SidebarFooter.Visibility = side;
        TopBar.Visibility = top ? Visibility.Visible : Visibility.Collapsed;
        ShowBigCover();
        Dispatcher.BeginInvoke(FitTopBar, DispatcherPriority.Loaded);
    }

    /// <summary>The big cover's column: 420 px of cover (and margins) while it's on, a song is loaded, its song page isn't showing and the tab is ticked in Settings.</summary>
    public const double BigCoverWidth = 461;

    private void ShowBigCover()
    {
        var show = NavigationPlace.ShowsBigCover && _viewModel.NowPlaying.Player.CurrentTrack is not null
                   && (_viewModel.CurrentPage?.Page is not SongPageViewModel || NavigationPlace.BigCoverOnSongPage) // the song page has its own cover
                   && NavigationPlace.BigCoverOn(_viewModel.CurrentPage?.Page); // and on the tabs ticked in Settings
        BigCoverColumn.Width = new GridLength(show ? BigCoverWidth : 0);
        LeftCoverColumn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTopBarSizeChanged(object sender, SizeChangedEventArgs e) => FitTopBar();

    // The tabs show their names while they fit, else icons only (their names as tooltips).
    private void FitTopBar()
    {
        if (!NavigationPlace.IsOnTop || TopBar.ActualWidth <= 0)
        {
            return;
        }

        var room = TopBar.ActualWidth - 24 - TopBarRight.ActualWidth - 10 - TopPlaylistsMinWidth;
        if (TopNavList.Tag is not "Icons")
        {
            TopBarLeft.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (TopBarLeft.DesiredSize.Width > room)
            {
                _tabNamesWidth = TopBarLeft.DesiredSize.Width;
                TopNavList.Tag = "Icons";
            }
        }
        else if (room >= _tabNamesWidth)
        {
            TopNavList.Tag = null;
        }
    }

    // The top bar's playlists scroll sideways with the mouse wheel when they don't all fit.
    private void OnTopPlaylistsWheel(object sender, MouseWheelEventArgs e)
    {
        var scroller = (ScrollViewer)sender;
        if (scroller.ScrollableWidth > 0)
        {
            scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta / 2.0);
            e.Handled = true;
        }
    }

    /// <summary>Clicking the tab that is already open takes you back to its main view (album grid, artist page).</summary>
    private void OnLibraryItemPressed(object sender, MouseButtonEventArgs e)
    {
        // Preview: runs before the click selects anything, so IsSelected still tells whether it was open already.
        if (WindowHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { IsSelected: true, DataContext: NavItem item })
        {
            if (_viewModel.ReturnToStart(item))
            {
                // Once the page shows its whole list again (the search cleared): at the very top.
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    // The open tab's page (every page is kept in PageHost; only the open one shows).
                    if (PageHost.ItemContainerGenerator.ContainerFromItem(item) is not DependencyObject page)
                    {
                        return;
                    }

                    foreach (var viewer in Descendants<ScrollViewer>(page))
                    {
                        viewer.ScrollToTop();
                    }
                });
            }
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                yield return found;
            }

            foreach (var deeper in Descendants<T>(child))
            {
                yield return deeper;
            }
        }
    }

    /// <summary>Right-click on a playlist (in the side panel or the top bar): play, queue, like, cover, rename, delete.</summary>
    private void OnPlaylistContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (WindowHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not Playlist playlist
            || ((FrameworkElement)sender).ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }

        var page = _viewModel.PlaylistPage;
        var label = $"\"{playlist.Name}\"";
        menu.Items.Clear();
        menu.Items.Add(Menus.Item("Play", "", () => page.PlayPlaylist(playlist, shuffle: false)));
        menu.Items.Add(Menus.Item("Shuffle", "", () => page.PlayPlaylist(playlist, shuffle: true)));
        if (playlist.PlayableTracks is { Count: > 0 } tracks)
        {
            SongMenu.AddQueueItems(menu.Items, page.Actions, tracks, label);
        }

        menu.Items.Add(new Separator());
        SongMenu.AddPlaylistCoverItems(menu.Items, page.Actions, playlist);
        SongMenu.AddPlaylistLikeItem(menu.Items, page.Actions, playlist);
        menu.Items.Add(new Separator());
        if (playlist.IsSmart)
        {
            menu.Items.Add(Menus.Item("Edit rules…", "", () => page.Actions.EditSmartPlaylist(playlist)));
        }

        menu.Items.Add(Menus.Item("Rename…", "", () => page.RenamePlaylist(playlist)));
        menu.Items.Add(Menus.Item("Delete…", "", () => page.DeletePlaylist(playlist)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Menus.Item("Export as .m3u file…", "", () => _playlistFiles.Export(playlist)));
    }

    /// <summary>Right-click on PLAYLISTS (or the top bar's Playlists button): a new playlist, playlists from .m3u files, and putting them in name order.</summary>
    private void OnPlaylistsHeaderMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (((FrameworkElement)sender).ContextMenu is not { } menu)
        {
            return;
        }

        menu.Items.Clear();
        menu.Items.Add(Menus.Item("New playlist…", "", () => _viewModel.NewPlaylistCommand.Execute(null)));
        menu.Items.Add(Menus.Item("New smart playlist…", "", () => _viewModel.NewSmartPlaylistCommand.Execute(null)));
        menu.Items.Add(Menus.Item("Import playlists from .m3u files…", "", () => _ = _playlistFiles.ImportAsync()));
        menu.Items.Add(new Separator());
        var sort = Menus.Item("Sort playlists A–Z", "", _viewModel.SortPlaylistsByName);
        sort.IsEnabled = !_viewModel.PlaylistsInNameOrder; // they're in name order until one is dragged elsewhere
        menu.Items.Add(sort);
    }

    private void OnPlaylistListKeyDown(object sender, KeyEventArgs e)
    {
        if (PlaylistList.SelectedItem is not Playlist playlist)
        {
            return;
        }

        // Alt+Up/Down moves the playlist up or down the list (Alt makes it a "system" key).
        if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.System && e.SystemKey is Key.Up or Key.Down)
        {
            var index = PlaylistList.Items.IndexOf(playlist) + (e.SystemKey == Key.Up ? -1 : 1);
            if (index >= 0 && index < PlaylistList.Items.Count && _viewModel.MovePlaylist(playlist, index))
            {
                PlaylistList.ScrollIntoView(playlist);
                (PlaylistList.ItemContainerGenerator.ContainerFromItem(playlist) as ListBoxItem)?.Focus();
            }

            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        if (e.Key == Key.F2)
        {
            _viewModel.PlaylistPage.RenamePlaylist(playlist);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            _viewModel.PlaylistPage.DeletePlaylist(playlist);
            e.Handled = true;
        }
    }

    /// <summary>
    /// WPF caches its UI Automation tree, and switching pages only changes visibility, so without this screen readers
    /// (and automated UI tests) would keep seeing the previous page.
    /// </summary>
    private void RefreshAutomationTree()
    {
        AutomationTree.Reset(this, depth: 1);
        AutomationTree.Reset(PageHost, depth: 2);
    }

    private void ShowMiniPlayer()
    {
        _miniPlayer.ShowMini();
    }

    /// <summary>Ambertune was started again: this one comes to the front instead, as the full window (not minimized).</summary>
    public void BringToFront()
    {
        if (_tray.IsHidden)
        {
            _tray.ShowAmbertune();
            _miniPlayer.ShowMain();
            return;
        }

        _miniPlayer.ShowMain();
    }

    /// <summary>The short tour, the first time Ambertune opens (for each profile).</summary>
    public void StartTourIfNew()
    {
        if (!_settings.TourSeen)
        {
            Dispatcher.BeginInvoke(StartTour, DispatcherPriority.ContextIdle); // once the window has drawn
        }
    }

    /// <summary>Starts the short tour (first start, or "Take the tour again" on the Keyboard shortcuts page).</summary>
    public void StartTour()
    {
        if (Tour.IsOpen || !IsVisible)
        {
            return;
        }

        _settings.TourSeen = true;
        Tour.Closed -= OnTourClosed;
        Tour.Closed += OnTourClosed;
        Tour.Start(TourSteps());
    }

    private void OnTourClosed(object? sender, EventArgs e) => Keyboard.Focus(this);

    // The steps, pointing at whichever of the side panel or the top bar is showing.
    private List<TourStep> TourSteps()
    {
        FrameworkElement? Showing(params FrameworkElement?[] parts) => parts.FirstOrDefault(p => p is { IsVisible: true, ActualWidth: > 0 });
        var playlists = TopBar.IsVisible
            ? "Your playlists. Press + to make a new playlist, or a smart playlist that fills itself; the playlists button to its left shows them all. Drag songs onto a playlist to add them."
            : "Your playlists. Press + next to PLAYLISTS to make a new playlist, or a smart playlist that fills itself; PLAYLISTS shows them all. Drag songs onto a playlist to add them.";
        return
        [
            new("Welcome to Ambertune",
                "Your music, from your own folder: Ambertune keeps an eye on it, so songs you add there show up by themselves. A quick look around takes under a minute."),
            new("Your library",
                "Songs, Artists, Albums, Genres, Years, your Liked songs, Stats and the Queue. Every list can be searched and sorted.",
                () => Showing(TopNavList, SidebarLibraryList)),
            new("Playlists",
                playlists,
                () => Showing(TopPlaylists, PlaylistList)),
            new("Playing songs",
                "Double-click a song to play it. Right-click songs for the rest: play next, add to a playlist, song info, lyrics, hide. Ctrl or Shift + click picks several.",
                () => Showing(PageArea),
                () => _viewModel.SelectedNavItem = _viewModel.NavItems[0]), // the Songs page, with every song
            new("The player",
                "What's playing, with its time bar. Shuffle, previous, play, next and repeat; on the right the queue, equalizer, sleep timer, lyrics, mini player and volume.",
                () => Showing(PlayerBar)),
            new("Tools",
                "Video to MP3 turns videos you have into songs, Find duplicates finds songs you have twice, and Tidy up fixes names, missing covers and folders.",
                () => Showing(TopToolList, SidebarTools)),
            new("Make it yours",
                "Settings: the theme and its colour, where the navigation goes, crossfade, the notification area, Discord and more. F1 lists every keyboard shortcut; this tour is there too, to take again.",
                () => Showing(TopSettingsButton, SidebarSettingsButton)),
        ];
    }

    /// <summary>The notification area icon (tests).</summary>
    public TrayIcon Tray => _tray;

    /// <summary>Quits Ambertune (the notification area menu's Quit): the window closes even with "close to the notification area".</summary>
    public void Quit()
    {
        _quitting = true;
        if (_tray.IsHidden)
        {
            _tray.ShowAmbertune(); // a question ("Stop and quit?") needs the window
        }

        Close();
        if (IsVisible)
        {
            _quitting = false; // it stayed open (the question was answered No)
        }
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        _miniPlayer.MainState = WindowState;
    }

    private void OnNavigationPlaceChanged(object? sender, EventArgs e) => ApplyNavigationPlace();

    protected override void OnClosed(EventArgs e)
    {
        NavigationPlace.Changed -= OnNavigationPlaceChanged;
        _tray.Dispose();
        _miniPlayer.Close();
        base.OnClosed(e);
    }

    /// <summary>Keyboard shortcuts: Space, media keys, Ctrl+Left/Right, Ctrl+F, Ctrl+M, Ctrl+L, Ctrl+Z, F1 (the list is on the shortcuts page).</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Tour.IsOpen)
        {
            return; // the tour has the keys (Esc, Enter, arrows) while it shows
        }

        if (e.Handled)
        {
            return;
        }

        var typing = Keyboard.FocusedElement is TextBoxBase;
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        var player = _viewModel.NowPlaying;
        // With Windows' media controls connected, the media keys reach Ambertune through them (also from the background);
        // handling them here as well would press them twice.
        var mediaKeys = !_mediaControls.IsActive;
        ICommand? command = e.Key switch
        {
            Key.MediaPlayPause when mediaKeys => player.PlayPauseCommand,
            Key.MediaNextTrack when mediaKeys => player.NextCommand,
            Key.MediaPreviousTrack when mediaKeys => player.PreviousCommand,
            Key.Space when !typing => player.PlayPauseCommand,
            Key.Right when ctrl && !typing => player.NextCommand,
            Key.Left when ctrl && !typing => player.PreviousCommand,
            _ => null,
        };

        if (command is not null)
        {
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.M && ctrl && !typing)
        {
            ShowMiniPlayer();
            e.Handled = true;
        }
        else if (e.Key == Key.L && ctrl && !typing)
        {
            player.ToggleLyricsCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Z && ctrl && !typing)
        {
            _ = _undo.UndoAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            _viewModel.ToggleShortcutsCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F && ctrl)
        {
            if (FindVisibleSearchBox(PageHost) is { } box)
            {
                box.Focus();
                box.SelectAll();
            }

            e.Handled = true;
        }
    }

    /// <summary>The search box of whichever page is currently visible.</summary>
    private static TextBox? FindVisibleSearchBox(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { IsVisible: false })
            {
                continue;
            }

            if (child is TextBox { Name: "SearchBox" } box)
            {
                return box;
            }

            if (FindVisibleSearchBox(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // The open profile's menu (bottom left): a click opens it above the button, a right-click or the menu key where
    // menus open. Nothing with one folder for everything (tests), where there's no profile.
    private void OnProfileButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProfileMenuViewModel { HasProfile: true } profile } anchor)
        {
            if (anchor.Tag is "Below")
            {
                Menus.OpenBelow(anchor, items => FillProfileMenu(items, profile)); // the top bar's
            }
            else
            {
                Menus.OpenAbove(anchor, items => FillProfileMenu(items, profile));
            }
        }
    }

    private void OnProfileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProfileMenuViewModel { HasProfile: true } profile, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }

        FillProfileMenu(menu.Items, profile);
    }

    private static void FillProfileMenu(ItemCollection items, ProfileMenuViewModel profile)
    {
        items.Clear();
        items.Add(Menus.Item("Switch profile…", "", profile.SwitchCommand, null));
        items.Add(new Separator());
        items.Add(Menus.Item("Rename profile…", "", profile.RenameCommand, null));
        items.Add(Menus.ProfilePictureSubmenu(
            profile.ChangePictureCommand, profile.PastePictureCommand, profile.HasPicture ? profile.RemovePictureCommand : null));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!IsLoaded)
        {
            return; // startup failed: there's no placement to remember (and its NaN values can't be saved)
        }

        // "Close to the notification area": the window hides there and the music plays on (Quit, a profile switch or
        // Windows shutting down still close it).
        if (!_quitting && _tray.HidesOnClose && !_profileSwitch.IsRequested)
        {
            e.Cancel = true;
            _tray.HideToTray();
            return;
        }

        if (_viewModel.HasActiveImports)
        {
            if (!DialogWindow.Confirm(this, "Stop and quit?",
                    "A video is still being converted or downloaded. If you quit now, it stops and nothing is saved for it.", "Quit"))
            {
                e.Cancel = true;
                return;
            }

            _viewModel.CancelImports();
        }

        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.Window = new WindowPlacement
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            IsMaximized = WindowState == WindowState.Maximized,
        };
    }

    private void RestorePlacement()
    {
        if (_settings.Window is not { } placement || placement.Width < MinWidth || placement.Height < MinHeight)
        {
            return;
        }

        // Only restore if the title bar would be on a connected screen.
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!screen.Contains(new Point(placement.Left + 80, placement.Top + 16)))
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = placement.Left;
        Top = placement.Top;
        Width = placement.Width;
        Height = placement.Height;
        if (placement.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }
}
