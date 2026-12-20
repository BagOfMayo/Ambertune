using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Data.Sqlite;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Backup;

namespace Ambertune.App.Views;

/// <summary>
/// Makes a backup: shows what goes in, offers to add the songs, asks where to save it, and shows the progress (Stop
/// leaves no file behind) and where it went.
/// </summary>
public partial class BackupWindow : Window
{
    private readonly BackupActions _actions;
    private CancellationTokenSource? _running;
    private bool _closeWhenDone;
    private bool _hasSongs;
    private string? _savedPath;

    private BackupWindow(Window owner, BackupActions actions)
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

        _actions = actions;
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        DialogBackdrop.Blur(this);
        DialogBackdrop.CloseOnClickOutside(this, () =>
        {
            if (_running is null)
            {
                Close(); // like Cancel; while it's working, a stray click doesn't stop it
            }
        });
        Loaded += async (_, _) => await ShowSummaryAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                OnCloseOrStop(this, e);
            }
        };
        Closing += OnClosing;
    }

    /// <summary>Shows the window until it's closed.</summary>
    public static void Open(Window owner, BackupActions actions) => new BackupWindow(owner, actions).ShowDialog();

    private async Task ShowSummaryAsync()
    {
        try
        {
            var summary = await _actions.SummarizeAsync();
            SummaryText.Text = "In it: " + BackupActions.JoinAnd([
                BackupActions.Count(summary.Playlists, "playlist"),
                BackupActions.Count(summary.LikedSongs, "liked song"),
                BackupActions.Count(summary.LikedAlbums, "liked album"),
                BackupActions.Count(summary.Pictures, "picture"),
                BackupActions.Count(summary.Plays, "play"),
            ]) + ", plus songs' own sound settings and when each song was added.";
            _hasSongs = summary.Songs > 0;
            SongsOptionText.Text = _hasSongs
                ? $"Also the songs ({BackupActions.Count(summary.Songs, "file")}, {BackupActions.Size(summary.SongBytes)})"
                : "Also the songs (there are none in your library yet)";
            SongsOption.IsEnabled = _hasSongs && _running is null;
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            Log.Warn("Counting what a backup would hold failed.", ex);
            SummaryText.Text = "Couldn't count what's in your library.";
        }
    }

    private async void OnBackup(object sender, RoutedEventArgs e)
    {
        if (_running is not null || _actions.PickSaveFile(this, LibraryBackup.SuggestedFileName(DateTime.Now), _actions.SuggestedFolder()) is not { } path)
        {
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        using var cancel = new CancellationTokenSource();
        _running = cancel;
        ShowRunning(true);
        try
        {
            var result = await _actions.CreateAsync(path, SongsOption.IsChecked == true, new Progress<BackupProgress>(ShowProgress), cancel.Token);
            _savedPath = result.Path;
            ResultText.Text = $"Saved to {result.Path} ({BackupActions.Size(result.Bytes)}" +
                              (result.Counts.SongFiles > 0 ? $", with {BackupActions.Count(result.Counts.SongFiles, "song file")})." : ").");
            ProgressPanel.Visibility = Visibility.Collapsed;
            ResultPanel.Visibility = Visibility.Visible;
            BackupButton.Visibility = Visibility.Collapsed;
            CloseButton.Content = "Close";
            CloseButton.IsDefault = true;
            CloseButton.Focus();
        }
        catch (OperationCanceledException)
        {
            ShowRunning(false);
            ShowError("Stopped. No backup was saved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BackupException or SqliteException or ArgumentException
                                       or NotSupportedException)
        {
            Log.Warn($"Backing up to '{path}' failed.", ex);
            ShowRunning(false);
            ShowError($"Couldn't save the backup: {ex.Message}");
        }
        finally
        {
            _running = null;
            if (_closeWhenDone)
            {
                Close();
            }
        }
    }

    private void ShowRunning(bool running)
    {
        SongsOption.IsEnabled = !running && _hasSongs;
        ProgressPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = true;
        ProgressText.Text = "Getting ready…";
        BackupButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        CloseButton.Content = running ? "Stop" : "Cancel";
        CloseButton.IsEnabled = true;
    }

    private void ShowProgress(BackupProgress progress)
    {
        if (_running is null)
        {
            return; // a late report after it ended
        }

        if (progress.Total > 0)
        {
            Progress.IsIndeterminate = false;
            Progress.Value = Math.Clamp((double)progress.Done / progress.Total, 0, 1);
            ProgressText.Text = $"{BackupActions.Size(progress.Done)} of {BackupActions.Size(progress.Total)}" +
                                (progress.Current is { } file ? $" · {file}" : "");
        }
        else
        {
            ProgressText.Text = "Saving…";
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnShowInExplorer(object sender, RoutedEventArgs e)
    {
        if (_savedPath is not null)
        {
            BackupActions.ShowInExplorer(_savedPath);
        }
    }

    // Cancel and Close close the window; while a backup is being made, the button is Stop.
    private void OnCloseOrStop(object sender, RoutedEventArgs e)
    {
        if (_running is { } running)
        {
            running.Cancel();
            CloseButton.IsEnabled = false;
            ProgressText.Text = "Stopping…";
        }
        else
        {
            Close();
        }
    }

    // Closing it while a backup is being made stops it first (nothing is left behind).
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_running is { } running)
        {
            e.Cancel = true;
            _closeWhenDone = true;
            running.Cancel();
        }
    }
}
