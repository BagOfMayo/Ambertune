namespace Ambertune.Core.Playback;

/// <summary>Low-level audio output for one track at a time. Use from one (UI) thread.</summary>
public interface IAudioEngine : IDisposable
{
    /// <summary>Raised on the creating thread when the loaded track plays to its end.</summary>
    event EventHandler? TrackEnded;

    /// <summary>Raised on the creating thread when playback fails mid-track (e.g. decode or device error).</summary>
    event EventHandler<Exception>? PlaybackFailed;

    /// <summary>
    /// Raised on the creating thread when the track ended and the one given to <see cref="PrepareNext"/> went on
    /// without a gap (its file path). <see cref="TrackEnded"/> isn't raised then.
    /// </summary>
    event EventHandler<string>? ContinuedToNext;

    /// <summary>"Skip silence between songs": tracks play from where their sound starts to where it ends.</summary>
    bool SkipSilence { get; set; }

    /// <summary>"Skip loud clicks at the start and end": a short loud burst at either end of a song isn't played.</summary>
    bool SkipSpikes { get => false; set { } }

    /// <summary>How quiet counts as silence, in dBFS (<see cref="SilenceLevel"/>).</summary>
    int SilenceLevelDb { get; set; }

    /// <summary>
    /// "Count Ambertune's and Windows' volume": the level is what comes out of the speakers, so with Ambertune, the song
    /// or Windows turned down, louder parts of the file count as silence too (<see cref="SilenceLevel.Heard"/>).
    /// </summary>
    bool SilenceFollowsVolume { get => false; set { } }

    bool IsLoaded { get; }

    TimeSpan Position { get; }

    TimeSpan Duration { get; }

    /// <summary>Output amplitude, 0..1.</summary>
    float Volume { get; set; }

    /// <summary>
    /// Volume normalization for the loaded track (a factor, 1 = as recorded). Applied at once to a track that is being
    /// loaded; while it plays, a change fades in. A limiter keeps a boosted song from clipping.
    /// </summary>
    float Gain { get; set; }

    /// <summary>
    /// Opens a file; decoder setup runs on a background thread. Returns false if a newer
    /// <see cref="LoadAsync"/> or <see cref="Unload"/> superseded this call. Throws if the file can't be played.
    /// </summary>
    Task<bool> LoadAsync(string filePath);

    /// <summary>
    /// The track to play when the loaded one ends: it's opened ahead and follows with no gap (null: none). A
    /// <see cref="LoadAsync"/> of that file uses it too. Cleared when another track is loaded.
    /// </summary>
    void PrepareNext(string? filePath, float gain);

    /// <summary>
    /// Crossfade into the prepared next song: the current one fades out over this long while the next fades in
    /// (zero: one right after the other). Only when the song ends by itself.
    /// </summary>
    TimeSpan NextCrossfade
    {
        get => TimeSpan.Zero;
        set { }
    }

    void Play();

    void Pause();

    void Seek(TimeSpan position);

    /// <summary>Stops output and releases the current file.</summary>
    void Unload();
}
