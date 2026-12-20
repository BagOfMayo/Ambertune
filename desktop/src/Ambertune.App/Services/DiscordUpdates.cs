using System.ComponentModel;
using System.Windows.Threading;
using Ambertune.Core.Discord;
using Ambertune.Core.Playback;
using Ambertune.Core.Settings;

namespace Ambertune.App.Services;

/// <summary>
/// Keeps Discord's "Listening to" in step with the player (when turned on in Settings): the playing song with its time
/// bar; nothing while paused or stopped. A seek moves the time bar (checked every few seconds).
/// </summary>
public sealed class DiscordUpdates : IDisposable
{
    /// <summary>
    /// Ambertune's application id from the Discord Developer Portal (its name, "Ambertune", is what Discord shows). Empty
    /// until it's made: the setting then says so and nothing is sent.
    /// </summary>
    public const string ClientId = "1578153339231670403";

    /// <summary>The pipe names (tests point it at a fake Discord).</summary>
    public static string PipePrefix { get; set; } = "discord-ipc-";

    /// <summary>The application id used (tests set their own).</summary>
    public static string? ClientIdOverride { get; set; }

    private readonly PlayerService _player;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _check;
    private DiscordPresence? _presence;
    private NowListening? _sent;
    private DateTime _sentAt;

    public DiscordUpdates(PlayerService player, AppSettings settings)
    {
        _player = player;
        _settings = settings;
        _check = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _check.Tick += (_, _) => CheckTimeBar();
        player.PropertyChanged += OnPlayerChanged;
        Apply();
    }

    /// <summary>An application id is set, so the setting can be used.</summary>
    public static bool IsAvailable => !string.IsNullOrWhiteSpace(ClientIdOverride ?? ClientId);

    /// <summary>What was last sent (null: nothing showing). For tests.</summary>
    public NowListening? Sent => _sent;

    /// <summary>The settings changed: starts or stops talking to Discord.</summary>
    public void Apply()
    {
        if (_settings.DiscordPresence && IsAvailable)
        {
            _presence ??= new DiscordPresence(ClientIdOverride ?? ClientId, PipePrefix);
            Update();
        }
        else if (_presence is not null)
        {
            _presence.Dispose(); // the pipe closes: Discord clears it
            _presence = null;
            _sent = null;
            _check.Stop();
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.CurrentTrack) or nameof(PlayerService.State) or nameof(PlayerService.IsPlaying))
        {
            Update();
        }
    }

    private void Update()
    {
        if (_presence is null)
        {
            return;
        }

        NowListening? song = null;
        if (_player.IsPlaying && _player.CurrentTrack is { } track)
        {
            song = new NowListening(track.Title, track.Artist, track.Album, _player.Position, _player.Duration > TimeSpan.Zero ? _player.Duration : track.Duration);
        }

        _sent = song;
        _sentAt = DateTime.UtcNow;
        _presence.Show(song);
        if (song is null)
        {
            _check.Stop();
        }
        else
        {
            _check.Start();
        }
    }

    // A seek (or a song whose length was only known once it played): the time bar on Discord would be off by more
    // than two seconds, so it's sent again.
    private void CheckTimeBar()
    {
        if (_sent is not { } sent || !_player.IsPlaying)
        {
            return;
        }

        var expected = sent.Position + (DateTime.UtcNow - _sentAt);
        if (Math.Abs((_player.Position - expected).TotalSeconds) > 2 || (_player.Duration > TimeSpan.Zero && _player.Duration != sent.Duration))
        {
            Update();
        }
    }

    public void Dispose()
    {
        _player.PropertyChanged -= OnPlayerChanged;
        _check.Stop();
        _presence?.Dispose();
        _presence = null;
    }
}
