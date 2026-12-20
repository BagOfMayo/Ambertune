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
/// Restores from a backup: shows what's in it, lets you choose what to bring back and whether to add it to what's
/// there or replace it, and shows what came back.
/// </summary>
public partial class RestoreWindow : Window
{
    private readonly BackupActions _actions;
    private readonly string _path;
    private CancellationTokenSource? _running;
    private RestoreStage? _stage;
    private bool _closeWhenDone;
    private RestoreResult? _result;

    private RestoreWindow(Window owner, BackupActions actions, string path)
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
        _path = path;
        FileText.Text = Path.GetFileName(path);
        FileText.ToolTip = path;
        MaxHeight = Math.Max(400, SystemParameters.WorkArea.Height - 40);
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        DialogBackdrop.Blur(this);
        DialogBackdrop.CloseOnClickOutside(this, () =>
        {
            if (_running is null)
            {
                Close(); // like Cancel; while it's working, a stray click doesn't stop it
            }
        });
        Loaded += async (_, _) => await ReadBackupAsync();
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

    /// <summary>Shows what's in the backup at <paramref name="path"/> and restores it if asked. Returns what was restored, or null.</summary>
    public static RestoreResult? Open(Window owner, BackupActions actions, string path)
    {
        var window = new RestoreWindow(owner, actions, path);
        window.ShowDialog();
        return window._result;
    }

    private async Task ReadBackupAsync()
    {
        BackupInfo info;
        try
        {
            info = await LibraryBackup.ReadInfoAsync(_path);
        }
        catch (BackupException ex)
        {
            InfoText.Text = ex.Message;
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            InfoText.Text = $"Couldn't read the file: {ex.Message}";
            return;
        }

        var counts = info.Manifest.Counts;
        InfoText.Text = $"Made {BackupActions.Describe(info.Manifest.Created.ToLocalTime(), DateTime.Now)} · {BackupActions.Size(info.Bytes)} · " +
                        (counts.SongFiles > 0 ? $"with {BackupActions.Count(counts.SongFiles, "song file")}" : "without the song files");
        PlaylistsText.Text = $"Playlists ({counts.Playlists:N0})";
        LikesText.Text = $"Liked songs and albums ({BackupActions.Count(counts.LikedSongs, "song")}, {BackupActions.Count(counts.LikedAlbums, "album")})";
        PlaysText.Text = $"Play history ({BackupActions.Count(counts.Plays, "play")})";
        PicturesText.Text = $"Album, artist, genre and year pictures ({counts.Pictures:N0})";
        SongSoundsText.Text = $"Songs' own sound settings ({BackupActions.Count(counts.SongSounds, "song")})";
        SongsText.Text = $"Songs that aren't in your music folder ({BackupActions.Count(counts.SongFiles, "file")} in the backup, " +
                         $"{BackupActions.Size(counts.SongBytes)})";

        // A part the backup has nothing of starts unticked, so "Replace" doesn't empty it by surprise.
        PlaylistsOption.IsChecked = counts.Playlists > 0;
        LikesOption.IsChecked = counts.LikedSongs + counts.LikedAlbums > 0;
        PlaysOption.IsChecked = counts.Plays > 0;
        PicturesOption.IsChecked = counts.Pictures > 0;
        SongSoundsOption.IsChecked = counts.SongSounds > 0;
        SongsOption.IsChecked = counts.SongFiles > 0;
        SongsOption.Visibility = counts.SongFiles > 0 ? Visibility.Visible : Visibility.Collapsed;
        OptionsPanel.IsEnabled = true;
        if (!_actions.HasMusicFolder)
        {
            ShowError("Choose your music folder first: the songs in the backup are looked for there.");
        }

        OnOptionChanged(this, new RoutedEventArgs());
    }

    private RestoreOptions ChosenOptions => new()
    {
        Playlists = PlaylistsOption.IsChecked == true,
        Likes = LikesOption.IsChecked == true,
        Plays = PlaysOption.IsChecked == true,
        Pictures = PicturesOption.IsChecked == true,
        SongSounds = SongSoundsOption.IsChecked == true,
        Songs = SongsOption.Visibility == Visibility.Visible && SongsOption.IsChecked == true,
        Replace = ReplaceOption.IsChecked == true,
    };

    private void OnOptionChanged(object sender, RoutedEventArgs e)
    {
        var options = ChosenOptions;
        RestoreButton.IsEnabled = OptionsPanel.IsEnabled && _actions.HasMusicFolder && _result is null
                                  && (options.Playlists || options.Likes || options.Plays || options.Pictures || options.SongSounds || options.Songs);
    }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        if (_running is not null)
        {
            return;
        }

