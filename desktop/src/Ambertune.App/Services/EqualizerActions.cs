using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Views;
using Ambertune.Core;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;
using Ambertune.Core.Settings;

namespace Ambertune.App.Services;

/// <summary>
/// The equalizer (and mono): the settings for every song, and songs' own settings, which are used instead while those
/// songs play. Opens the equalizer from the player bar (for the song that's playing) or from a song's mark in a list,
/// saves what's chosen, and lights the player bar's button while the sound is changed.
/// </summary>
public sealed partial class EqualizerActions : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly SongSoundService _songs;
    private readonly PlayerService _player;
    private readonly NotificationService _notifications;
    private EqualizerRequest? _editing;

    public EqualizerActions(Equalizer equalizer, AppSettings settings, SettingsStore store, SongSoundService songs, PlayerService player,
        NotificationService notifications)
    {
        Equalizer = equalizer;
        _settings = settings;
        _store = store;
        _songs = songs;
        _player = player;
        _notifications = notifications;
        equalizer.Changed += (_, _) => RaiseStateChanged();
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerService.CurrentTrack))
            {
                ApplyForCurrentSong(); // the next song may have its own settings, or go back to the ones for every song
            }
        };
        songs.Changed += (_, track) =>
        {
            if (ReferenceEquals(track, player.CurrentTrack))
            {
                ApplyForCurrentSong();
            }
        };
    }

    public Equalizer Equalizer { get; }

    /// <summary>The main window shows the equalizer panel for this (it calls <see cref="EqualizerRequest.Done"/> when closed).</summary>
    public event EventHandler<EqualizerRequest>? PanelRequested;

    /// <summary>The main window closes the panel without saving.</summary>
    public event EventHandler? PanelCloseRequested;

    /// <summary>The equalizer panel is open.</summary>
    public bool IsEditing => _editing is not null;

    /// <summary>The sound is changed (equalizer or mono on): the player bar's button lights up.</summary>
    public bool IsOn => Equalizer.Enabled || Equalizer.Mono;

    /// <summary>The song that's playing has its own settings.</summary>
    public bool IsSongsOwn => _songs.For(_player.CurrentTrack) is not null;

    /// <summary>"Equalizer: Rock · mono (this song's own)", "Equalizer (off)".</summary>
    public string ToolTip
    {
        get
        {
            var settings = Equalizer.Settings;
            var text = settings.EqualizerOn || settings.Mono ? $"Equalizer: {settings.Describe()}" : "Equalizer (off)";
            return IsSongsOwn ? text + " · this song's own settings" : text;
        }
    }

    /// <summary>Reads which songs have their own settings (at start, before the library, so lists show the marks at once).</summary>
    public Task LoadSongsAsync() => _songs.LoadAsync();

    /// <summary>Takes the settings for every song from the app settings (at start, before any song plays).</summary>
    public static void Apply(Equalizer equalizer, AppSettings settings) => equalizer.Apply(settings.Sound);

    /// <summary>The settings may have changed (restored from a backup): the song that's playing follows.</summary>
    public void ApplySettings() => ApplyForCurrentSong();

    /// <summary>"Rock · mono", for a song mark's tooltip.</summary>
    public string Describe(Track track) => _songs.For(track)?.Describe() ?? "";

    /// <summary>The song's own settings, or the ones for every song.</summary>
    public SoundSettings SettingsFor(Track? track) => _songs.For(track) ?? _settings.Sound;

    /// <summary>The player bar's button: the equalizer for the song that's playing (again: closes it without saving).</summary>
    [RelayCommand]
    private void Open()
    {
        if (_editing is not null)
        {
            PanelCloseRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Edit(_player.CurrentTrack);
    }

    /// <summary>
    /// Opens the equalizer for <paramref name="song"/> (the song that's playing, or one whose mark was clicked; none:
    /// the settings for every song). Changes are heard at once when it's the song that's playing.
    /// </summary>
    public void Edit(Track? song)
    {
        var live = song is null || ReferenceEquals(song, _player.CurrentTrack);
        var equalizer = live ? Equalizer : new Equalizer();
        if (!live)
        {
            equalizer.Apply(SettingsFor(song));
        }

        if (_editing is not null)
        {
            PanelCloseRequested?.Invoke(this, EventArgs.Empty); // the one open now is cancelled first
            _editing = null;
        }

        var hadOwn = _songs.For(song) is not null;
        EqualizerRequest? request = null;
        request = new EqualizerRequest(equalizer, song, hadOwn, live, choice => Finish(request!, choice));
        if (PanelRequested is null)
        {
            return; // no main window to show it in
        }

        _editing = request;
        RaiseStateChanged();
        PanelRequested.Invoke(this, request);
    }

    // The panel closed: stores what was chosen.
    private void Finish(EqualizerRequest request, EqualizerChoice choice)
    {
        if (ReferenceEquals(_editing, request))
        {
            _editing = null;
        }

        var (equalizer, song, hadOwn) = (request.Equalizer, request.Song, request.SongHasOwn);
        switch (choice)
        {
            case EqualizerChoice.ForEverySong:
                SaveForEverySong(equalizer.Settings);
                if (song is not null && hadOwn)
                {
                    _songs.Remove(song); // it follows the settings for every song again
                }

                break;
            case EqualizerChoice.ForThisSong when song is not null:
                _songs.Set(song, equalizer.Settings);
                break;
            case EqualizerChoice.RemoveSongsOwn when song is not null:
                _songs.Remove(song);
                _notifications.Show($"\"{song.Title}\" plays with the equalizer for every song again");
                break;
            default:
                break; // cancelled: the panel put back what was there
        }

        ApplyForCurrentSong();
    }

    private void SaveForEverySong(SoundSettings sound)
    {
        _settings.EqualizerEnabled = sound.EqualizerOn;
        _settings.EqualizerGains = Enumerable.Range(0, 10).Select(sound.Gain).ToArray();
        _settings.EqualizerMono = sound.Mono;
        try
        {
            _store.Save(_settings);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Warn("Saving the equalizer failed.", ex);
        }
    }

    private void ApplyForCurrentSong()
    {
        if (_editing is { Live: true })
        {
            RaiseStateChanged(); // the panel is changing the player's equalizer: what's saved is applied when it closes
            return;
        }

        var wanted = SettingsFor(_player.CurrentTrack);
        if (!Equalizer.Settings.Matches(wanted))
        {
            Equalizer.Apply(wanted);
        }

        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(IsSongsOwn));
        OnPropertyChanged(nameof(ToolTip));
        OnPropertyChanged(nameof(IsEditing));
    }
}
