using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Lookup;

namespace Ambertune.App.Views;

/// <summary>What the user chose in "Find online": the album, what each song becomes, which fields, and the cover.</summary>
/// <param name="Proposals">Per song (in the editor's order), what its fields become; null for a song no track matched.</param>
/// <param name="Cover">The cover to save into the files, or null to keep the songs' covers.</param>
public sealed record LookupChoice(AlbumInfo Album, IReadOnlyList<SongProposal?> Proposals, IReadOnlyList<SongField> Fields, PreparedCover? Cover);

/// <summary>
/// "Find online": searches MusicBrainz for the song being edited (or, for several songs, their album), shows the best
/// matches first, and for the chosen one its album, which songs it fits and its cover. "Use this" hands the info back
/// to the song editor, which saves nothing until Save.
/// </summary>
public partial class LookupWindow : Window
{
    // Fields the user unticked stay unticked while Ambertune runs.
    private static readonly HashSet<string> Unticked = new(StringComparer.Ordinal);

    private readonly MusicBrainzClient _client;
    private readonly IReadOnlyList<SongToMatch> _songs;
    private readonly IReadOnlyList<int> _discs;
    private readonly bool _album;
    private readonly Dictionary<CheckBox, SongField[]> _fields;
    private CancellationTokenSource? _searching;
    private CancellationTokenSource? _loading;
    private AlbumInfo? _found;
    private LookupCandidate? _candidate;
    private IReadOnlyList<AlbumTrack?>? _matches;
    private PreparedCover? _cover;
    private LookupChoice? _choice;

