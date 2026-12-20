using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Profiles;

namespace Ambertune.App.ViewModels;

/// <summary>The pages of the profile picker.</summary>
public enum PickerPage
{
    Profiles,

    /// <summary>A new profile: its name and colour.</summary>
    NewName,

    /// <summary>A new profile: its music folder.</summary>
    NewFolder,
}

/// <summary>What the profile picker asks Windows or the user (replaceable in tests).</summary>
public interface IPickerDialogs
{
    string? PickFolder(string? initialFolder);

    string? PickPicture();

    /// <summary>Whether the clipboard holds a picture (cheap: asked while a menu opens, for its "Paste image").</summary>
    bool ClipboardHasPicture();

    /// <summary>The picture on the clipboard (a copied picture file, or picture data); null when there's none.</summary>
    PictureSource? ClipboardPicture();

    /// <summary>Asks for a name that <paramref name="check"/> accepts; null if cancelled.</summary>
    string? AskName(string title, string message, string current, Func<string, string?> check);

    bool Confirm(string title, string message, string acceptText);

    /// <summary>Moves a folder to the Recycle Bin.</summary>
    void RecycleFolder(string path);
}

/// <summary>
/// The profiles to choose from when Ambertune starts (the first time, once after the library became a profile, after
/// Switch profile, and when a profile couldn't be opened), and making a new one: its name and colour, then its music
/// folder. Each profile's tile shows its picture, name, music folder, song count and when it was last opened.
/// </summary>
public sealed partial class ProfilePickerViewModel : ObservableObject
{
    private readonly ProfileStore _store;
    private readonly PickerReason _reason;
    private readonly Func<DateTime> _now;
    private List<(Profile Profile, string? MusicFolder)> _folders = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfilesPage), nameof(IsNamePage), nameof(IsFolderPage), nameof(Heading), nameof(Intro))]
    private PickerPage _page;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewInitial), nameof(Heading))]
    private string _newName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameProblem))]
    private string? _nameProblem;

    [ObservableProperty]
    private ColorChoice _newColor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewFolder))]
    private string? _newFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolderProblem))]
    private string? _folderProblem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolderWarning))]
    private string? _folderWarning;

    public ProfilePickerViewModel(ProfileStore store, PickerReason reason, string? error, IPickerDialogs dialogs, Func<DateTime>? now = null)
    {
        _store = store;
        _reason = reason;
        _now = now ?? (() => DateTime.UtcNow);
        Dialogs = dialogs;
        _error = error;
        Colors = ProfileStore.Colors.Select((hex, i) => new ColorChoice(hex, ColorNames[i])).ToList();
        _newColor = Colors[0];
        Reload();
        if (!HasProfiles)
        {
            StartNewProfile();
        }
    }

    /// <summary>Raised when a profile was chosen or made (<see cref="Chosen"/>): the picker closes.</summary>
    public event EventHandler? Done;

    /// <summary>The page shown changed (the window moves the keyboard focus).</summary>
    public event EventHandler? PageShown;

    public IPickerDialogs Dialogs { get; set; }

    /// <summary>The profile tiles, then the New profile tile.</summary>
    public ObservableCollection<object> Tiles { get; } = [];

    public IReadOnlyList<ColorChoice> Colors { get; }

    /// <summary>The profile to open (set when one was chosen or made).</summary>
    public Profile? Chosen { get; private set; }

    /// <summary>The profile opened last (its tile has the focus first).</summary>
    public ProfileTile? LastTile { get; private set; }

    public bool HasProfiles => Tiles.OfType<ProfileTile>().Any();

    public bool IsProfilesPage => Page == PickerPage.Profiles;

    public bool IsNamePage => Page == PickerPage.NewName;

    public bool IsFolderPage => Page == PickerPage.NewFolder;

    public bool HasError => Error is not null;

    public bool HasNameProblem => NameProblem is not null;

    public bool HasNewFolder => NewFolder is not null;

    public bool HasFolderProblem => FolderProblem is not null;

    public bool HasFolderWarning => FolderWarning is not null;

    public string NewInitial => ProfileTile.InitialOf(NewName);

    public string Heading => Page switch
    {
        PickerPage.Profiles => "Who's listening?",
        PickerPage.NewName => HasProfiles ? "New profile" : "Welcome to Ambertune",
        _ => $"Music for {NewName.Trim()}",
    };

    public string Intro => Page switch
    {
        PickerPage.Profiles => "Each profile has its own music folder, likes, playlists and settings.",
        PickerPage.NewName when !HasProfiles =>
            "Make your profile first: give it a name, then choose the folder with your music. Everyone who uses this computer "
            + "can have a profile of their own, with their own music folder, likes, playlists and settings.",
        PickerPage.NewName => "Give it a name and a colour. Its likes, playlists, play history and settings will be its own.",
        _ => "Choose the folder that holds the music. Ambertune scans it, including the folders inside it, and keeps the library up to "
             + "date as songs are added or removed.",
    };

    /// <summary>Opens the profile.</summary>
    [RelayCommand]
    private void Open(ProfileTile tile) => Finish(tile.Profile);

    [RelayCommand]
    private void StartNewProfile()
    {
        NewName = "";
        NameProblem = null;
        NewColor = Colors.FirstOrDefault(c => c.Hex == ProfileStore.FreeColor(_folders.Select(f => f.Profile).ToList())) ?? Colors[0];
        NewFolder = null;
        FolderProblem = null;
        FolderWarning = null;
        Show(PickerPage.NewName);
    }

    [RelayCommand]
    private void Next()
    {
        NameProblem = ProfileStore.CheckName(NewName, _folders.Select(f => f.Profile));
        if (NameProblem is null)
        {
            Show(PickerPage.NewFolder);
        }
    }

    /// <summary>Back a page (from the name, to the profiles; there's no going back while there are none).</summary>
    [RelayCommand]
    private void Back()
    {
        if (Page == PickerPage.NewFolder)
        {
            Show(PickerPage.NewName);
        }
        else if (Page == PickerPage.NewName && HasProfiles)
        {
            Show(PickerPage.Profiles);
        }
    }

    [RelayCommand]
    private void ChooseFolder()
    {
        if (Dialogs.PickFolder(NewFolder) is not { } folder)
        {
            return;
        }

        NewFolder = folder;
        FolderProblem = null;
        FolderWarning = FolderSharing.Describe(FolderSharing.With(folder, _folders));
    }

    [RelayCommand]
    private void Create()
    {
        if (ProfileStore.CheckName(NewName, _store.GetAll()) is { } problem)
        {
            NameProblem = problem;
            Show(PickerPage.NewName);
            return;
        }

        if (NewFolder is not { } folder)
        {
            FolderProblem = "Choose the folder with the music first.";
            return;
        }

        Profile profile;
        try
        {
            profile = _store.Create(NewName, _now(), NewColor.Hex);
            ProfileStore.SetMusicFolder(profile, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("A new profile couldn't be made.", ex);
            FolderProblem = $"The profile couldn't be made: {ex.Message}";
            return;
        }

        Log.Info($"Made the profile \"{profile.Name}\" ({profile.Id}).");
        Finish(profile);
    }

    /// <summary>Renames the profile (asking for the new name).</summary>
    public void Rename(ProfileTile tile)
    {
        var others = _store.GetAll().Where(p => p.Id != tile.Profile.Id).ToList();
        var name = Dialogs.AskName("Rename profile", $"A new name for \"{tile.Name}\".", tile.Name, text => ProfileStore.CheckName(text, others));
        if (name is null)
        {
            return;
        }

        if (_store.Rename(tile.Profile, name) is { } problem)
        {
            Error = problem;
            return;
        }

        tile.Name = tile.Profile.Name;
        Error = null;
        OnPropertyChanged(nameof(Intro));
    }

    /// <summary>Gives the profile a picture (a square from the middle of the one chosen).</summary>
    public void ChangePicture(ProfileTile tile)
    {
        if (Dialogs.PickPicture() is { } path)
        {
            SetPicture(tile, new PictureSource(path, null));
        }
    }

    /// <summary>Gives the profile the picture on the clipboard (as for songs, albums and artists).</summary>
    public void PastePicture(ProfileTile tile)
    {
        if (Dialogs.ClipboardPicture() is { } picture)
        {
            SetPicture(tile, picture);
        }
        else
        {
            Error = NoPictureOnClipboard;
        }
    }

    /// <summary>What "Paste image" says when the clipboard has no picture.</summary>
    public const string NoPictureOnClipboard = "The clipboard doesn't contain a picture. Copy one first (for example from a web page).";

    private void SetPicture(ProfileTile tile, PictureSource picture)
    {
        try
        {
            var (image, extension) = CoverImages.MakeProfilePicture(picture.Data ?? CoverImages.ReadFile(picture.FilePath!));
            _store.SetPicture(tile.Profile, image, extension);
            tile.Picture = ProfileTile.LoadPicture(ProfileStore.PicturePath(tile.Profile));
            Error = null;
        }
        catch (CoverImageException ex)
        {
            Error = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("A profile picture couldn't be saved.", ex);
            Error = $"The picture couldn't be saved: {ex.Message}";
        }
    }

    public void RemovePicture(ProfileTile tile)
    {
        try
        {
            _store.RemovePicture(tile.Profile);
            tile.Picture = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"The picture couldn't be removed: {ex.Message}";
        }
    }

    /// <summary>Deletes the profile after asking: its Ambertune data goes to the Recycle Bin; its music stays.</summary>
    public void Delete(ProfileTile tile)
    {
        if (!Dialogs.Confirm($"Delete \"{tile.Name}\"?",
                "Its likes, playlists, play history, pictures and settings go to the Recycle Bin. Its music files stay where they are.",
                "Delete profile"))
        {
            return;
        }

        try
        {
            _store.Delete(tile.Profile, Dialogs.RecycleFolder);
            Log.Info($"Deleted the profile \"{tile.Name}\" ({tile.Profile.Id}).");
            Error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"The profile \"{tile.Name}\" couldn't be deleted.", ex);
            Error = $"\"{tile.Name}\" couldn't be deleted: {ex.Message}";
        }

        Reload();
        if (HasProfiles)
        {
            Show(PickerPage.Profiles);
        }
        else
        {
            StartNewProfile();
        }
    }

    partial void OnNewNameChanged(string value)
    {
        // A name another profile has shows at once; an empty one only on going on.
        NameProblem = value.Trim().Length == 0 ? null : ProfileStore.CheckName(value, _folders.Select(f => f.Profile));
    }

    private void Finish(Profile profile)
    {
        Chosen = profile;
        Done?.Invoke(this, EventArgs.Empty);
    }

    private void Show(PickerPage page)
    {
        Page = page;
        PageShown?.Invoke(this, EventArgs.Empty);
    }

    private void Reload()
    {
        var all = _store.GetAll();
        var last = all.Count > 0 ? ProfileStartup.Last(all, _store.LoadState()) : null;
        var now = _now();
        Tiles.Clear();
        _folders = [];
        LastTile = null;
        foreach (var profile in all)
        {
            var summary = ProfileStore.ReadSummary(profile);
            _folders.Add((profile, summary.MusicFolder));
            var tile = new ProfileTile(profile, summary, now);
            Tiles.Add(tile);
            if (profile.Id == last?.Id)
            {
                LastTile = tile;
            }
        }

        Tiles.Add(new NewProfileTile());
        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(Intro));
    }

    private static readonly string[] ColorNames = ["Accent colour", "Blue", "Red", "Green", "Purple", "Orange", "Teal", "Pink"];
}

