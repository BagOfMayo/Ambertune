using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>
/// Base for pages that list songs. Playing a song queues the whole list in its displayed order; the shared song
/// menu (<see cref="Controls.TrackDataGrid"/>) uses <see cref="Actions"/> for queueing, playlists and navigation.
/// </summary>
public abstract partial class TrackListViewModel : ObservableObject
{
    protected TrackListViewModel(TrackListServices services) => Services = services;

    public PlayerService Player => Services.Player;

    public SongActions Actions => Services.Actions;

    protected TrackListServices Services { get; }

    protected LibraryBrowser Browser => Services.Browser;

    protected NavigationService Navigation => Services.Navigation;

    /// <summary>The songs this page shows, in display order.</summary>
    public abstract IReadOnlyList<Track> GetPlayContext();

    /// <summary>
    /// A song to scroll to and select once the list shows (the player bar's song name or "Go to album" opened this
    /// page for it). The list clears it when it has done so.
    /// </summary>
    [ObservableProperty]
    private Track? _revealTrack;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayTrackAsync(Track? track)
    {
        if (track is null)
        {
            return Task.CompletedTask;
        }

        var context = GetPlayContext();
        var index = IndexOf(context, track);
        return index >= 0 ? Player.PlayAsync(context, index) : Player.PlayAsync([track]);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayAllAsync()
    {
        var context = GetPlayContext();
        if (context.Count == 0)
        {
            return Task.CompletedTask;
        }

        Player.Shuffle = false;
        return Player.PlayAsync(context, 0);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShuffleAllAsync()
    {
        var context = GetPlayContext();
        if (context.Count == 0)
        {
            return Task.CompletedTask;
        }

        Player.Shuffle = true;
        return Player.PlayAsync(context, Random.Shared.Next(context.Count));
    }

    private static int IndexOf(IReadOnlyList<Track> tracks, Track track)
    {
        for (var i = 0; i < tracks.Count; i++)
        {
            if (ReferenceEquals(tracks[i], track))
            {
                return i;
            }
        }

        return -1;
    }
}
