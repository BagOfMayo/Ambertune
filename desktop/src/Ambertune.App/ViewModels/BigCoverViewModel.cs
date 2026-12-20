using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Converters;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>One "About" line under the big cover: "Plays" — "12 times".</summary>
public sealed record BigCoverFact(string Label, string Value);

/// <summary>
/// What the big cover column shows under the cover of the song playing (Settings › Appearance › Navigation): the song's
/// facts (album, track, year, genre, length, plays, last played, added, file) and a few more songs by its artist, the
/// most played first. The next song in the queue comes from <see cref="QueueViewModel.NextUp"/>.
/// </summary>
public sealed partial class BigCoverViewModel : TrackListViewModel
{
    /// <summary>How many of the artist's other songs show.</summary>
    public const int MoreByShown = 5;

    private readonly PlayHistoryService _history;
    private IReadOnlyList<Track> _allByArtist = [];

    public BigCoverViewModel(TrackListServices services, PlayHistoryService history) : base(services)
    {
        _history = history;
        Player.PropertyChanged += OnPlayerPropertyChanged;
        history.Changed += (_, _) => Refresh();
        history.Listening += (_, _) =>
        {
            if (Player.CurrentTrack is { } song)
            {
                SongFacts.UpdateTimePlayed(Facts, _history.ListenedTo(song)); // goes up while it plays
            }
        };
        Browser.IndexChanged += (_, _) => Refresh();
    }

    /// <summary>Double-clicking one of the artist's songs plays all of them (as listed), from it.</summary>
    public override IReadOnlyList<Track> GetPlayContext() => _allByArtist;

    /// <summary>"About": only the facts that are known.</summary>
    public ObservableCollection<SongFact> Facts { get; } = [];

    /// <summary>Up to <see cref="MoreByShown"/> other songs by the artist, the most played first.</summary>
    public ObservableCollection<Track> MoreBy { get; } = [];

    /// <summary>"More by Daft Punk".</summary>
    [ObservableProperty]
    private string _moreByTitle = "";

    /// <summary>The artist has other songs.</summary>
    [ObservableProperty]
    private bool _hasMoreBy;

    /// <summary>Opens the artist's page ("See all").</summary>
    [RelayCommand]
    private void OpenArtist()
    {
        if (Player.CurrentTrack is { } track)
        {
            Navigation.ShowArtist(LibraryIndex.MainArtist(track));
        }
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerService.CurrentTrack))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        Facts.Clear();
        MoreBy.Clear();
        if (Player.CurrentTrack is not { } song)
        {
            _allByArtist = [];
            HasMoreBy = false;
            return;
        }

        var index = Browser.Index;
        var album = index.WholeAlbumOf(song);
        var plays = MoreByArtist.CountPlays(_history.Plays);
        var culture = CultureInfo.CurrentCulture;

        if (SongFacts.HasAlbum(song))
        {
            Facts.Add(new("Album", song.Album, new RelayCommand(() => Actions.GoToAlbum(song)))); // opens it on the Albums tab
        }

        if (song.TrackNumber > 0)
        {
            Facts.Add(new("Track", SongFacts.TrackText(song, album)));
        }

        if (song.Year > 0)
        {
            Facts.Add(new("Year", song.Year.ToString(culture)));
        }

        if (!string.IsNullOrWhiteSpace(song.Genre))
        {
            Facts.Add(new("Genre", song.Genre.Replace(";", ",")));
        }

        if (song.Duration > TimeSpan.Zero)
        {
            Facts.Add(new("Length", TimeFormat.Format(song.Duration)));
        }

        var (count, _, _, _) = SongFacts.PlaysOf(song, _history.Plays);
        Facts.Add(new("Plays", SongFacts.PlaysText(count)));
        Facts.Add(new(SongFacts.TimePlayedLabel, SongFacts.ListenedText(_history.ListenedTo(song))));
        if (song.DateAddedUtcTicks > 0)
        {
            Facts.Add(new("Added", SongFacts.When(song.DateAddedUtcTicks)));
        }

        Facts.Add(new("File", song.FileSize > 0 ? $"{SongFacts.Kind(song)} · {SongFacts.Size(song.FileSize)}" : SongFacts.Kind(song)));

        // More by the artist (none for an Unknown Artist, which isn't one artist).
        var artistName = LibraryIndex.MainArtist(song);
        var artist = index.FindArtist(artistName);
        var others = artist is { IsUnknown: false } ? MoreByArtist.Order(artist.Tracks, song, plays) : [];
        _allByArtist = others;
        foreach (var other in others.Take(MoreByShown))
        {
            MoreBy.Add(other);
        }

        MoreByTitle = $"More by {artistName}";
        HasMoreBy = MoreBy.Count > 0;
    }
}
