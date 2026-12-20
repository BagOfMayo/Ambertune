using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ambertune.App.ViewModels;
using Ambertune.Core;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;
using Windows.Media;
using Windows.Storage.Streams;

namespace Ambertune.App.Services;

/// <summary>
/// Windows' own media controls: the keyboard's media keys work while Ambertune is in the background, and the volume
/// pop-up and the lock screen show the song, its cover, play/pause, previous and next (on Windows 11 also the position,
/// shuffle and repeat). Use from the UI thread.
/// </summary>
public sealed class WindowsMediaControls : IDisposable
{
    private readonly NowPlayingViewModel _nowPlaying;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timelineTimer;
    private SystemMediaTransportControls? _controls;
    private Track? _shownTrack;
    private int _coverRequest;

    public WindowsMediaControls(NowPlayingViewModel nowPlaying)
    {
        _nowPlaying = nowPlaying;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _timelineTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _timelineTimer.Tick += (_, _) => UpdateTimeline();
    }

    /// <summary>Windows' media controls are connected (so the media keys arrive through them, not as key presses).</summary>
    public bool IsActive => _controls is not null;

    private PlayerService Player => _nowPlaying.Player;

    /// <summary>Connects to Windows for <paramref name="window"/> (Ambertune's main window). Without it, the app still works.</summary>
    public void Attach(Window window)
    {
        if (_controls is not null)
        {
            return;
        }

        try
        {
            var handle = new WindowInteropHelper(window).EnsureHandle();
            var controls = SystemMediaTransportControlsInterop.GetForWindow(handle);
            controls.IsEnabled = true;
            controls.IsPlayEnabled = true;
            controls.IsPauseEnabled = true;
            controls.IsNextEnabled = true;
            controls.IsPreviousEnabled = true;
            controls.IsStopEnabled = false;
            controls.ButtonPressed += OnButtonPressed;
            controls.PlaybackPositionChangeRequested += OnPositionChangeRequested;
            controls.ShuffleEnabledChangeRequested += OnShuffleChangeRequested;
            controls.AutoRepeatModeChangeRequested += OnRepeatChangeRequested;
            _controls = controls;
        }
        catch (Exception ex)
        {
            // Any failure here (an old or stripped-down Windows) only costs these extras.
            Log.Warn("Windows' media controls aren't available; the media keys work while Ambertune is in front.", ex);
            return;
        }

        Player.PropertyChanged += OnPlayerChanged;
        ShowTrack();
        UpdateStatus();
        UpdateModes();
        _timelineTimer.Start();
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.CurrentTrack):
                ShowTrack();
                UpdateTimeline();
                break;
            case nameof(PlayerService.State):
                UpdateStatus();
                UpdateTimeline();
                break;
            case nameof(PlayerService.Duration):
                UpdateTimeline();
                break;
            case nameof(PlayerService.Shuffle):
            case nameof(PlayerService.Repeat):
                UpdateModes();
                break;
        }
    }

    // A song's title, artist or cover changed while it plays (edited or a new cover).
    private void OnShownTrackChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Track.Title) or nameof(Track.Artist) or nameof(Track.Album) or nameof(Track.AlbumArtist)
            or nameof(Track.CoverId))
        {
            ShowTrack();
        }
    }

    private void ShowTrack()
    {
        if (_controls is null)
        {
            return;
        }

        var track = Player.CurrentTrack;
        if (!ReferenceEquals(track, _shownTrack))
        {
            if (_shownTrack is not null)
            {
                _shownTrack.PropertyChanged -= OnShownTrackChanged;
            }

            _shownTrack = track;
            if (track is not null)
            {
                track.PropertyChanged += OnShownTrackChanged;
            }
        }

        var updater = _controls.DisplayUpdater;
        if (track is null)
        {
            updater.ClearAll();
            updater.Update();
            return;
        }

        updater.Type = MediaPlaybackType.Music;
        var music = updater.MusicProperties;
        music.Title = track.Title;
        music.Artist = track.Artist;
        music.AlbumTitle = track.Album;
        music.AlbumArtist = track.AlbumArtist ?? "";
        music.TrackNumber = (uint)Math.Max(0, track.TrackNumber);
        updater.Update();
        _ = ShowCoverAsync(track);
    }

    private async Task ShowCoverAsync(Track track)
    {
        var request = ++_coverRequest;
        IRandomAccessStream? stream = null;
        if (track.CoverId is { } coverId && await CoverImageCache.LoadAsync(coverId, 300) is BitmapSource image)
        {
            try
            {
                var bytes = await Task.Run(() =>
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using var memory = new MemoryStream();
                    encoder.Save(memory);
                    return memory.ToArray();
                });
                var buffer = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(buffer))
                {
                    writer.WriteBytes(bytes);
                    await writer.StoreAsync();
                    writer.DetachStream();
                }

                buffer.Seek(0);
                stream = buffer;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException
                                           or System.Runtime.InteropServices.COMException)
            {
                Log.Warn("Could not give Windows the song's cover.", ex);
            }
        }

        if (request != _coverRequest || _controls is null || !ReferenceEquals(track, Player.CurrentTrack))
        {
            stream?.Dispose();
            return; // another song (or cover) since
        }

        _controls.DisplayUpdater.Thumbnail = stream is null ? null : RandomAccessStreamReference.CreateFromStream(stream);
        _controls.DisplayUpdater.Update();
    }

    private void UpdateStatus()
    {
        if (_controls is null)
        {
            return;
        }

        _controls.PlaybackStatus = Player.CurrentTrack is null
            ? MediaPlaybackStatus.Closed
            : Player.State switch
            {
                PlayerState.Playing => MediaPlaybackStatus.Playing,
                PlayerState.Paused => MediaPlaybackStatus.Paused,
                _ => MediaPlaybackStatus.Stopped,
            };
    }

    private void UpdateModes()
    {
        if (_controls is null)
        {
            return;
        }

        _controls.ShuffleEnabled = Player.Shuffle;
        _controls.AutoRepeatMode = Player.Repeat switch
        {
            RepeatMode.All => MediaPlaybackAutoRepeatMode.List,
            RepeatMode.One => MediaPlaybackAutoRepeatMode.Track,
            _ => MediaPlaybackAutoRepeatMode.None,
        };
    }

    private void UpdateTimeline()
    {
        if (_controls is null || Player.CurrentTrack is null)
        {
            return;
        }

        var end = Player.Duration > TimeSpan.Zero ? Player.Duration : TimeSpan.Zero;
        var position = Player.Position;
        _controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            EndTime = end,
            MaxSeekTime = end,
            Position = position < TimeSpan.Zero ? TimeSpan.Zero : position > end ? end : position,
        });
    }

    // Windows raises these on a thread of its own.
    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        _dispatcher.BeginInvoke(() =>
        {
            ICommand? command = button switch
            {
                SystemMediaTransportControlsButton.Play when !Player.IsPlaying => _nowPlaying.PlayPauseCommand,
                SystemMediaTransportControlsButton.Pause when Player.IsPlaying => _nowPlaying.PlayPauseCommand,
                SystemMediaTransportControlsButton.Next => _nowPlaying.NextCommand,
                SystemMediaTransportControlsButton.Previous => _nowPlaying.PreviousCommand,
                _ => null,
            };
            if (command?.CanExecute(null) == true)
            {
                command.Execute(null);
            }
        });
    }

    private void OnPositionChangeRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        var seconds = args.RequestedPlaybackPosition.TotalSeconds;
        _dispatcher.BeginInvoke(() =>
        {
            _nowPlaying.SeekCommand.Execute(Math.Max(0, seconds));
            UpdateTimeline();
        });
    }

    private void OnShuffleChangeRequested(SystemMediaTransportControls sender, ShuffleEnabledChangeRequestedEventArgs args)
    {
        var shuffle = args.RequestedShuffleEnabled;
        _dispatcher.BeginInvoke(() => Player.Shuffle = shuffle);
    }

    private void OnRepeatChangeRequested(SystemMediaTransportControls sender, AutoRepeatModeChangeRequestedEventArgs args)
    {
        var repeat = args.RequestedAutoRepeatMode switch
        {
            MediaPlaybackAutoRepeatMode.List => RepeatMode.All,
            MediaPlaybackAutoRepeatMode.Track => RepeatMode.One,
            _ => RepeatMode.Off,
        };
        _dispatcher.BeginInvoke(() => Player.Repeat = repeat);
    }

    public void Dispose()
    {
        _timelineTimer.Stop();
        Player.PropertyChanged -= OnPlayerChanged;
        if (_shownTrack is not null)
        {
            _shownTrack.PropertyChanged -= OnShownTrackChanged;
        }

        if (_controls is { } controls)
        {
            _controls = null;
            controls.ButtonPressed -= OnButtonPressed;
            controls.PlaybackPositionChangeRequested -= OnPositionChangeRequested;
            controls.ShuffleEnabledChangeRequested -= OnShuffleChangeRequested;
            controls.AutoRepeatModeChangeRequested -= OnRepeatChangeRequested;
            try
            {
                controls.DisplayUpdater.ClearAll();
                controls.DisplayUpdater.Update();
                controls.IsEnabled = false;
            }
            catch (Exception ex)
            {
                Log.Warn("Disconnecting from Windows' media controls failed.", ex);
            }
        }
    }
}
