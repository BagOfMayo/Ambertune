using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;
using Ambertune.App.ViewModels;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;
using Ambertune.Core.Settings;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Ambertune's icon in the notification area: its tooltip names the playing song; a click brings Ambertune back; its
/// menu has the playback controls and Quit. With "close to the notification area", closing the window (or the mini
/// player) hides Ambertune there and the music plays on.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    /// <summary>Makes the Windows side (tests put in a fake).</summary>
    public static Func<INotifyIconHost> HostFactory { get; set; } = () => new NotifyIcon();

    private readonly MiniPlayerSwitcher _windows;
    private readonly NowPlayingViewModel _nowPlaying;
    private readonly AppSettings _settings;
    private readonly Action _quit;
    private readonly INotifyIconHost _host;
    private bool _hiddenFromMini; // hidden to the tray from the mini player: it comes back as the mini player

    internal TrayIcon(MiniPlayerSwitcher windows, NowPlayingViewModel nowPlaying, AppSettings settings, Action quit)
    {
        _windows = windows;
        _nowPlaying = nowPlaying;
        _settings = settings;
        _quit = quit;
        _host = HostFactory();
        _host.Clicked += (_, _) => ShowAmbertune();
        _host.MenuRequested += (_, _) => OpenMenu();
        nowPlaying.Player.PropertyChanged += OnPlayerChanged;
        Apply();
    }

    /// <summary>The icon is showing.</summary>
    public bool IsShown => _host.IsShown;

    /// <summary>Ambertune is hidden in the notification area (no window showing).</summary>
    public bool IsHidden { get; private set; }

    /// <summary>The menu last opened from the icon (for tests).</summary>
    public ContextMenu? LastMenu { get; private set; }

    /// <summary>Closing the window should hide Ambertune in the notification area instead of quitting.</summary>
    public bool HidesOnClose => _settings.CloseToTray && _host.IsShown;

    /// <summary>The settings changed: the icon shows or goes.</summary>
    public void Apply()
    {
        if (_settings.ShowTrayIcon || _settings.CloseToTray)
        {
            _host.Show(Tooltip(_nowPlaying.Player.CurrentTrack, _nowPlaying.Player.IsPlaying));
        }
        else if (!IsHidden)
        {
            _host.Hide();
        }
    }

    /// <summary>The tooltip: the song and artist (and "Paused"), or just Ambertune.</summary>
    public static string Tooltip(Track? track, bool playing)
    {
        if (track is null)
        {
            return "Ambertune";
        }

        var line = $"{track.Title} – {track.Artist}";
        return playing ? line : line + "\nPaused";
    }

    /// <summary>Hides the window (or the mini player) in the notification area; the music plays on.</summary>
    public void HideToTray()
    {
        _hiddenFromMini = _windows.IsMiniShown;
        _windows.HideAll();
        IsHidden = true;
        if (!_settings.TrayHintShown)
        {
            _settings.TrayHintShown = true;
            _host.ShowMessage("Ambertune is still here",
                "It goes on playing in the notification area. Click the icon to open it, or right-click it to quit.");
        }
    }

    /// <summary>Brings Ambertune back: as the mini player if it was hidden from there, otherwise the main window.</summary>
    public void ShowAmbertune()
    {
        var mini = IsHidden && _hiddenFromMini;
        IsHidden = false;
        if (mini)
        {
            _windows.ShowMini();
        }
        else
        {
            _windows.ShowMain();
        }

        if (!_settings.ShowTrayIcon && !_settings.CloseToTray)
        {
            _host.Hide();
        }
    }

    /// <summary>The icon's menu: the song, the controls, Show and Quit.</summary>
    public ContextMenu BuildMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        var items = menu.Items;
        var player = _nowPlaying.Player;
        if (player.CurrentTrack is { } track)
        {
            // The song, with its artist on a line below (so the menu stays narrow).
            var song = new StackPanel { MaxWidth = 180 };
            song.Children.Add(new TextBlock { Text = track.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            song.Children.Add(new TextBlock { Text = track.Artist, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            items.Add(new MenuItem { Header = song, IsEnabled = false, Icon = Menus.Icon(""), ToolTip = $"{track.Title} – {track.Artist}" });
            items.Add(new Separator());
        }

        items.Add(Menus.Item(player.IsPlaying ? "Pause" : "Play", player.IsPlaying ? "" : "", _nowPlaying.PlayPauseCommand, null));
        items.Add(Menus.Item("Previous", "", _nowPlaying.PreviousCommand, null));
        items.Add(Menus.Item("Next", "", _nowPlaying.NextCommand, null));
        items.Add(new Separator());
        items.Add(Menus.Item("Show Ambertune", "", ShowAmbertune));
        items.Add(Menus.Item("Quit Ambertune", "", () => _quit()));
        return menu;
    }

    private void OpenMenu()
    {
        var menu = BuildMenu();
        LastMenu = menu;
        _host.TakeFocus(); // so the menu closes when clicked away from
        menu.IsOpen = true;
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.CurrentTrack) or nameof(PlayerService.State) or nameof(PlayerService.IsPlaying))
        {
            Application.Current?.Dispatcher.BeginInvoke(() => _host.SetTooltip(Tooltip(_nowPlaying.Player.CurrentTrack, _nowPlaying.Player.IsPlaying)));
        }
    }

    public void Dispose()
    {
        _nowPlaying.Player.PropertyChanged -= OnPlayerChanged;
        _host.Dispose();
    }
}
