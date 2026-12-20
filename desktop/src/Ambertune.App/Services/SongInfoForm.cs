using System.Globalization;
using System.IO;
using Ambertune.Core.Library;
using Ambertune.Core.Lookup;
using Ambertune.Core.Models;

namespace Ambertune.App.Services;

/// <summary>The fields of the song info editor.</summary>
public enum SongField
{
    Title,
    Artist,
    AlbumArtist,
    Album,
    TrackNumber,
    DiscNumber,
    Year,
    Genre,
    Lyrics,
}

/// <summary>
/// What the song info editor shows, and how it turns into changes for each file. For several songs, a field where the
/// songs differ starts empty ("Several values") and is left alone unless something is typed into it. Saving makes each
/// file match what the editor shows, including an artist or title Ambertune guessed from the file name. "Find online"
/// can fill the fields, giving each song its own title or track number where they differ.
/// </summary>
public sealed class SongInfoForm
{
    private readonly IReadOnlyList<Track> _tracks;
    private readonly IReadOnlyList<SongTags> _tags;
    private readonly HashSet<SongField> _mixed = [];

    // Each song's own value for a field "Find online" filled in differently per song (null: that song keeps its own).
    private readonly Dictionary<SongField, string?[]> _ownValues = [];

    public SongInfoForm(IReadOnlyList<Track> tracks, IReadOnlyList<SongTags> tags)
    {
        _tracks = tracks;
        _tags = tags;
        foreach (var field in Enum.GetValues<SongField>())
        {
            var values = tracks.Select((track, i) => Shown(field, track, tags[i])).Distinct(StringComparer.Ordinal).ToList();
            if (values.Count == 1)
            {
                Values[field] = values[0];
            }
            else
            {
                Values[field] = "";
                _mixed.Add(field);
            }
        }

        LrcFile = tracks.Count == 1 && Values[SongField.Lyrics].Length == 0 ? LyricsReader.LrcFileFor(tracks[0].FilePath) : null;
    }

    /// <summary>
    /// For one song without lyrics in its file: the .lrc file next to it whose lyrics are shown meanwhile, if there is one.
    /// </summary>
    public string? LrcFile { get; }

    /// <summary>Open with the cursor in the lyrics (the lyrics page's "Edit lyrics").</summary>
    public bool FocusLyrics { get; init; }

    /// <summary>Start "Find online" as soon as the editor shows (Tidy up's missing covers).</summary>
    public bool StartFindOnline { get; init; }

    public int Count => _tracks.Count;

    /// <summary>The file name, when one song is edited.</summary>
    public string? FileName => _tracks.Count == 1 ? Path.GetFileName(_tracks[0].FilePath) : null;

    /// <summary>The user chose "Save and rename": files are also renamed after their info, by <see cref="RenamePattern"/>.</summary>
    public bool RenameFiles { get; set; }

    /// <summary>How "Save and rename" names files (from Settings), like "{artist} - {title}".</summary>
    public string RenamePattern { get; init; } = FileNamePattern.Default;

