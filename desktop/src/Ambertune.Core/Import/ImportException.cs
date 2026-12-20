namespace Ambertune.Core.Import;

/// <summary>Why converting a video, or downloading FFmpeg, failed.</summary>
public enum ImportFailure
{
    /// <summary>No music folder is chosen, or it isn't there (a disconnected drive).</summary>
    NoMusicFolder,

    /// <summary>The song couldn't be written into the music folder (disk full, no permission...).</summary>
    SaveFailed,

    /// <summary>The video file isn't there any more.</summary>
    SourceMissing,

    /// <summary>The video has no sound track.</summary>
    NoAudio,

    /// <summary>The sound couldn't be read: a damaged or protected file, or a format the converter can't decode.</summary>
    Unreadable,

    /// <summary>A helper program (FFmpeg) couldn't be started.</summary>
    ToolMissing,

    /// <summary>No internet connection while downloading FFmpeg.</summary>
    NoConnection,

    /// <summary>Downloading or checking FFmpeg failed for another reason.</summary>
    ToolFailed,
}

/// <summary>A conversion or a download failed; <see cref="Exception.Message"/> is a complete sentence for the user.</summary>
public sealed class ImportException(ImportFailure reason, string message, Exception? inner = null) : Exception(message, inner)
{
    public ImportFailure Reason { get; } = reason;

    /// <summary>Trying again later may work (unlike, say, a private video).</summary>
    public bool CanRetry => Reason is not (ImportFailure.NoAudio or ImportFailure.SourceMissing);
}
