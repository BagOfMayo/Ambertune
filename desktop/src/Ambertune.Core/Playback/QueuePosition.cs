namespace Ambertune.Core.Playback;

/// <summary>Where "Add to queue" puts songs.</summary>
public enum QueuePosition
{
    /// <summary>At the beginning: right after the current song (same as "Play next").</summary>
    Next,

    /// <summary>At the end: after everything already queued.</summary>
    End,

    /// <summary>Mixed in: each song at its own random spot among the upcoming songs.</summary>
    Random,
}