    private LookupWindow(Window owner, MusicBrainzClient client, IReadOnlyList<SongToMatch> songs, IReadOnlyList<int> discs, string search, string artist)
    {
        InitializeComponent();
        if (owner is { IsVisible: true })
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _client = client;
        _songs = songs;
        _discs = discs;
        _album = songs.Count > 1;
        Heading.Text = Title = _album ? $"Find the album of {songs.Count} songs online" : "Find song info online";
        Intro.Text = _album
            ? "Searches MusicBrainz, the free music encyclopedia, for the album. Its tracks are matched to your songs by title, " +
              "track number and length. Nothing changes until you save in Edit song info."
            : "Searches MusicBrainz, the free music encyclopedia, for the song. Nothing changes until you save in Edit song info.";
        SearchLabel.Text = _album ? "Album" : "Title";
        SearchBox.Tag = _album ? "The album's name" : "The song's title";
        SearchBox.Text = search;
        ArtistBox.Text = artist;
        MaxHeight = Math.Max(500, SystemParameters.WorkArea.Height - 40);

        // How long the songs being edited are, to compare with what MusicBrainz finds (a song can have versions of
        // several lengths).
        var total = TimeSpan.FromTicks(songs.Sum(s => s.Length.Ticks));
        YourSongText.Text = songs.Any(s => s.Length <= TimeSpan.Zero) ? ""
            : _album ? $"Your {songs.Count} songs: {Length(total)} in all"
            : $"Your song: {Length(total)}";

        _fields = new Dictionary<CheckBox, SongField[]>
        {
            [TitleOption] = [SongField.Title],
            [ArtistOption] = [SongField.Artist],
            [AlbumOption] = [SongField.Album],
            [AlbumArtistOption] = [SongField.AlbumArtist],
            [NumbersOption] = [SongField.TrackNumber, SongField.DiscNumber],
            [YearOption] = [SongField.Year],
            [GenreOption] = [SongField.Genre],
        };
        foreach (var option in _fields.Keys.Append(CoverOption))
        {
            option.IsChecked = !Unticked.Contains(option.Name);
            option.Click += (_, _) =>
            {
                if (option.IsChecked == true)
                {
                    Unticked.Remove(option.Name);
                }
                else
                {
                    Unticked.Add(option.Name);
                }
            };
        }

        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        DialogBackdrop.Blur(this);
        DialogBackdrop.CloseOnClickOutside(this, Close); // a click on Edit song info or Ambertune behind it: like Cancel
        PreviewKeyDown += async (_, e) =>
        {
            // Enter in a search box searches (elsewhere it's "Use this").
            if (e.Key == Key.Enter && (SearchBox.IsKeyboardFocused || ArtistBox.IsKeyboardFocused))
            {
                e.Handled = true;
                await SearchAsync();
            }
        };
        Loaded += async (_, _) =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            await SearchAsync();
        };
        Closed += (_, _) =>
        {
            _searching?.Cancel();
            _loading?.Cancel();
            Spin(SearchSpinner, false);
            Spin(AlbumSpinner, false);
            Spin(CoverSpinner, false);
        };
    }

    /// <summary>Shows the window; the user's choice, or null when they cancelled.</summary>
    /// <param name="songs">The songs being edited, as they are now.</param>
    /// <param name="discs">Each song's disc number now.</param>
    /// <param name="search">What to search for at first: the title (one song) or the album (several).</param>
    public static LookupChoice? Find(Window? owner, MusicBrainzClient client, IReadOnlyList<SongToMatch> songs, IReadOnlyList<int> discs,
        string search, string artist)
    {
        var window = new LookupWindow(owner!, client, songs, discs, search, artist);
        return window.ShowDialog() == true ? window._choice : null;
    }

    private async void OnSearch(object sender, RoutedEventArgs e) => await SearchAsync();

    private async Task SearchAsync()
    {
        _searching?.Cancel();
        _loading?.Cancel();
        var cancel = _searching = new CancellationTokenSource();
        var what = SearchBox.Text.Trim();
        var artist = ArtistBox.Text.Trim();
        Results.ItemsSource = null;
        ShowNothingChosen();
        if (what.Length == 0)
        {
            ShowStatus(_album ? "Type the album's name, then press Search." : "Type the song's title, then press Search.", Status.Done);
            return;
        }

        ShowStatus("Searching MusicBrainz…", Status.Working);
        try
        {
            var status = new Progress<LookupStatus>(s =>
            {
                if (!cancel.IsCancellationRequested && s == LookupStatus.Busy)
                {
                    ShowStatus("MusicBrainz is busy. Asking again…", Status.Working);
                }
            });
            var length = _songs[0].Length > TimeSpan.Zero ? _songs[0].Length : (TimeSpan?)null;
            var found = _album
                ? await _client.FindAlbumsAsync(what, artist, _songs.Count, status, cancel.Token)
                : await _client.FindSongsAsync(what, artist, length, status, cancel.Token);
            if (cancel.IsCancellationRequested)
            {
                return;
            }

            Results.ItemsSource = found.Select(c => new ResultRow(c, _album)).ToList();
            ShowStatus(found.Count switch
            {
                0 => "MusicBrainz found nothing. Try fewer words, or check the spelling.",
                1 => "One match.",
                _ => $"{found.Count} matches, the best first.",
            }, found.Count == 0 ? Status.Problem : Status.Done);
            if (found.Count > 0)
            {
                Results.SelectedIndex = 0; // shows its details
            }
        }
        catch (OperationCanceledException)
        {
            // A newer search, or the window closed.
        }
        catch (LookupException ex)
        {
            if (!cancel.IsCancellationRequested)
            {
                ShowStatus(ex.Message, Status.Problem);
            }
        }
    }

    private enum Status
    {
        Working, // a spinner: MusicBrainz is being asked
        Done,
        Problem, // red, with a warning sign: nothing found, no connection...
    }

    private void ShowStatus(string text, Status status)
    {
        StatusText.Text = text;
        StatusText.SetResourceReference(ForegroundProperty, status == Status.Problem ? "ErrorBrush" : "TextSecondaryBrush");
        StatusIcon.Visibility = status == Status.Problem ? Visibility.Visible : Visibility.Collapsed;
        Spin(SearchSpinner, status == Status.Working);
    }

    // Shows a spinner turning, or hides it (and stops it, so a hidden one doesn't keep the window redrawing).
    private static void Spin(FrameworkElement spinner, bool on)
    {
        spinner.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ((RotateTransform)spinner.RenderTransform).BeginAnimation(RotateTransform.AngleProperty,
            on ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    private async void OnResultChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Results.SelectedItem is ResultRow row)
        {
            await LoadAsync(row.Candidate);
        }
    }

    // Gets the chosen result's album and tracks, matches the songs to them, then gets the cover.
    private async Task LoadAsync(LookupCandidate candidate)
    {
        _loading?.Cancel();
        var cancel = _loading = new CancellationTokenSource();
        _found = null;
        _matches = null;
        _cover = null;
        UseButton.IsEnabled = false;
        PreviewPanel.Visibility = Visibility.Visible;
        _candidate = candidate;
        LabeledText.SetParts(AlbumText, [new(KindTitle(candidate.Kind), candidate.Album, Strong: true), new("by", candidate.Artist)]);
        ShowDetails("Getting the album's songs…", working: true);
        MatchText.Text = "";
        MatchList.ItemsSource = null;
        CoverImage.Source = null;
        CoverText.Text = "";
        Spin(CoverSpinner, false);
        try
        {
            var status = new Progress<LookupStatus>(s =>
            {
                if (!cancel.IsCancellationRequested && s == LookupStatus.Busy)
                {
                    ShowDetails("MusicBrainz is busy. Asking again…", working: true);
                }
            });
            var album = await _client.GetAlbumAsync(candidate.ReleaseId, status, cancel.Token);
            if (cancel.IsCancellationRequested)
            {
                return;
            }

            var matches = LookupMatcher.MatchSongs(_songs, album, candidate);
            _found = album;
            _matches = matches;
            ShowAlbum(album, matches);
            UseButton.IsEnabled = matches.Any(m => m is not null);

            CoverText.Text = "Getting the cover…";
            Spin(CoverSpinner, true);
            var bytes = await _client.GetFrontCoverAsync(album, cancel.Token);
            PreparedCover? cover = null;
            if (bytes is not null)
            {
                try
                {
                    cover = await Task.Run(() => CoverImages.Prepare(bytes), cancel.Token);
                }
                catch (CoverImageException ex)
                {
                    Log.Warn("The Cover Art Archive's picture couldn't be read.", ex);
                }
            }

            if (cancel.IsCancellationRequested)
            {
                return;
            }

            _cover = cover;
            Spin(CoverSpinner, false);
            CoverImage.Source = cover?.Preview;
            CoverText.Text = cover is null ? "No cover in the Cover Art Archive" : "";
            SetAvailable(CoverOption, cover is not null);
        }
        catch (OperationCanceledException)
        {
            // Another result was chosen, or the window closed.
        }
        catch (LookupException ex)
        {
            if (!cancel.IsCancellationRequested)
            {
                ShowDetails(ex.Message, problem: true);
            }
        }
    }

    // The line under the album's name: its details, what's being done (with a spinner) or a problem (red).
    private void ShowDetails(string text, bool working = false, bool problem = false)
    {
        LabeledText.SetParts(AlbumDetails, null);
        AlbumDetails.Text = text;
        AlbumDetails.SetResourceReference(ForegroundProperty, problem ? "ErrorBrush" : "TextSecondaryBrush");
        Spin(AlbumSpinner, working);
    }

    private void ShowNothingChosen()
    {
        _found = null;
        _matches = null;
        _cover = null;
        UseButton.IsEnabled = false;
        PreviewPanel.Visibility = Visibility.Collapsed;
        Spin(AlbumSpinner, false);
        Spin(CoverSpinner, false);
    }

    private void ShowAlbum(AlbumInfo album, IReadOnlyList<AlbumTrack?> matches)
    {
        // Every part says what it is: "Single BERSERK -Forces-  by Susumu Hirasawa", "Released 1998  ·  Tracks 1".
        var kind = _candidate?.Kind;
        LabeledText.SetParts(AlbumText, [new(KindTitle(kind), album.Title, Strong: true), new("by", album.AlbumArtist)]);
        var details = new List<LabeledPart>();
        if (album.Year > 0)
        {
            details.Add(new("Released", album.Year.ToString(CultureInfo.InvariantCulture)));
            if (album.ReleaseYear > album.Year)
            {
                details.Add(new("This edition", album.ReleaseYear.ToString(CultureInfo.InvariantCulture)));
            }
        }

        if (album.Genre is { } genre)
        {
            details.Add(new("Genre", genre));
        }

        details.Add(new("Tracks", album.DiscCount > 1 ? $"{album.Tracks.Count} on {album.DiscCount} discs" : $"{album.Tracks.Count}"));
        if (album.Tracks.Count > 0 && album.Tracks.All(t => t.Length is not null))
        {
            details.Add(new("Total length", Length(TimeSpan.FromTicks(album.Tracks.Sum(t => t.Length!.Value.Ticks)))));
        }

        ShowDetails("");
        LabeledText.SetParts(AlbumDetails, details);

        // With the lengths, yours and MusicBrainz's, to tell versions apart.
        var matched = matches.Count(m => m is not null);
        if (_album)
        {
            MatchText.Text = matched == _songs.Count ? $"All {_songs.Count} of your songs are on it:"
                : matched == 0 ? "None of your songs match its tracks. Try another result."
                : $"{matched} of your {_songs.Count} songs are on it; the others stay as they are:";
            MatchList.ItemsSource = _songs.Select((song, i) => matches[i] is { } track
                ? $"Your song: {Label(song)}{InBrackets(song.Length)}  →  Track {Place(album, track)}: {track.Title}{InBrackets(track.Length)}"
                : $"Your song: {Label(song)}{InBrackets(song.Length)}  →  no match, stays as it is").ToList();
            // Under the songs' own lengths: all of them together, yours and the tracks they match.
            if (InAll(matches) is { } inAll)
            {
                MatchList.ItemsSource = ((List<string>)MatchList.ItemsSource).Append(inAll).ToList();
            }
        }
        else
        {
            var word = KindWord(kind);
            MatchText.Text = matches[0] is not { } track ? $"Your song isn't on this {word}. Try another result."
                : IsSingle(kind) ? $"Your song is {(album.Tracks.Count == 1 ? "the only track" : $"track {track.Number} of {album.Tracks.Count}")} on this single: "
                  + $"“{track.Title}” by {track.Artist}{InBrackets(track.Length)}. A single isn't an album, so Album, Album artist and Track # are left empty."
                : album.Tracks.Count == 1 ? $"Your song is the only track on this {word}: “{track.Title}” by {track.Artist}{InBrackets(track.Length)}."
                : $"Your song is track {track.Number} of {album.Tracks.Count(t => t.Disc == track.Disc)}{(album.DiscCount > 1 ? $" on disc {track.Disc}" : "")} "
                  + $"on this {word}: “{track.Title}” by {track.Artist}{InBrackets(track.Length)}.";
            MatchList.ItemsSource = null;
        }

        SetAvailable(YearOption, album.Year > 0);
        SetAvailable(GenreOption, album.Genre is not null || album.Tracks.Any(t => t.Genre is not null));
        SetAvailable(CoverOption, false); // until the cover is there
    }

    // An option this result has nothing for (no year, genre or cover) is greyed out and unticked; once there's something,
    // it's ticked again, unless the user unticked it.
    private static void SetAvailable(CheckBox option, bool available)
    {
        option.IsEnabled = available;
        option.IsChecked = available && !Unticked.Contains(option.Name);
    }

    // "In all: your 5 songs 18:42  →  the 5 tracks 18:40": the total length of your songs and of the tracks they match
    // (only lengths both sides know); null when there's nothing to add up.
    private string? InAll(IReadOnlyList<AlbumTrack?> matches)
    {
        if (_songs.Count < 2 || _songs.Any(s => s.Length <= TimeSpan.Zero))
        {
            return null;
        }

        var yours = Length(TimeSpan.FromTicks(_songs.Sum(s => s.Length.Ticks)));
        var tracks = matches.OfType<AlbumTrack>().ToList();
        if (tracks.Count == 0 || tracks.Any(t => t.Length is null))
        {
            return $"In all: your {_songs.Count} songs {yours}";
        }

        var theirs = Length(TimeSpan.FromTicks(tracks.Sum(t => t.Length!.Value.Ticks)));
        return $"In all: your {_songs.Count} songs {yours}  →  {(tracks.Count == 1 ? "the track" : $"the {tracks.Count} tracks")} {theirs}";
    }

    private static string Label(SongToMatch song) => song.Title.Length > 0 ? song.Title : song.FileName;

    /// <summary>What a release is, as a label: "Album", "Single", "EP", "Compilation"… ("Release" when MusicBrainz doesn't say).</summary>
    internal static string KindTitle(string? kind) => string.IsNullOrWhiteSpace(kind) ? "Release" : kind;

    /// <summary>A single: not an album, so it fills in no album, album artist or track number.</summary>
    internal static bool IsSingle(string? kind) => string.Equals(kind, "Single", StringComparison.OrdinalIgnoreCase);

    /// <summary>The same in a sentence: "album", "single", "EP", "release".</summary>
    internal static string KindWord(string? kind) => string.IsNullOrWhiteSpace(kind) ? "release" : kind == "EP" ? "EP" : kind.ToLowerInvariant();

    /// <summary>"4:03", or "1:02:03" for an hour or more.</summary>
    internal static string Length(TimeSpan length) => length.TotalHours >= 1
        ? length.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
        : length.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    private static string InBrackets(TimeSpan? length) => length is { } known && known > TimeSpan.Zero ? $" ({Length(known)})" : "";

    private static string Place(AlbumInfo album, AlbumTrack track) => album.DiscCount > 1 ? $"{track.Disc}-{track.Number}" : $"{track.Number}";

    private void OnUse(object sender, RoutedEventArgs e)
    {
        if (_found is not { } album || _matches is not { } matches || !matches.Any(m => m is not null))
        {
            return;
        }

        var fields = _fields.Where(f => f.Key.IsChecked == true && f.Key.IsEnabled).SelectMany(f => f.Value).ToList();
        // A single isn't an album: its songs get no album, album artist or track number from it (those are emptied).
        var single = IsSingle(_candidate?.Kind);
        var proposals = _songs.Select((_, i) => matches[i] is { } track
            ? single ? LookupMatcher.Propose(album, track, _discs[i]).AsSingle() : LookupMatcher.Propose(album, track, _discs[i])
            : null).ToList();
        var cover = CoverOption.IsChecked == true && CoverOption.IsEnabled ? _cover : null;
        _choice = new LookupChoice(album, proposals, fields, cover);
        DialogResult = true;
    }

    /// <summary>
    /// A search result as the list shows it, every part labelled: what it is and by whom on the first line ("Song Paper
    /// Planets  by Midnight Atlas", "Album Orbit  by Midnight Atlas"), then the details that tell editions apart
    /// ("On the single Paper Planets  ·  Released 2022  ·  Length 3:52").
    /// </summary>
    public sealed class ResultRow(LookupCandidate candidate, bool album)
    {
        public LookupCandidate Candidate { get; } = candidate;

        public IReadOnlyList<LabeledPart> Parts1 => album
            ? [new(KindTitle(Candidate.Kind), Candidate.Album, Strong: true), new("by", Candidate.Artist)]
            : [new("Song", Candidate.Title, Strong: true), new("by", Candidate.Artist)];

        public IReadOnlyList<LabeledPart> Parts2 => Details().OfType<LabeledPart>().ToList();

        public string Line1 => LabeledText.Join(Parts1, "   ");

        public string Line2 => LabeledText.Join(Parts2);

        public override string ToString() => $"{Line1}: {Line2}";

        private IEnumerable<LabeledPart?> Details()
        {
            if (!album)
            {
                yield return new($"On the {KindWord(Candidate.Kind)}", Candidate.Album);
            }

            yield return Candidate.Year > 0 ? new("Released", Candidate.Year.ToString(CultureInfo.InvariantCulture)) : null;
            if (album)
            {
                yield return Country(Candidate.Country) is { } country ? new("Country", country) : null;
                yield return Candidate.Format is { } format ? new("Format", format) : null;
                yield return Candidate.TrackCount > 0 ? new("Tracks", Candidate.TrackCount.ToString(CultureInfo.InvariantCulture)) : null;
            }
            else if (Candidate.Length is { } length)
            {
                yield return new("Length", Length(length));
            }

            yield return Candidate.Status is { } status and not "Official" ? new("Status", status) : null;
        }

        // "France" for "FR"; MusicBrainz's own codes for regions.
        private static string? Country(string? code)
        {
            switch (code)
            {
                case null or "" or "XU":
                    return null;
                case "XW":
                    return "Worldwide";
                case "XE":
                    return "Europe";
            }

            try
            {
                return new RegionInfo(code).EnglishName;
            }
            catch (ArgumentException)
            {
                return code;
            }
        }
    }
}
