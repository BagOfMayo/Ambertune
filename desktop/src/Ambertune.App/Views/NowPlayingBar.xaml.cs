using System.Windows;
using System.Windows.Controls;

namespace Ambertune.App.Views;

public partial class NowPlayingBar : UserControl
{
    public NowPlayingBar()
    {
        InitializeComponent();
    }

    /// <summary>The sleep timer's choices: a length, the end of this song, or off.</summary>
    private void OnSleepTimerClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ViewModels.NowPlayingViewModel vm)
        {
            return;
        }

        Infrastructure.Menus.OpenBelow(SleepButton, items =>
        {
            var timer = vm.SleepTimer;
            if (timer.IsActive)
            {
                var status = new MenuItem { Header = Infrastructure.Menus.Escape(vm.SleepToolTip.Replace("Sleep timer: the", "The")), IsEnabled = false };
                items.Add(status);
                items.Add(Infrastructure.Menus.Item("Turn off the sleep timer", "\uE711", vm.CancelSleepTimer));
                items.Add(new Separator());
            }

            foreach (var minutes in new[] { 15, 30, 45, 60, 90, 120 })
            {
                var length = TimeSpan.FromMinutes(minutes);
                items.Add(Infrastructure.Menus.Item($"Pause in {ViewModels.NowPlayingViewModel.DescribeLength(length)}", "", () => vm.StartSleepTimer(length)));
            }

            var endOfSong = Infrastructure.Menus.Item("Pause at the end of this song", "", vm.SleepAtEndOfSong);
            endOfSong.IsEnabled = vm.Player.HasTrack;
            items.Add(endOfSong);
            items.Add(new Separator());
            items.Add(Infrastructure.Menus.Item("Set a time\u2026", "\uE916", () =>
            {
                if (SleepTimerWindow.Ask(Window.GetWindow(this)) is { } length)
                {
                    vm.StartSleepTimer(length);
                }
            }));
        });
    }

    /// <summary>Right-click the mini player button: what the mini player shows, and how see-through it is.</summary>
    private void OnMiniMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is not ViewModels.NowPlayingViewModel vm || ((FrameworkElement)sender).ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }

        menu.Items.Clear();
        Infrastructure.MiniPlayerMenu.Fill(menu.Items, vm.MiniOptions, "Open the mini player", "", () => vm.ShowMiniPlayerCommand.Execute(null));
    }

    /// <summary>
    /// Right-click the playing song's title or artist: the same menu as a song in a list, without Play and the queue
    /// items (it's the song playing).
    /// </summary>
    private void OnSongMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        if (DataContext is not ViewModels.NowPlayingViewModel { Player.CurrentTrack: { } track } vm
            || ((FrameworkElement)sender).ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }

        menu.Items.Clear();
        Infrastructure.SongMenu.AddPlaylistItems(menu.Items, vm.Actions, [track]);
        Infrastructure.SongMenu.AddSongGroups(menu.Items, vm.Actions, [track], track);
    }
}
