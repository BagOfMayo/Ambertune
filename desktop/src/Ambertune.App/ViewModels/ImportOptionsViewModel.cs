using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core.Import;
using Ambertune.Core.Import.Conversion;
using Ambertune.Core.Library;
using Ambertune.Core.Settings;

namespace Ambertune.App.ViewModels;

/// <summary>An MP3 quality choice (a chip on the import pages).</summary>
public sealed partial class QualityChoice(int kbps, ImportOptionsViewModel owner) : ObservableObject
{
    public int Kbps { get; } = kbps;

    public string Label => $"{Kbps} kbps";

    public bool IsSelected
    {
        get => owner.Kbps == Kbps;
        set
        {
            if (value)
            {
                owner.Kbps = Kbps;
            }
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>Shared by both import pages: the MP3 quality, and the folder (inside the music folder) new songs go into.</summary>
public sealed partial class ImportOptionsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly LibraryService _library;
    private readonly IDialogService _dialogs;

    public ImportOptionsViewModel(AppSettings settings, SettingsStore settingsStore, LibraryService library, IDialogService dialogs)
    {
        _settings = settings;
        _settingsStore = settingsStore;
        _library = library;
        _dialogs = dialogs;
        Qualities = [.. new[] { 128, 192, 256, 320 }.Select(k => new QualityChoice(k, this))];
        _library.ScanStateChanged += (_, _) => OnPropertyChanged(nameof(FolderText)); // the music folder may have changed
    }

    public IReadOnlyList<QualityChoice> Qualities { get; }

    public int Kbps
    {
        get => Mp3Quality.Normalize(_settings.Mp3Kbps);
        set
        {
            if (Mp3Quality.Normalize(value) == Kbps)
            {
                return;
            }

            _settings.Mp3Kbps = Mp3Quality.Normalize(value);
            _settingsStore.Save(_settings);
            OnPropertyChanged();
            foreach (var choice in Qualities)
            {
                choice.Refresh();
            }
        }
    }

    private string? MusicFolder => _library.RootFolder ?? _settings.MusicFolder;

    /// <summary>Where new songs are saved, as a full path.</summary>
    public string FolderText => MusicFolder is { } root ? NewSongSaver.ResolveFolder(root, _settings.NewSongsFolder) : "Choose a music folder first";

    [RelayCommand]
    private void ChangeFolder()
    {
        if (MusicFolder is not { } root)
        {
            _dialogs.ShowError("Choose your music folder first: new songs are saved inside it.");
            return;
        }

        var picked = _dialogs.PickFolder("Choose where new songs go (a folder inside your music folder)", FolderText);
        if (picked is null)
        {
            return;
        }

        if (NewSongSaver.RelativeFolder(root, picked) is not { } relative)
        {
            _dialogs.ShowError($"Please choose a folder inside your music folder ({root}), so new songs show up in Ambertune.");
            return;
        }

        _settings.NewSongsFolder = relative.Length == 0 ? null : relative;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(FolderText));
    }

    /// <summary>Call when the music folder changed.</summary>
    public void Refresh() => OnPropertyChanged(nameof(FolderText));
}
