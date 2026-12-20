using System.Windows;
using System.Windows.Threading;
using Ambertune.Core.Library;
using Ambertune.Core.Playback;

namespace Ambertune.App.Services;

/// <summary>
/// Keeps smart playlists up to date: when songs come, go or change (tags, ratings), likes change or a play is counted,
/// every smart playlist is filled again from its rules, once, when the UI thread is free (a scan's many changes make
/// one refresh). Once an hour too, for rules like "added in the last 30 days" that change with time alone. Time played
/// grows while a song plays: playlists that use it are filled again at most once a minute meanwhile.
/// </summary>
public sealed class SmartPlaylistUpdates
{
    private readonly PlaylistService _playlists;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _hourly;
    private bool _pending;
    private DateTime _listenedRefresh = DateTime.MinValue;

    public SmartPlaylistUpdates(PlaylistService playlists, LibraryService library, LikeService likes, TagEditService tags, PlayHistoryService history)
    {
        _playlists = playlists;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        playlists.PlayStats = () => SmartPlaylistEngine.StatsFrom(history.Plays, history.ShortListens);

        library.Changed += (_, _) => Schedule();
        library.HiddenChanged += (_, _) => Schedule();
        library.TrackRenamed += (_, _) => Schedule();
        likes.Changed += (_, _) => Schedule();
        tags.Saved += (_, _) => Schedule(); // song info and star ratings
        history.Changed += (_, _) => Schedule();
        history.Listening += (_, _) =>
        {
            var now = DateTime.UtcNow;
            if (now - _listenedRefresh >= TimeSpan.FromMinutes(1)
                && playlists.Playlists.Any(p => p.Rules is { } rules && SmartPlaylistEngine.UsesTimePlayed(rules)))
            {
                _listenedRefresh = now;
                Schedule();
            }
        };

        _hourly = new DispatcherTimer(TimeSpan.FromHours(1), DispatcherPriority.Background, (_, _) => Schedule(), _dispatcher);
        _hourly.Start();
    }

    /// <summary>Fills the smart playlists again soon (several calls in a row: once).</summary>
    public void Schedule()
    {
        if (_pending)
        {
            return;
        }

        _pending = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _pending = false;
            _playlists.RefreshSmart();
        });
    }
}
