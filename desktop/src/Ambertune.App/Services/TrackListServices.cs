using Ambertune.Core.Playback;

namespace Ambertune.App.Services;

/// <summary>Services every page that lists songs or albums needs, bundled to keep constructors short.</summary>
public sealed record TrackListServices(
    PlayerService Player,
    LibraryBrowser Browser,
    NavigationService Navigation,
    NotificationService Notifications,
    SongActions Actions,
    UndoActions Undo);
