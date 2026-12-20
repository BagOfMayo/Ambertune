using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using Ambertune.App.Views;
using Ambertune.Core;
using Ambertune.Core.Backup;
using Ambertune.Core.Covers;
using Ambertune.Core.Library;
using Ambertune.Core.Playback;
using Ambertune.Core.Settings;

namespace Ambertune.App.Services;

/// <summary>
/// Backup and restore (Settings › Backup and restore): asks where, shows the backup and restore windows, and after a
/// restore reads again everything Ambertune shows (playlists, likes, pictures, plays).
/// </summary>
public sealed class BackupActions
{
    private readonly LibraryBackup _backup;
    private readonly AppPaths _paths;
    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly LibraryService _library;
    private readonly PlaylistService _playlists;
    private readonly LikeService _likes;
    private readonly ArtworkService _artwork;
    private readonly PlayHistoryService _history;
    private readonly LibraryBrowser _browser;
    private readonly UndoActions _undo;
    private readonly SongSoundService? _songSounds;

    public BackupActions(LibraryBackup backup, AppPaths paths, AppSettings settings, SettingsStore settingsStore, LibraryService library,
        PlaylistService playlists, LikeService likes, ArtworkService artwork, PlayHistoryService history, LibraryBrowser browser, UndoActions undo,
        SongSoundService? songSounds = null)
    {
        _songSounds = songSounds;
        _backup = backup;
        _paths = paths;
        _settings = settings;
        _settingsStore = settingsStore;
        _library = library;
        _playlists = playlists;
        _likes = likes;
        _artwork = artwork;
        _history = history;
        _browser = browser;
        _undo = undo;
        PickSaveFile = AskWhereToSave;
        PickBackupFile = AskForBackup;
    }

    /// <summary>
    /// Asks where to save a backup (owner, suggested file name, folder to start in) and returns the path, or null.
    /// Replaceable for tests, where Windows' file dialogs can't be answered.
    /// </summary>
    public Func<Window, string, string?, string?> PickSaveFile { get; set; }

    /// <summary>Asks for a backup file to restore (owner, folder to start in) and returns its path, or null. Replaceable for tests.</summary>
    public Func<Window, string?, string?> PickBackupFile { get; set; }

    /// <summary>A restore is about to change what Ambertune shows (the playlists are read again).</summary>
    public event EventHandler? Restoring;

    /// <summary>A restore is done and everything shown was read again (the settings stay as they were).</summary>
    public event EventHandler<RestoreResult>? Restored;

    public bool HasMusicFolder => _library.RootFolder is not null;

    /// <summary>"Last backup: today at 14:05." for Settings.</summary>
    public string LastBackupText => _settings.LastBackupUtc is { } utc
        ? $"Last backup: {Describe(utc.ToLocalTime(), DateTime.Now)}."
        : "You haven't made a backup yet.";

    public string? LastBackupPath => _settings.LastBackupPath;

    /// <summary>"today at 14:05", "yesterday at 9:12", "24 November 2026".</summary>
    public static string Describe(DateTime local, DateTime now)
    {
        var time = local.ToString("t", CultureInfo.CurrentCulture);
        return (now.Date - local.Date).Days switch
        {
            0 => $"today at {time}",
            1 => $"yesterday at {time}",
            _ => local.ToString("d MMMM yyyy", CultureInfo.CurrentCulture),
        };
    }

    /// <summary>"340 MB", "6.2 GB".</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{Math.Max(1, (bytes + 1023) / 1024)} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):0.#} GB",
    };

    /// <summary>"no playlists", "1 playlist", "1,203 plays".</summary>
    public static string Count(int count, string singular, string? plural = null) => count switch
    {
        0 => $"no {plural ?? singular + "s"}",
        1 => $"1 {singular}",
        _ => $"{count:N0} {plural ?? singular + "s"}",
    };

    /// <summary>"a, b and c".</summary>
    public static string JoinAnd(IReadOnlyList<string> parts) => parts.Count switch
    {
        0 => "",
        1 => parts[0],
        _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
    };

    /// <summary>Shows the backup window.</summary>
    public void ShowBackup(Window owner) => BackupWindow.Open(owner, this);

    /// <summary>Asks for a backup file and shows the restore window. Returns what was restored, or null.</summary>
    public RestoreResult? ShowRestore(Window owner)
    {
        var folder = Path.GetDirectoryName(_settings.LastBackupPath ?? "");
        return PickBackupFile(owner, string.IsNullOrEmpty(folder) ? null : folder) is { } path
            ? RestoreWindow.Open(owner, this, path)
            : null;
    }

    /// <summary>Opens File Explorer with the file selected.</summary>
    public static void ShowInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"Couldn't show '{path}' in File Explorer.", ex);
        }
    }

    internal Task<BackupSummary> SummarizeAsync() => _backup.SummarizeAsync();

    internal string SuggestedFolder()
    {
        var folder = Path.GetDirectoryName(_settings.LastBackupPath ?? "");
        return !string.IsNullOrEmpty(folder) && Directory.Exists(folder)
            ? folder
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    internal async Task<BackupResult> CreateAsync(string path, bool includeSongs, IProgress<BackupProgress> progress, CancellationToken cancellationToken)
    {
        var result = await _backup.CreateAsync(path, includeSongs, progress, cancellationToken);
        _settings.LastBackupUtc = DateTime.UtcNow;
        _settings.LastBackupPath = result.Path;
        _settingsStore.Save(_settings);
        return result;
    }

    internal async Task<RestoreResult> RestoreAsync(string path, RestoreOptions options, IProgress<BackupProgress>? progress,
        IProgress<RestoreStage>? stage, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? songFiles = null)
    {
        // songFiles: songs sent from a phone, which come separately (see PhoneLink).
        var result = await _backup.RestoreAsync(path, options with { SafetyFolder = _paths.BackupsDirectory }, progress, stage, cancellationToken,
            songFiles);

        // Everything shown is read again. What could be undone was about the library as it was: it's forgotten.
        Restoring?.Invoke(this, EventArgs.Empty);
        _undo.History.Clear();
        await _artwork.LoadAsync();
        await _likes.LoadAsync();
        if (_songSounds is not null)
        {
            await _songSounds.LoadAsync(); // songs' own sound settings come back with the settings
        }

        await _playlists.LoadAsync();
        await _history.ReloadAsync();
        _browser.Rebuild();
        Restored?.Invoke(this, result);
        return result;
    }

    private static string? AskWhereToSave(Window owner, string fileName, string? folder)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save the backup",
            FileName = fileName,
            DefaultExt = LibraryPackage.Extension,
            AddExtension = true,
            OverwritePrompt = true,
            Filter = $"Ambertune backup|*{LibraryPackage.Extension}",
            InitialDirectory = folder,
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    private static string? AskForBackup(Window owner, string? folder)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a backup to restore",
            Filter = $"Ambertune backup|{LibraryPackage.DialogPattern}|All files|*.*",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = folder is not null && Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }
}
