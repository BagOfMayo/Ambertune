using System.ComponentModel;
using System.Windows;
using Ambertune.App.Services;
using Ambertune.Core.Pairing;

namespace Ambertune.App.Views;

/// <summary>
/// A send between a paired phone and this PC, while it goes on (the phone starts it): how far it got, Cancel, and
/// what came over at the end.
/// </summary>
public partial class PhoneTransferWindow : Window
{
    private readonly PhoneLink _link;
    private bool _running = true;

    public PhoneTransferWindow(Window? owner, PhoneLink link)
    {
        InitializeComponent();
        if (owner is { IsVisible: true })
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _link = link;
    }

    public bool IsRunning => _running;

    public void ShowStatus(TransferStatus status)
    {
        _running = true;
        ActionButton.Content = "Cancel";
        ResultText.Visibility = Visibility.Collapsed;
        TitleText.Text = status.Direction == TransferDirection.FromPhone
            ? $"Getting songs from {status.Phone.Name}"
            : $"Sending songs to {status.Phone.Name}";
        if (status.Finishing)
        {
            Bar.IsIndeterminate = status.FinishingShare is null;
            Bar.Value = status.FinishingShare ?? 0;
            CountText.Text = status.Direction == TransferDirection.FromPhone
                ? status.FinishingShare is { } share ? $"Putting the songs into your music folder… {share:0%}" : "Adding them to your library…"
                : "Sending your playlists, likes and plays…";
            CurrentText.Text = "";
            return;
        }

        Bar.IsIndeterminate = status.Total == 0 && status.Files == 0;
        Bar.Value = status.Total > 0 ? (double)status.Done / status.Total : 0;
        CountText.Text = status.Files == 0 && status.Total == 0
            ? "Starting…"
            : $"{status.FilesDone} of {BackupActions.Count(status.Files, "song")} · {Size(status.Done)} of {Size(status.Total)}";
        CurrentText.Text = status.Current ?? "";
    }

    public void ShowEnd(TransferEnd end)
    {
        _running = false;
        ActionButton.IsEnabled = true;
        Bar.IsIndeterminate = false;
        ActionButton.Content = "Close";
        CurrentText.Text = "";
        ResultText.Visibility = Visibility.Visible;
        switch (end.Stopped)
        {
            case TransferStop.Cancelled:
                CountText.Text = "Stopped.";
                ResultText.Text = "Send again from the phone to pick up where it got to.";
                return;
            case TransferStop.Lost:
                CountText.Text = "The phone stopped it, or the Wi-Fi connection was lost.";
                ResultText.Text = "Send again from the phone to pick up where it got to.";
                return;
            case TransferStop.Failed:
                CountText.Text = "It couldn't be done.";
                ResultText.Text = "Ambertune's log has more about it (Settings › Report a problem).";
                return;
        }

        Bar.Value = 1;
        if (end.Result is not { } result)
        {
            CountText.Text = "Done.";
            ResultText.Text = $"{end.Phone.Name} adds them to its library now.";
            return;
        }

        CountText.Text = "Done.";
        // The songs always; the rest when something came.
        var parts = new List<string> { BackupActions.Count(result.SongsCopied, "song") + " added to your music folder" };
        foreach (var (count, name) in new[]
                 {
                     (result.Playlists + result.PlaylistsMerged, "playlist"), (result.LikedSongs, "liked song"), (result.LikedAlbums, "liked album"),
                     (result.Plays, "play"), (result.Pictures, "picture"),
                 })
        {
            if (count > 0)
            {
                parts.Add(BackupActions.Count(count, name));
            }
        }

        ResultText.Text = $"From {end.Phone.Name}: " + BackupActions.JoinAnd(parts) + ".";
        if (result.SafetyBackup is not null)
        {
            ResultText.Text += " Your library as it was is saved in the Backups folder (Settings › Backup and restore).";
        }
    }

    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            _link.CancelTransfer();
            ActionButton.IsEnabled = false;
            CountText.Text = "Stopping…";
            return;
        }

        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_running)
        {
            _link.CancelTransfer();
        }

        base.OnClosing(e);
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        _ => $"{bytes / 1024.0:0} KB",
    };
}
