using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Converters;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>One album's page: cover, details and tracklist. Shown inside the Albums and Artists pages.</summary>
public sealed partial class AlbumDetailViewModel : TrackListViewModel
{
    private readonly Action _goBack;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(OpenArtistCommand))]
    private AlbumGroup _album = null!;

    public AlbumDetailViewModel(AlbumGroup album, TrackListServices services, Action goBack)
        : base(services)
    {
        _goBack = goBack;
        Album = album;
    }

    public string Summary
    {
        get
        {
            var songs = Album.Tracks.Count == 1 ? "1 song" : $"{Album.Tracks.Count} songs";
            var length = TimeFormat.FormatLong(Album.Duration);
            return Album.Year > 0 ? $"{Album.Year} · {songs}, {length}" : $"{songs}, {length}";
        }
    }

    public override IReadOnlyList<Track> GetPlayContext() => Album.Tracks;

    [RelayCommand]
    private void Back() => _goBack();

    [RelayCommand(CanExecute = nameof(CanOpenArtist))]
    private void OpenArtist() => Navigation.ShowArtist(Album.Artist);

    private bool CanOpenArtist() => Browser.Index.FindArtist(Album.Artist) is not null;
}
