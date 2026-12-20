using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Ambertune.App.Views;
using Ambertune.Core.Models;
using Ambertune.Core.Settings;

namespace Ambertune.App.Services;

/// <summary>A playlist to make (or a smart one changed): its name, and a smart playlist's rules (null: songs chosen by hand).</summary>
public sealed record PlaylistDraft(string Name, SmartRules? Rules);

/// <summary>Keeps dialogs out of view models (and replaceable in tests).</summary>
public interface IDialogService
{
    /// <summary>Shows a folder picker; returns the chosen folder or null.</summary>
    string? PickFolder(string title, string? initialFolder);

    /// <summary>Asks for a line of text (e.g. a playlist name); null if cancelled.</summary>
    string? Prompt(string title, string message, string initialText, string acceptText);

    /// <summary>Asks to confirm a destructive action.</summary>
    bool Confirm(string title, string message, string acceptText);

    /// <summary>
    /// Asks for a new playlist's name and kind (a smart one's rules too); null if cancelled. <paramref name="count"/> says
    /// how many songs rules pick.
    /// </summary>
    PlaylistDraft? NewPlaylist(string suggestedName, bool smart, Func<SmartRules, int> count);

    /// <summary>Changes a smart playlist's name and rules; null if cancelled.</summary>
    PlaylistDraft? EditSmartPlaylist(string name, SmartRules rules, Func<SmartRules, int> count);

    /// <summary>Shows a picture file picker; returns the chosen file or null.</summary>
    string? PickImageFile(string title);

    /// <summary>Lets the user pick one or more video files; empty when canceled.</summary>
    IReadOnlyList<string> PickVideoFiles();

    /// <summary>Asks where to save a picture (the name's extension decides the file type); returns the path or null.</summary>
    string? PickSaveFile(string title, string fileName);

    /// <summary>Asks before replacing a cover, showing the current and the new picture.</summary>
    bool ConfirmCover(string title, string message, ImageSource? current, ImageSource next, string acceptText);

    /// <summary>Shows the settings window; true if the user saved changes into <paramref name="settings"/>.</summary>
    bool EditSettings(AppSettings settings, ICoverStorage storage, int songsToMeasure, BackupActions backup, string? section = null);

    /// <summary>Shows the song info editor; true if the user saved (the form then holds the new values).</summary>
    bool EditSongInfo(SongInfoForm form);

    void ShowError(string message);
}

public sealed class DialogService : IDialogService
{
    private string? _lastImageFolder;
    private string? _lastSaveFolder;
    private string? _lastVideoFolder;

    private static Window? Owner => Application.Current?.MainWindow;

    public string? PickFolder(string title, string? initialFolder)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false,
            InitialDirectory = initialFolder is not null && Directory.Exists(initialFolder)
                ? initialFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };

        var accepted = Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return accepted == true ? dialog.FolderName : null;
    }

    public string? Prompt(string title, string message, string initialText, string acceptText) =>
        DialogWindow.Prompt(Owner, title, message, initialText, acceptText);

    public bool Confirm(string title, string message, string acceptText) =>
        DialogWindow.Confirm(Owner, title, message, acceptText);

    public PlaylistDraft? NewPlaylist(string suggestedName, bool smart, Func<SmartRules, int> count) =>
        PlaylistWindow.Create(Owner, suggestedName, smart, count);

    public PlaylistDraft? EditSmartPlaylist(string name, SmartRules rules, Func<SmartRules, int> count) =>
        PlaylistWindow.Edit(Owner, name, rules, count);

    public string? PickImageFile(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = CoverImages.FileFilter,
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = _lastImageFolder is not null && Directory.Exists(_lastImageFolder)
                ? _lastImageFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };

        var accepted = Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (accepted != true)
        {
            return null;
        }

        _lastImageFolder = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileName;
    }

    public IReadOnlyList<string> PickVideoFiles()
    {
        var patterns = string.Join(';', Ambertune.Core.Import.VideoFormats.All.Select(e => "*" + e));
        var dialog = new OpenFileDialog
        {
            Title = "Choose videos to convert",
            Filter = $"Videos|{patterns}|All files|*.*",
            CheckFileExists = true,
            Multiselect = true,
            InitialDirectory = _lastVideoFolder is not null && Directory.Exists(_lastVideoFolder)
                ? _lastVideoFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        };

        var accepted = Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (accepted != true)
        {
            return [];
        }

        _lastVideoFolder = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileNames;
    }

    public string? PickSaveFile(string title, string fileName)
    {
        var extension = Path.GetExtension(fileName);
        var kind = extension.TrimStart('.').ToUpperInvariant();
        var dialog = new SaveFileDialog
        {
            Title = title,
            FileName = fileName,
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true,
            Filter = $"{(kind == "JPG" ? "JPEG" : kind)} picture|*{extension}|All files|*.*",
            InitialDirectory = _lastSaveFolder is not null && Directory.Exists(_lastSaveFolder)
                ? _lastSaveFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };

        var accepted = Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (accepted != true)
        {
            return null;
        }

        _lastSaveFolder = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileName;
    }

    public bool ConfirmCover(string title, string message, ImageSource? current, ImageSource next, string acceptText) =>
        DialogWindow.ConfirmCover(Owner, title, message, current, next, acceptText);

    public bool EditSettings(AppSettings settings, ICoverStorage storage, int songsToMeasure, BackupActions backup, string? section = null) =>
        SettingsWindow.Edit(Owner, settings, storage, songsToMeasure, backup, section);

    public bool EditSongInfo(SongInfoForm form) => SongInfoWindow.Edit(Owner, form);

    public void ShowError(string message)
    {
        if (Owner is { } owner)
        {
            MessageBox.Show(owner, message, "Ambertune", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        else
        {
            MessageBox.Show(message, "Ambertune", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
