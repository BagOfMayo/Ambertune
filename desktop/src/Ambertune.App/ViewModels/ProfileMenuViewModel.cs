using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Profiles;

namespace Ambertune.App.ViewModels;

/// <summary>
/// The open profile at the bottom of the sidebar (its picture, or its initial on its colour, and its name) and its
/// menu: Switch profile, Rename profile, Change picture (Choose image, Paste image, Remove picture).
/// </summary>
public sealed partial class ProfileMenuViewModel : ObservableObject
{
    private readonly CurrentProfile _current;
    private readonly IPickerDialogs _dialogs;
    private readonly ProfileSwitch _switch;
    private readonly NotificationService _notifications;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Initial), nameof(ButtonName))]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPicture))]
    private ImageSource? _picture;

    public ProfileMenuViewModel(CurrentProfile current, IPickerDialogs dialogs, ProfileSwitch profileSwitch, NotificationService notifications)
    {
        _current = current;
        _dialogs = dialogs;
        _switch = profileSwitch;
        _notifications = notifications;
        _name = current.Profile?.Name ?? "Ambertune";
        _picture = ProfileTile.LoadPicture(current.PicturePath);
        ColorBrush = ProfileTile.BrushOf(current.Profile?.Color ?? ProfileStore.Colors[0]);
    }

    /// <summary>False with one folder for everything (tests): there's no profile to switch from or rename.</summary>
    public bool HasProfile => _current.Profile is not null;

    public string Initial => ProfileTile.InitialOf(Name);

    public Brush ColorBrush { get; }

    public bool HasPicture => Picture is not null;

    /// <summary>What screen readers call its button.</summary>
    public string ButtonName => $"Profile: {Name}";

    /// <summary>Ambertune closes and starts again with the profiles to choose from.</summary>
    [RelayCommand]
    private void Switch()
    {
        Log.Info($"Switching from the profile \"{Name}\".");
        _switch.Request();
    }

    [RelayCommand]
    private void Rename()
    {
        if (_dialogs.AskName("Rename profile", $"A new name for \"{Name}\".", Name, _current.CheckName) is not { } name)
        {
            return;
        }

        try
        {
            if (_current.Rename(name) is { } problem)
            {
                _notifications.Show(problem, isError: true);
                return;
            }

            Name = _current.Profile!.Name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("The profile couldn't be renamed.", ex);
            _notifications.Show($"The profile couldn't be renamed: {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private void ChangePicture()
    {
        if (_dialogs.PickPicture() is { } path)
        {
            SetPicture(new PictureSource(path, null));
        }
    }

    /// <summary>The picture on the clipboard becomes the profile's (greyed out in the menu when there's none).</summary>
    [RelayCommand(CanExecute = nameof(ClipboardHasPicture))]
    private void PastePicture()
    {
        if (_dialogs.ClipboardPicture() is { } picture)
        {
            SetPicture(picture);
        }
        else
        {
            _notifications.Show(ProfilePickerViewModel.NoPictureOnClipboard, isError: true);
        }
    }

    private bool ClipboardHasPicture() => _dialogs.ClipboardHasPicture();

    private void SetPicture(PictureSource picture)
    {
        try
        {
            var (image, extension) = CoverImages.MakeProfilePicture(picture.Data ?? CoverImages.ReadFile(picture.FilePath!));
            _current.SetPicture(image, extension);
            Picture = ProfileTile.LoadPicture(_current.PicturePath);
        }
        catch (CoverImageException ex)
        {
            _notifications.Show(ex.Message, isError: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("A profile picture couldn't be saved.", ex);
            _notifications.Show($"The picture couldn't be saved: {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private void RemovePicture()
    {
        try
        {
            _current.RemovePicture();
            Picture = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("A profile picture couldn't be removed.", ex);
            _notifications.Show($"The picture couldn't be removed: {ex.Message}", isError: true);
        }
    }
}