/// <summary>A profile's tile in the picker.</summary>
public sealed partial class ProfileTile : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Initial), nameof(MoreName))]
    private string _name;

    [ObservableProperty]
    private ImageSource? _picture;

    public ProfileTile(Profile profile, ProfileSummary summary, DateTime nowUtc)
    {
        Profile = profile;
        _name = profile.Name;
        _picture = LoadPicture(ProfileStore.PicturePath(profile));
        ColorBrush = BrushOf(profile.Color);
        MusicFolder = summary.MusicFolder;
        (FolderName, SongsText, FolderText) = DescribeFolder(summary);
        OpenedText = Opened(profile.LastOpenedUtc, nowUtc);
    }

    public Profile Profile { get; }

    public string Initial => InitialOf(Name);

    public Brush ColorBrush { get; }

    public string? MusicFolder { get; }

    /// <summary>The music folder's name with a "\" in front, so it reads as a folder ("\Music"); or "No music folder yet".</summary>
    public string FolderName { get; }

    /// <summary>"1,234 songs", after the folder's name (empty when the library couldn't be read).</summary>
    public string SongsText { get; }

    /// <summary>"Music folder: Music, 1,234 songs" (what screen readers hear; the tile trims the name before the count).</summary>
    public string FolderText { get; }

    /// <summary>"Opened today", "Opened 3 days ago", "Not opened yet".</summary>
    public string OpenedText { get; }

    /// <summary>The name of its ⋯ button (for screen readers).</summary>
    public string MoreName => $"More for {Name}";

    /// <summary>The first letter of a name (or "?"), as a capital.</summary>
    public static string InitialOf(string name)
    {
        var text = name.Trim();
        return text.Length == 0 ? "?" : StringInfo.GetNextTextElement(text).ToUpper(CultureInfo.CurrentCulture);
    }

    public static Brush BrushOf(string hex)
    {
        var brush = new SolidColorBrush(ProfileStore.IsColor(hex) ? (Color)ColorConverter.ConvertFromString(hex) : Colors.Gray);
        brush.Freeze();
        return brush;
    }

    /// <summary>A profile's picture, read whole (so the file isn't held); null when there's none or it can't be read.</summary>
    public static ImageSource? LoadPicture(string? path)
    {
        if (path is null)
        {
            return null;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache | BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 256;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or InvalidOperationException)
        {
            Log.Warn($"The profile picture '{path}' couldn't be read.", ex);
            return null;
        }
    }

    public static string Opened(DateTime? lastUtc, DateTime nowUtc)
    {
        if (lastUtc is not { } last)
        {
            return "Not opened yet";
        }

        var days = (nowUtc.ToLocalTime().Date - last.ToLocalTime().Date).Days;
        return days switch
        {
            <= 0 => "Opened today",
            1 => "Opened yesterday",
            < 7 => $"Opened {days} days ago",
            _ => "Opened " + last.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture),
        };
    }

    private static (string Folder, string Songs, string Spoken) DescribeFolder(ProfileSummary summary)
    {
        if (string.IsNullOrWhiteSpace(summary.MusicFolder))
        {
            return ("No music folder yet", "", "No music folder yet");
        }

        var trimmed = Path.TrimEndingDirectorySeparator(summary.MusicFolder);
        var folder = Path.GetFileName(trimmed) is { Length: > 0 } name ? name : trimmed;
        var songs = summary.Songs switch
        {
            null => "",
            0 => "no songs yet",
            1 => "1 song",
            var n => $"{n:N0} songs",
        };
        return (MainViewModel.FolderLabel(folder)!, songs, $"Music folder: {folder}" + (songs.Length > 0 ? $", {songs}" : ""));
    }
}

/// <summary>The tile that starts a new profile.</summary>
public sealed class NewProfileTile;

/// <summary>A colour a profile can have.</summary>
public sealed class ColorChoice(string hex, string name)
{
    public string Hex { get; } = hex;

    /// <summary>For screen readers ("Blue").</summary>
    public string Name { get; } = name;

    public Brush Brush { get; } = ProfileTile.BrushOf(hex);

    public override string ToString() => Name;
}
