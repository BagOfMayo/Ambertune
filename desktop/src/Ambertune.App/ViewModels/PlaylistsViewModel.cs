using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.ViewModels;

/// <summary>
/// The Playlists page (a click on PLAYLISTS in the sidebar): every playlist as a tile, to open, play or tidy them.
/// </summary>
public sealed partial class PlaylistsViewModel : ObservableObject
{
    private readonly PlaylistService _playlists;
    private readonly PlaylistViewModel _playlistPage;
    private readonly NavigationService _navigation;
    private readonly PlaylistFileActions _files;
    private readonly ListCollectionView _view;
    private string[] _terms = [];

    [ObservableProperty]
    private string _searchText = "";

    public PlaylistsViewModel(PlaylistService playlists, PlaylistViewModel playlistPage, NavigationService navigation, SongActions actions,
        PlaylistFileActions files)
    {
        _files = files;
        _playlists = playlists;
        _playlistPage = playlistPage;
        _navigation = navigation;
        Actions = actions;

        // A view of its own, so searching here doesn't filter the sidebar's list.
        _view = new ListCollectionView(playlists.Playlists)
        {
            Filter = item => _terms.Length == 0 || (item is Playlist playlist && _terms.All(t => TextSearch.Contains(playlist.Name, t))),
        };
        ((INotifyCollectionChanged)playlists.Playlists).CollectionChanged += (_, _) => RaiseListChanged();
    }

    public SongActions Actions { get; }

    public ICollectionView PlaylistsView => _view;

    public string CountText
    {
        get
        {
            var total = _playlists.Playlists.Count;
            var noun = total == 1 ? "playlist" : "playlists";
            return total == 0 ? "No playlists yet"
                : _terms.Length > 0 ? $"{_view.Count:N0} of {total:N0} {noun}"
                : $"{total:N0} {noun}";
        }
    }

    public bool ShowEmpty => _playlists.Playlists.Count == 0;

    public bool ShowNoMatches => _playlists.Playlists.Count > 0 && _terms.Length > 0 && _view.Count == 0;

    public void Open(Playlist playlist) => _navigation.ShowPlaylist(playlist);

    public void Play(Playlist playlist, bool shuffle) => _playlistPage.PlayPlaylist(playlist, shuffle);

    public void Rename(Playlist playlist) => _playlistPage.RenamePlaylist(playlist);

    public void Delete(Playlist playlist) => _playlistPage.DeletePlaylist(playlist);

    public void Export(Playlist playlist) => _files.Export(playlist);

    /// <summary>Makes playlists of .m3u files (asking which).</summary>
    [RelayCommand]
    private Task ImportPlaylists() => _files.ImportAsync();

    [RelayCommand]
    private void NewPlaylist()
    {
        if (Actions.CreatePlaylist(offerSmart: true) is { } playlist)
        {
            Open(playlist);
        }
    }

    public void EditRules(Playlist playlist) => Actions.EditSmartPlaylist(playlist);

    partial void OnSearchTextChanged(string value)
    {
        _terms = TextSearch.SplitTerms(value);
        _view.Refresh();
        RaiseListChanged();
    }

    private void RaiseListChanged()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowNoMatches));
    }
}