        var options = ChosenOptions;
        ErrorText.Visibility = Visibility.Collapsed;
        using var cancel = new CancellationTokenSource();
        _running = cancel;
        _stage = null;
        ShowRunning(true);
        try
        {
            var result = await _actions.RestoreAsync(_path, options, new Progress<BackupProgress>(ShowProgress), new Progress<RestoreStage>(ShowStage),
                cancel.Token);
            _result = result;
            ShowResult(result, options);
        }
        catch (OperationCanceledException)
        {
            ShowRunning(false);
            ShowError(_stage == RestoreStage.CopyingSongs
                ? "Stopped. The songs copied so far stay in your music folder; nothing else was changed."
                : "Stopped. Nothing was changed.");
        }
        catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException or SqliteException or InvalidDataException
                                       or ArgumentException or NotSupportedException)
        {
            Log.Warn($"Restoring from '{_path}' failed.", ex);
            ShowRunning(false);
            ShowError(ex is BackupException ? ex.Message : $"Couldn't restore: {ex.Message}");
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
        OptionsPanel.IsEnabled = !running;
        ProgressPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = true;
        ProgressText.Text = "Reading the backup…";
        RestoreButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        CloseButton.Content = running ? "Stop" : "Cancel";
        CloseButton.IsEnabled = true;
    }

    private void ShowStage(RestoreStage stage)
    {
        if (_running is null)
        {
            return;
        }

        _stage = stage;
        Progress.IsIndeterminate = true;
        ProgressText.Text = stage switch
        {
            RestoreStage.WaitingForScan => "Waiting for Ambertune to finish looking through your music folder…",
            RestoreStage.SavingCurrent => "Backing up what's in Ambertune now…",
            RestoreStage.CopyingSongs => "Copying songs…",
            _ => "Putting it all back…",
        };
        if (stage == RestoreStage.Finishing)
        {
            CloseButton.IsEnabled = false; // it's quick, and it's all or nothing
        }
    }

    private void ShowProgress(BackupProgress progress)
    {
        if (_running is null || _stage != RestoreStage.CopyingSongs || progress.Total <= 0)
        {
            return;
        }

        Progress.IsIndeterminate = false;
        Progress.Value = Math.Clamp((double)progress.Done / progress.Total, 0, 1);
        ProgressText.Text = $"Copying songs: {BackupActions.Size(progress.Done)} of {BackupActions.Size(progress.Total)}" +
                            (progress.Current is { } file ? $" · {file}" : "");
    }

    private void ShowResult(RestoreResult result, RestoreOptions options)
    {
        var parts = new List<string>();
        if (options.Playlists)
        {
            parts.Add(BackupActions.Count(result.Playlists, "playlist") +
                      (result.PlaylistsMerged > 0 ? $" ({BackupActions.Count(result.PlaylistsMerged, "playlist")} you had got the songs they were missing)" : ""));
        }

        if (options.Likes)
        {
            parts.Add(BackupActions.Count(result.LikedSongs, "liked song"));
            parts.Add(BackupActions.Count(result.LikedAlbums, "liked album"));
        }

        if (options.Plays)
        {
            parts.Add(BackupActions.Count(result.Plays, "play"));
        }

        if (options.Pictures)
        {
            parts.Add(BackupActions.Count(result.Pictures, "picture"));
        }

        if (options.SongSounds)
        {
            parts.Add($"own sound settings for {BackupActions.Count(result.SongSounds, "song")}");
        }

        if (options.Songs)
        {
            parts.Add(BackupActions.Count(result.SongsCopied, "song") + " copied into your music folder");
        }

        ResultText.Text = (options.Replace ? "Restored: " : "Added from the backup: ") + BackupActions.JoinAnd(parts) + ".";
        if (result.SongsMissing > 0)
        {
            MissingText.Text = $"{BackupActions.Count(result.SongsMissing, "song")} from the backup {(result.SongsMissing == 1 ? "isn't" : "aren't")} in your " +
                               "music folder. Playlists, likes and plays of them come back by themselves when the files are there.";
            MissingText.Visibility = Visibility.Visible;
        }

        if (result.SafetyBackup is { } safety)
        {
            SafetyText.Text = $"What was in Ambertune before is saved as “{Path.GetFileName(safety)}”. Restore it (with Replace) to go back.";
            SafetyText.Visibility = Visibility.Visible;
            SafetyButton.Visibility = Visibility.Visible;
        }

        OptionsPanel.Visibility = Visibility.Collapsed; // done: what was chosen is in the result
        ProgressPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Visible;
        RestoreButton.Visibility = Visibility.Collapsed;
        CloseButton.Content = "Close";
        CloseButton.IsEnabled = true;
        CloseButton.IsDefault = true;
        CloseButton.Focus();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnShowSafetyBackup(object sender, RoutedEventArgs e)
    {
        if (_result?.SafetyBackup is { } safety)
        {
            BackupActions.ShowInExplorer(safety);
        }
    }

    // Cancel and Close close the window; while restoring, the button is Stop.
    private void OnCloseOrStop(object sender, RoutedEventArgs e)
    {
        if (_running is { } running)
        {
            if (CloseButton.IsEnabled)
            {
                running.Cancel();
                CloseButton.IsEnabled = false;
                ProgressText.Text = "Stopping…";
            }
        }
        else
        {
            Close();
        }
    }

    // Closing it while restoring stops it first (or waits for the last, quick part).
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
