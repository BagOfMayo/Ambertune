using System.Windows;
using Ambertune.App.ViewModels;
using Ambertune.App.Views;
using Ambertune.Core.Settings;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Switches between the main window and the mini player: one of them is showing at a time. The mini player remembers
/// where it was put; the main window comes back the way it was (normal or maximized).
/// </summary>
internal sealed class MiniPlayerSwitcher(Window main, NowPlayingViewModel nowPlaying, AppSettings settings)
{
    private MiniPlayerWindow? _mini;
    private WindowState _mainState = WindowState.Normal;

    public bool IsMiniShown => _mini?.IsVisible == true;

    /// <summary>The main window's last state other than minimized (to bring it back that way).</summary>
    public WindowState MainState
    {
        set
        {
            if (value != WindowState.Minimized)
            {
                _mainState = value;
            }
        }
    }

    public void ShowMini()
    {
        if (IsMiniShown)
        {
            return;
        }

        if (_mini is null)
        {
            _mini = new MiniPlayerWindow(nowPlaying);
            _mini.ExpandRequested += (_, _) => ShowMain();
            _mini.CloseRequested += (_, _) =>
            {
                ShowMain();
                main.Close(); // asks first if a conversion is still running
            };
            TaskbarButtons.Attach(_mini, nowPlaying);
            Place(_mini);
        }

        main.Hide();
        _mini.Show();
        _mini.Activate();
    }

    public void ShowMain()
    {
        if (_mini is { IsVisible: true } mini)
        {
            Remember(mini);
            mini.Hide();
        }

        main.Show();
        if (main.WindowState == WindowState.Minimized)
        {
            main.WindowState = _mainState;
        }

        main.Activate();
    }

    /// <summary>Hides both (Ambertune goes on in the notification area).</summary>
    public void HideAll()
    {
        if (_mini is { IsVisible: true } mini)
        {
            Remember(mini);
            mini.Hide();
        }

        main.Hide();
    }

    public void Toggle()
    {
        if (IsMiniShown)
        {
            ShowMain();
        }
        else
        {
            ShowMini();
        }
    }

    /// <summary>Ambertune is closing.</summary>
    public void Close()
    {
        if (_mini is { } mini)
        {
            if (mini.IsVisible)
            {
                Remember(mini);
            }

            mini.AllowClose = true;
            mini.Close();
            _mini = null;
        }
    }

    private void Remember(Window mini) =>
        settings.MiniPlayerPlacement = new WindowPlacement { Left = mini.Left, Top = mini.Top, Width = mini.ActualWidth, Height = mini.ActualHeight };

    // Where it was last, if that's still on a screen; otherwise the bottom right corner of the main screen. (Its size
    // follows what it shows, so it's measured first.)
    private void Place(MiniPlayerWindow mini)
    {
        var size = mini.MeasureSize();
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (settings.MiniPlayerPlacement is { } placement
            && screen.Contains(new Point(placement.Left + 40, placement.Top + 20))
            && screen.Contains(new Point(placement.Left + size.Width - 40, placement.Top + size.Height - 20)))
        {
            mini.Left = placement.Left;
            mini.Top = placement.Top;
            return;
        }

        var work = SystemParameters.WorkArea;
        mini.Left = work.Right - size.Width - 24;
        mini.Top = work.Bottom - size.Height - 24;
    }
}
