using CommunityToolkit.Mvvm.ComponentModel;
using Ambertune.Core.Settings;

namespace Ambertune.App.ViewModels;

/// <summary>
/// What the mini player shows (each part can be hidden, which makes it smaller) and how see-through its background is.
/// Changed from its right-click menu; remembered in the settings.
/// </summary>
public sealed partial class MiniPlayerOptions : ObservableObject
{
    /// <summary>The background transparencies the menu offers (0 = solid).</summary>
    public static readonly IReadOnlyList<double> Transparencies = [0, 0.25, 0.5, 0.75];

    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private bool _loaded;

    [ObservableProperty]
    private bool _showCover;

    [ObservableProperty]
    private bool _showArtist;

    [ObservableProperty]
    private bool _showLike;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeInTopRow), nameof(VolumeInBottomRow))]
    private bool _showVolume;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeInTopRow), nameof(VolumeInBottomRow))]
    private bool _showPosition;

    [ObservableProperty]
    private bool _showControls;

    [ObservableProperty]
    private bool _fullNames;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackgroundOpacity))]
    private double _transparency;

    public MiniPlayerOptions(AppSettings settings, SettingsStore store)
    {
        _settings = settings;
        _store = store;
        ShowCover = settings.MiniPlayerShowCover;
        ShowArtist = settings.MiniPlayerShowArtist;
        ShowLike = settings.MiniPlayerShowLike;
        ShowVolume = settings.MiniPlayerShowVolume;
        ShowPosition = settings.MiniPlayerShowPosition;
        ShowControls = settings.MiniPlayerShowControls;
        FullNames = settings.MiniPlayerFullNames;
        Transparency = Nearest(settings.MiniPlayerTransparency);
        _loaded = true;
    }

    /// <summary>Takes the values from the settings again (a restore brought settings back).</summary>
    public void Reload()
    {
        _loaded = false;
        ShowCover = _settings.MiniPlayerShowCover;
        ShowArtist = _settings.MiniPlayerShowArtist;
        ShowLike = _settings.MiniPlayerShowLike;
        ShowVolume = _settings.MiniPlayerShowVolume;
        ShowPosition = _settings.MiniPlayerShowPosition;
        ShowControls = _settings.MiniPlayerShowControls;
        FullNames = _settings.MiniPlayerFullNames;
        Transparency = Nearest(_settings.MiniPlayerTransparency);
        _loaded = true;
    }

    /// <summary>The background's opacity (the song and the buttons stay solid).</summary>
    public double BackgroundOpacity => 1 - Transparency;

    /// <summary>The volume button sits next to the position bar; without the bar, next to the other buttons.</summary>
    public bool VolumeInBottomRow => ShowVolume && ShowPosition;

    public bool VolumeInTopRow => ShowVolume && !ShowPosition;

    /// <summary>The menu's offered transparency closest to <paramref name="value"/>.</summary>
    public static double Nearest(double value) =>
        double.IsFinite(value) ? Transparencies.MinBy(t => Math.Abs(t - value)) : 0;

    partial void OnShowCoverChanged(bool value) => Save(() => _settings.MiniPlayerShowCover = value);

    partial void OnShowArtistChanged(bool value) => Save(() => _settings.MiniPlayerShowArtist = value);

    partial void OnShowLikeChanged(bool value) => Save(() => _settings.MiniPlayerShowLike = value);

    partial void OnShowVolumeChanged(bool value) => Save(() => _settings.MiniPlayerShowVolume = value);

    partial void OnShowPositionChanged(bool value) => Save(() => _settings.MiniPlayerShowPosition = value);

    partial void OnShowControlsChanged(bool value) => Save(() => _settings.MiniPlayerShowControls = value);

    partial void OnFullNamesChanged(bool value) => Save(() => _settings.MiniPlayerFullNames = value);

    partial void OnTransparencyChanged(double value) => Save(() => _settings.MiniPlayerTransparency = value);

    private void Save(Action apply)
    {
        apply();
        if (_loaded)
        {
            _store.Save(_settings);
        }
    }
}
