using Ambertune.Core.Models;

namespace Ambertune.Core.Settings;

/// <summary>User preferences persisted to settings.json between launches.</summary>
public sealed class AppSettings
{
    public string? MusicFolder { get; set; }

    /// <summary>Volume slider position, 0..1.</summary>
    public double Volume { get; set; } = 0.8;

    public bool IsMuted { get; set; }

    public bool Shuffle { get; set; }

    public RepeatMode Repeat { get; set; } = RepeatMode.Off;

    public WindowPlacement? Window { get; set; }

    /// <summary>Dark (the default), light, or the same as Windows' app mode.</summary>
    public AppTheme Theme { get; set; } = AppTheme.Dark;

    /// <summary>The accent colour: "" for gold (the default), a preset ("blue"), "windows" (Windows' accent colour) or "#RRGGBB".</summary>
    public string Accent { get; set; } = "";

    /// <summary>
    /// How many days an album's or artist's own picture is kept after the album or artist left the library (in case it
    /// comes back); 0 deletes it right away. Song covers live in the song files and aren't kept.
    /// </summary>
    public int UnusedCoverDays { get; set; } = 30;

    /// <summary>Even out the volume between songs (each song is measured once, in the background).</summary>
    public bool NormalizeLoudness { get; set; } = true;

    /// <summary>The equalizer is on.</summary>
    public bool EqualizerEnabled { get; set; }

    /// <summary>The equalizer's ten bands in dB (32 Hz to 16 kHz); null: all at 0.</summary>
    public double[]? EqualizerGains { get; set; }

    /// <summary>Mono: both ears hear everything (for songs with instruments only on the left or the right).</summary>
    public bool EqualizerMono { get; set; }

    /// <summary>
    /// Global shortcuts the user changed: action name → "Ctrl+Alt+Space" ("" = off). Null: all defaults. Read through
    /// Ambertune.Core.Settings.GlobalShortcuts.For.
    /// </summary>
    public Dictionary<string, string>? GlobalShortcuts { get; set; }

    /// <summary>The sound settings for every song (songs with their own settings use those instead).</summary>
    public Playback.SoundSettings Sound => new(EqualizerEnabled, EqualizerGains ?? new double[10], EqualizerMono);

    /// <summary>At start, put back the queue, the song and the position from last time (paused).</summary>
    public bool ResumePlayback { get; set; } = true;

    /// <summary>
    /// Skip the silence at the end and start of songs, and go on to the next song with no gap (off unless turned on).
    /// </summary>
    public bool SkipSilence { get; set; }

    /// <summary>Leave out a short loud burst (a click, a pop, a split second of noise) at the start or end of songs (on by default).</summary>
    public bool SkipSpikes { get; set; } = true;

    /// <summary>Once a day after starting, ask GitHub whether there's a newer Ambertune (on by default).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>When updates were last checked (null: never).</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>The short tour was shown (once, at the first start; again from the Keyboard shortcuts page).</summary>
    public bool TourSeen { get; set; }

    /// <summary>Show the playing song on Discord ("Listening to Ambertune"), through the Discord app on this PC (off unless turned on).</summary>
    public bool DiscordPresence { get; set; }

    /// <summary>Ambertune's icon in the notification area, with the song as its tooltip and a menu of controls (on by default).</summary>
    public bool ShowTrayIcon { get; set; } = true;

    /// <summary>Closing the window hides Ambertune in the notification area and the music plays on (off by default).</summary>
    public bool CloseToTray { get; set; }

    /// <summary>The "Ambertune is still here" message was shown (the first time it was closed to the notification area).</summary>
    public bool TrayHintShown { get; set; }

    /// <summary>Fade each song into the next over this many seconds, 0 to 12 (0: no crossfade, the default).</summary>
    public int CrossfadeSeconds { get; set; }

    /// <summary>No crossfade between songs of the same album (on by default: live and continuous albums flow on).</summary>
    public bool CrossfadeKeepAlbums { get; set; } = true;

    /// <summary>How quiet counts as silence for <see cref="SkipSilence"/>, in dBFS: -90 to -20 (Playback.SilenceLevel).</summary>
    public int SilenceLevelDb { get; set; } = Playback.SilenceLevel.Default;

    /// <summary>
    /// With <see cref="SkipSilence"/>: count Ambertune's and Windows' volume, so what's too quiet to hear at them counts
    /// as silence too (off unless turned on: then the level is the level in the file).
    /// </summary>
    public bool SilenceFollowsVolume { get; set; }

    /// <summary>
    /// "Use colour from the cover": the switch over all the cover-colour places below (on unless turned off); each keeps
    /// its own tick.
    /// </summary>
    public bool CoverColours { get; set; } = true;

    /// <summary>"Song titles in the accent colour": the switch over its two ticks below (on unless turned off).</summary>
    public bool AccentTitles { get; set; } = true;