    /// <summary>
    /// For one song: the name "Save and rename" would give it with what the fields show now (null if unchanged).
    /// </summary>
    public string? RenamedFileName(IReadOnlyDictionary<SongField, string> shown)
    {
        string? Text(SongField field) => shown.TryGetValue(field, out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
        int Number(SongField field) => int.TryParse(Text(field), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var tags = new SongTags(Text(SongField.Title), Text(SongField.Artist), Text(SongField.Album), Text(SongField.AlbumArtist),
            Number(SongField.TrackNumber), Number(SongField.DiscNumber), Number(SongField.Year), Text(SongField.Genre));
        if (_tracks.Count != 1 || FileNamePattern.Apply(RenamePattern, tags) is not { } name)
        {
            return null;
        }

        var current = Path.GetFileName(_tracks[0].FilePath);
        var renamed = name + Path.GetExtension(current);
        return string.Equals(renamed, current, StringComparison.Ordinal) ? null : renamed;
    }

    /// <summary>The text of every field (edited in place by the dialog).</summary>
    public Dictionary<SongField, string> Values { get; } = [];

    /// <summary>MusicBrainz, for "Find online" (null hides the button).</summary>
    public MusicBrainzClient? Online { get; init; }

    /// <summary>The songs as "Find online" matches them: what they say about themselves now.</summary>
    public IReadOnlyList<SongToMatch> SongsToMatch => _tracks.Select((track, i) => new SongToMatch(
        Shown(SongField.Title, track, _tags[i]),
        Shown(SongField.Artist, track, _tags[i]) is { Length: > 0 } artist ? artist : null,
        _tags[i].TrackNumber,
        _tags[i].DiscNumber,
        track.Duration,
        track.FileName)).ToList();

    /// <summary>Each song's disc number now (a one-disc album's songs keep theirs).</summary>
    public IReadOnlyList<int> CurrentDiscs => _tags.Select(t => t.DiscNumber).ToList();

    /// <summary>A cover from "Find online", saved into every song's file along with the info (null: the covers stay).</summary>
    public byte[]? NewCover { get; set; }

    /// <summary>"Find online" gave each song its own value for this field; it applies while the field is left empty.</summary>
    public bool HasOwnValues(SongField field) => _ownValues.ContainsKey(field);

    /// <summary>
    /// Fills fields from "Find online". <paramref name="proposals"/> holds what each song's fields become (null for a song
    /// no track matched: it keeps its info). For one song the fields show the values. For several, a field shows a value
    /// when it's the same for all of them (the album, album artist, year and genre even when some songs weren't
    /// matched); otherwise each song gets its own while the field is left empty. Returns the fields that were filled.
    /// </summary>
    public IReadOnlyList<SongField> Fill(IReadOnlyList<SongProposal?> proposals, IEnumerable<SongField> fields)
    {
        var filled = new List<SongField>();
        foreach (var field in fields)
        {
            var values = proposals.Select(p => p is null ? null : ValueOf(field, p)).ToArray();
            var given = values.Where(v => v is not null).Distinct(StringComparer.Ordinal).ToList();
            if (given.Count == 0)
            {
                continue;
            }

            var albumWide = field is SongField.Album or SongField.AlbumArtist or SongField.Year or SongField.Genre;
            if (Count == 1 || (given.Count == 1 && (albumWide || values.All(v => v is not null))))
            {
                Values[field] = given[0]!;
                _ownValues.Remove(field);
            }
            else
            {
                Values[field] = "";
                _ownValues[field] = values;
            }

            filled.Add(field);
        }

        return filled;
    }

    public static bool IsNumber(SongField field) => field is SongField.TrackNumber or SongField.DiscNumber or SongField.Year;

    public bool IsMixed(SongField field) => _mixed.Contains(field);

    /// <summary>A message for the user if a number field holds something that isn't a number, else null.</summary>
    public string? Validate()
    {
        foreach (var field in Values.Keys.Where(IsNumber))
        {
            var text = Values[field].Trim();
            if (text.Length > 0 && !(int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= Max(field)))
            {
                var name = field switch { SongField.TrackNumber => "Track number", SongField.DiscNumber => "Disc number", _ => "Year" };
                return $"{name} must be a whole number up to {Max(field)}, or empty.";
            }
        }

        return null;
    }

    /// <summary>The changes that make song number <paramref name="index"/>'s file match the editor.</summary>
    public TagChanges ChangesFor(int index)
    {
        var tags = _tags[index];
        return new TagChanges
        {
            Title = Text(SongField.Title, tags.Title, index),
            Artist = Text(SongField.Artist, tags.Artist, index),
            AlbumArtist = Text(SongField.AlbumArtist, tags.AlbumArtist, index),
            Album = Text(SongField.Album, tags.Album, index),
            TrackNumber = Number(SongField.TrackNumber, tags.TrackNumber, index),
            DiscNumber = Number(SongField.DiscNumber, tags.DiscNumber, index),
            Year = Number(SongField.Year, tags.Year, index),
            Genre = Text(SongField.Genre, tags.Genre, index),
            Lyrics = LyricsText(tags.Lyrics),
        };
    }

    // Lyrics compare without minding line endings or blank lines around them.
    private string? LyricsText(string? stored)
    {
        if (Keeps(SongField.Lyrics))
        {
            return null;
        }

        var value = SongLyrics.Normalize(Values[SongField.Lyrics]) ?? "";
        return value == (stored ?? "") ? null : value;
    }

    private string? Text(SongField field, string? stored, int index)
    {
        if (Own(field, index, out var own))
        {
            return own is null || own == (stored ?? "") ? null : own;
        }

        if (Keeps(field))
        {
            return null;
        }

        var value = Values[field].Trim();
        return value == (stored ?? "") ? null : value;
    }

    private int? Number(SongField field, int stored, int index)
    {
        if (Own(field, index, out var own))
        {
            var number = own is null ? stored : int.Parse(own, CultureInfo.InvariantCulture);
            return number == stored ? null : number;
        }

        if (Keeps(field))
        {
            return null;
        }

        var text = Values[field].Trim();
        var value = text.Length == 0 ? 0 : int.Parse(text, CultureInfo.InvariantCulture);
        return value == stored ? null : value;
    }

    // A field the songs disagree on stays as it is unless something was typed into it.
    private bool Keeps(SongField field) => _mixed.Contains(field) && Values[field].Trim().Length == 0;

    // The song's own value from "Find online", while nothing is typed into the field (null: it keeps its value).
    private bool Own(SongField field, int index, out string? value)
    {
        value = null;
        if (!_ownValues.TryGetValue(field, out var values) || Values[field].Trim().Length > 0)
        {
            return false;
        }

        value = values[index];
        return true;
    }

    // What a field becomes from a proposal: a value, "" to empty it (a single has no album), or null (it stays as it is).
    private static string? ValueOf(SongField field, SongProposal proposal) => field switch
    {
        SongField.Album or SongField.AlbumArtist or SongField.TrackNumber or SongField.DiscNumber when proposal.NoAlbum => "",
        SongField.Title => proposal.Title.Length > 0 ? proposal.Title : null,
        SongField.Artist => proposal.Artist.Length > 0 ? proposal.Artist : null,
        SongField.AlbumArtist => proposal.AlbumArtist.Length > 0 ? proposal.AlbumArtist : null,
        SongField.Album => proposal.Album.Length > 0 ? proposal.Album : null,
        SongField.TrackNumber => proposal.TrackNumber is > 0 and <= 9999 ? proposal.TrackNumber.ToString(CultureInfo.InvariantCulture) : null,
        SongField.DiscNumber => proposal.DiscNumber is > 0 and <= 999 ? proposal.DiscNumber.Value.ToString(CultureInfo.InvariantCulture) : null,
        SongField.Year => proposal.Year is > 0 and <= 9999 ? proposal.Year.Value.ToString(CultureInfo.InvariantCulture) : null,
        SongField.Genre => proposal.Genre is { Length: > 0 } genre ? genre : null,
        _ => null,
    };

    private static int Max(SongField field) => field == SongField.DiscNumber ? 999 : 9999;

    // What a field shows for one song: its tag, or for the title and artist what Ambertune displays (a guess from the
    // file name when the tag is missing); never the "Unknown Artist" placeholder.
    private static string Shown(SongField field, Track track, SongTags tags) => field switch
    {
        SongField.Title => tags.Title ?? track.Title,
        SongField.Artist => tags.Artist ?? (track.Artist == Track.UnknownArtist ? "" : track.Artist),
        SongField.AlbumArtist => tags.AlbumArtist ?? "",
        SongField.Album => tags.Album ?? "",
        SongField.TrackNumber => tags.TrackNumber > 0 ? tags.TrackNumber.ToString(CultureInfo.InvariantCulture) : "",
        SongField.DiscNumber => tags.DiscNumber > 0 ? tags.DiscNumber.ToString(CultureInfo.InvariantCulture) : "",
        SongField.Year => tags.Year > 0 ? tags.Year.ToString(CultureInfo.InvariantCulture) : "",
        SongField.Lyrics => tags.Lyrics ?? "",
        _ => tags.Genre ?? "",
    };
}
