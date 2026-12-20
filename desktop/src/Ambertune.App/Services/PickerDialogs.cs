using System.IO;
using System.Windows;
using Microsoft.Win32;
using Ambertune.App.ViewModels;
using Ambertune.App.Views;
using Ambertune.Core.Profiles;

namespace Ambertune.App.Services;

/// <summary>The profile picker's questions: Windows' folder and picture dialogs, and Ambertune's own.</summary>
public sealed class PickerDialogs(Func<Window?> owner) : IPickerDialogs
{
    public string? PickFolder(string? initialFolder)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the music folder",
            Multiselect = false,
            InitialDirectory = initialFolder is not null && Directory.Exists(initialFolder)
                ? initialFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };

        return (owner() is { } window ? dialog.ShowDialog(window) : dialog.ShowDialog()) == true ? dialog.FolderName : null;
    }

    public string? PickPicture()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a picture for the profile",
            Filter = CoverImages.FileFilter,
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };

        return (owner() is { } window ? dialog.ShowDialog(window) : dialog.ShowDialog()) == true ? dialog.FileName : null;
    }

    public bool ClipboardHasPicture() => CoverImages.ClipboardHasImage();

    public PictureSource? ClipboardPicture() => CoverImages.ReadClipboard();

    public string? AskName(string title, string message, string current, Func<string, string?> check) =>
        DialogWindow.Prompt(owner(), title, message, current, "Rename", ProfileStore.MaxNameLength, check);

    public bool Confirm(string title, string message, string acceptText) => DialogWindow.Confirm(owner(), title, message, acceptText);

    public void RecycleFolder(string path) => new RecycleBin().RecycleFolder(path);
}