    /// <summary>The playing song's row in song lists is in the accent colour.</summary>
    public bool AccentTitlesSongLists { get; set; } = true;

    /// <summary>The title on a song's page is in the accent colour.</summary>
    public bool AccentTitlesSongPage { get; set; } = true;

    /// <summary>The big cover shows on a song's page too (off unless turned on: the page shows the song's cover).</summary>
    public bool BigCoverOnSongPage { get; set; }

    /// <summary>A glow in the playing song's cover colour behind the player bar's cover and on a song's page (on unless turned off).</summary>
    public bool CoverGlow { get; set; } = true;

    /// <summary>The same glow, stronger, at the top of a song's page.</summary>
    public bool CoverGlowSongPage { get; set; } = true;

    /// <summary>The same glow at the top of an album's page.</summary>
    public bool CoverGlowAlbumPage { get; set; } = true;

    /// <summary>The same glow at the top of a playlist's page.</summary>
    public bool CoverGlowPlaylistPage { get; set; } = true;

    /// <summary>The same glow at the top of an artist's page (from their picture).</summary>
    public bool CoverGlowArtistPage { get; set; } = true;

    /// <summary>The same glow, faint, behind the playing song's row in the song lists, playlists and the queue.</summary>
    public bool CoverGlowPlayingSong { get; set; } = true;

    /// <summary>The same glow behind the mini player's cover.</summary>
    public bool CoverGlowMiniPlayer { get; set; } = true;

    /// <summary>A glow in the cover's colour behind the big cover of the song playing.</summary>
    public bool CoverGlowBigCover { get; set; } = true;

    /// <summary>The playlists' icons (top bar, side panel) take the main colour of their cover.</summary>
    public bool TintPlaylistIcons { get; set; } = true;

    /// <summary>The navigation (library tabs, playlists, tools) as a compact bar at the top (the default) instead of the side panel.</summary>
    public bool NavigationOnTop { get; set; } = true;

    /// <summary>The song playing's cover, big, in a column left of the page (on by default).</summary>
    public bool ShowBigCover { get; set; } = true;

    /// <summary>Each song's heart in song lists, playlists and the queue.</summary>
    public bool ShowLikesInLists { get; set; } = true;

    /// <summary>The playing song's heart in the player bar (and under the big cover).</summary>
    public bool ShowLikesInPlayerBar { get; set; } = true;

    /// <summary>The tabs the big cover is turned off on (App.Infrastructure.BigCoverTabs keys: "Songs", "Artists"…); empty: on every tab.</summary>
    public List<string> BigCoverOffTabs { get; set; } = [];

    /// <summary>Song lists show each song's stars, left of its heart.</summary>
    public bool ShowStarsInLists { get; set; } = true;

    /// <summary>The player bar shows the stars of the song playing, right of its heart.</summary>
    public bool ShowStarsInPlayerBar { get; set; } = true;

    /// <summary>Where the mini player was last (only Left and Top are used).</summary>
    public WindowPlacement? MiniPlayerPlacement { get; set; }

    /// <summary>What the mini player shows (right-click it to change); hiding parts makes it smaller.</summary>
    public bool MiniPlayerShowCover { get; set; } = true;

    public bool MiniPlayerShowArtist { get; set; } = true;

    public bool MiniPlayerShowLike { get; set; } = true;

    public bool MiniPlayerShowVolume { get; set; } = true;

    public bool MiniPlayerShowPosition { get; set; } = true;

    /// <summary>The mini player's Previous, Play/Pause and Next buttons.</summary>
    public bool MiniPlayerShowControls { get; set; } = true;

    /// <summary>The mini player shows the whole song name and artist (it widens for them) instead of cutting them off.</summary>
    public bool MiniPlayerFullNames { get; set; }

    /// <summary>How see-through the mini player's background is: 0 (solid) up to 0.75.</summary>
    public double MiniPlayerTransparency { get; set; }

    /// <summary>MP3 bitrate in kbps for songs made from videos (128 to 320).</summary>
    public int Mp3Kbps { get; set; } = 256;

    /// <summary>
    /// Where converted videos are saved: a folder inside the music folder, relative to it.
    /// Empty or null means the music folder itself.
    /// </summary>
    public string? NewSongsFolder { get; set; }

    /// <summary>How "Save and rename" names song files, like "{artist} - {title}" (see FileNamePattern); null = that default.</summary>
    public string? RenamePattern { get; set; }

    /// <summary>When the last backup was made (Settings › Backup and restore shows it), and where it went.</summary>
    public DateTime? LastBackupUtc { get; set; }

    public string? LastBackupPath { get; set; }
}

/// <summary>The app's colors.</summary>
public enum AppTheme
{
    Dark,
    Light,

    /// <summary>Follows Windows' "default app mode" (Settings › Personalization › Colors), also when it changes.</summary>
    System,
}

public sealed class WindowPlacement
{
    public double Left { get; set; }

    public double Top { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public bool IsMaximized { get; set; }
}
