using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ambertune.Core.Lookup;

/// <summary>
/// Ranks what MusicBrainz found, and matches songs to an album's tracks. MusicBrainz scores every song with the right
/// words alike (the original, remixes, compilations, bootlegs), so Ambertune also weighs the length, the kind of
/// release and its status: the original album or single comes first.
/// </summary>
public static partial class LookupMatcher
{
    private const int MaxCandidates = 30;

    /// <summary>A song and a track this alike (or more) are matched; below it the song stays as it is.</summary>
    private const double MatchThreshold = 0.6;

    private static readonly HashSet<string> Acronyms = new(StringComparer.Ordinal) { "r&b", "edm", "idm", "ebm", "uk", "us", "dnb" };

    // ---------- Song searches

    /// <summary>
    /// One candidate per song and album (release group, in its best edition), best first: by how well the title,
    /// artist and length fit, then official albums and singles before compilations, live and remix releases.
    /// </summary>
    internal static IReadOnlyList<LookupCandidate> RankSongs(IEnumerable<MbRecording> recordings, string title, string? artist, TimeSpan? length)
    {
        var candidates = new List<LookupCandidate>();
        foreach (var recording in recordings)
        {
            var credit = Credit(recording.ArtistCredit);
            var songScore = recording.Score / 100.0 * 0.5
                            + Similarity(title, recording.Title) * 1.5
                            + (string.IsNullOrWhiteSpace(artist) ? 0.5 : Similarity(artist, credit))
                            + LengthScore(length, recording.Length);
            var releases = (recording.Releases ?? [])
                .GroupBy(r => r.ReleaseGroup?.Id is { Length: > 0 } group ? group : r.Id)
                .Select(g => g.OrderByDescending(StatusScore).ThenBy(r => DateKey(r.Date), StringComparer.Ordinal).First());
            foreach (var release in releases)
            {
                var (medium, track) = FirstTrack(release);
                var trackTitle = track?.Title is { Length: > 0 } shown ? shown : recording.Title;
                candidates.Add(new LookupCandidate
                {
                    ReleaseId = release.Id,
                    ReleaseGroupId = release.ReleaseGroup?.Id,
                    RecordingId = recording.Id,
                    Title = trackTitle,
                    Artist = credit,
                    Album = release.Title,
                    Year = YearOf(release.Date),
                    Kind = Kind(release.ReleaseGroup),
                    Status = release.Status,
                    Country = release.Country,
                    Format = Format(release.Media),
                    TrackCount = release.TrackCount,
                    Length = recording.Length is > 0 ? TimeSpan.FromMilliseconds(recording.Length.Value) : null,
                    Disc = medium?.Position ?? 0,
                    TrackNumber = track is null ? 0 : (medium!.TrackOffset ?? 0) + 1,
                    Rank = songScore + ReleaseScore(release) + VersionScore(title, trackTitle),
                });
            }
        }

        return candidates
            .OrderByDescending(c => c.Rank)
            .ThenBy(c => c.Year == 0 ? int.MaxValue : c.Year)
            .Take(MaxCandidates)
            .ToList();
    }

    // ---------- Album searches

    /// <summary>
    /// Releases best first: by how well the title and artist fit, then editions with as many tracks as the songs being
    /// looked up, official before promotional or bootleg, albums before compilations. Identical-looking editions show once.
    /// </summary>
    internal static IReadOnlyList<LookupCandidate> RankAlbums(IEnumerable<MbRelease> releases, string album, string? artist, int songCount)
    {
        var candidates = new List<LookupCandidate>();
        foreach (var release in releases)
        {
            var credit = Credit(release.ArtistCredit);
            var tracks = release.TrackCount > 0 ? release.TrackCount : release.Media?.Sum(m => m.TrackCount) ?? 0;
            candidates.Add(new LookupCandidate
            {
                ReleaseId = release.Id,
                ReleaseGroupId = release.ReleaseGroup?.Id,
                Title = release.Title,
                Artist = credit,
                Album = release.Title,
                Year = YearOf(release.Date),
                Kind = Kind(release.ReleaseGroup),
                Status = release.Status,
                Country = release.Country,
                Format = Format(release.Media),
                TrackCount = tracks,
                Rank = release.Score / 100.0 * 0.5
                       + Similarity(album, release.Title) * 1.5
                       + (string.IsNullOrWhiteSpace(artist) ? 0.5 : Similarity(artist, credit))
                       + CountScore(songCount, tracks)
                       + ReleaseScore(release),
            });
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return candidates
            .OrderByDescending(c => c.Rank)
            .ThenBy(c => c.Year == 0 ? int.MaxValue : c.Year)
            .Where(c => seen.Add($"{Fold(c.Album)}|{Fold(c.Artist)}|{c.Year}|{c.Country}|{c.Format}|{c.TrackCount}|{c.Status}"))
            .Take(MaxCandidates)
            .ToList();
    }

    // ---------- A release's details

    internal static AlbumInfo ToAlbum(MbRelease release)
    {
        var albumArtist = Credit(release.ArtistCredit);
        var media = (release.Media ?? [])
            .Where(m => (m.Tracks ?? m.Track) is { Count: > 0 })
            .OrderBy(m => m.Position)
            .ToList();
        var tracks = new List<AlbumTrack>();
        for (var d = 0; d < media.Count; d++)
        {
            var medium = media[d];
            var disc = medium.Position > 0 ? medium.Position : d + 1;
            var list = (medium.Tracks ?? medium.Track)!;
            for (var i = 0; i < list.Count; i++)
            {
                var track = list[i];
                var number = track.Position is > 0 ? track.Position.Value : (medium.TrackOffset ?? 0) + i + 1;
                var length = track.Length ?? track.Recording?.Length;
                var artist = Credit(track.ArtistCredit ?? track.Recording?.ArtistCredit);
                tracks.Add(new AlbumTrack(
                    disc,
                    number,
                    track.Title.Length > 0 ? track.Title : track.Recording?.Title ?? "",
                    artist.Length > 0 ? artist : albumArtist,
                    length is > 0 ? TimeSpan.FromMilliseconds(length.Value) : null,
                    track.Recording?.Id,
                    TopGenre(track.Recording?.Genres)));
            }
        }

        var firstYear = YearOf(release.ReleaseGroup?.FirstReleaseDate);
        var releaseYear = YearOf(release.Date);
        var genre = TopGenre(release.ReleaseGroup?.Genres)
                    ?? TopGenre(release.Genres)
                    ?? tracks.Where(t => t.Genre is not null).GroupBy(t => t.Genre).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        return new AlbumInfo(
            release.Id,
            release.ReleaseGroup?.Id,
            release.Title,
            albumArtist,
            firstYear > 0 && (releaseYear == 0 || firstYear <= releaseYear) ? firstYear : releaseYear,
            releaseYear,
            genre,
            release.CoverArtArchive?.Front == true,
            media.Count,
            tracks);
    }

    // ---------- Matching songs to tracks

    /// <summary>
    /// Which track of <paramref name="album"/> each song is (null: none fits well enough, so the song stays as it is).
    /// A single song picked from a song search goes by its recording; otherwise songs match by title (or file name),
    /// track number and length, the most alike pairs first, each track to one song at most.
    /// </summary>
    public static IReadOnlyList<AlbumTrack?> MatchSongs(IReadOnlyList<SongToMatch> songs, AlbumInfo album, LookupCandidate? chosen = null)
    {
        var result = new AlbumTrack?[songs.Count];
        if (songs.Count == 1 && chosen is not null)
        {
            var onRelease = album.Tracks.Where(t => chosen.RecordingId is not null && t.RecordingId == chosen.RecordingId).ToList();
            var atPlace = album.Tracks.FirstOrDefault(t => t.Disc == chosen.Disc && t.Number == chosen.TrackNumber);
            result[0] = onRelease.Count > 0
                ? onRelease.FirstOrDefault(t => t.Disc == chosen.Disc && t.Number == chosen.TrackNumber) ?? onRelease[0]
                : atPlace;
            if (result[0] is not null)
            {
                return result;
            }
        }

        var pairs = new List<(double Score, int Song, int Track)>();
        for (var s = 0; s < songs.Count; s++)
        {
            for (var t = 0; t < album.Tracks.Count; t++)
            {
                var score = PairScore(songs[s], album.Tracks[t], album.DiscCount);
                if (score >= MatchThreshold)
                {
                    pairs.Add((score, s, t));
                }
            }
        }

        var taken = new HashSet<int>();
        foreach (var (_, song, track) in pairs.OrderByDescending(p => p.Score))
        {
            if (result[song] is null && !taken.Contains(track))
            {
                result[song] = album.Tracks[track];
                taken.Add(track);
            }
        }

        return result;
    }

    /// <summary>
    /// What a song's fields become from its track on <paramref name="album"/>. The disc number changes only for an
    /// album of several discs (or to fix a song of a one-disc album that says it's on disc 2 or later).
    /// </summary>
    public static SongProposal Propose(AlbumInfo album, AlbumTrack track, int currentDisc) => new(
        track.Title,
        track.Artist,
        album.Title,
        album.AlbumArtist,
        track.Number,
        album.DiscCount > 1 ? track.Disc : currentDisc > 1 ? 1 : null,
        album.Year > 0 ? album.Year : null,
        album.Genre ?? track.Genre);

    private static double PairScore(SongToMatch song, AlbumTrack track, int discCount)
    {
        var title = Math.Max(Similarity(song.Title, track.Title), FileNameSimilarity(song.FileName, track.Title));
        var samePlace = song.TrackNumber > 0 && song.TrackNumber == track.Number
                        && (song.DiscNumber == 0 || discCount <= 1 || song.DiscNumber == track.Disc);
        double length = 0;
        if (song.Length > TimeSpan.Zero && track.Length is { } trackLength)
        {
            var diff = Math.Abs((song.Length - trackLength).TotalSeconds);
            length = diff switch { <= 2 => 0.5, <= 5 => 0.3, <= 15 => 0, <= 30 => -0.2, _ => -0.5 };
        }

        return title + (samePlace ? 0.6 : 0) + length;
    }

    private static double FileNameSimilarity(string fileName, string title)
    {
        var name = LeadingNumber().Replace(Path.GetFileNameWithoutExtension(fileName), "");
        var best = Similarity(name, title);
        var dash = name.LastIndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 ? Math.Max(best, Similarity(name[(dash + 3)..], title)) : best;
    }

    // ---------- Text

    /// <summary>
    /// How alike two titles or names are, from 0 to 1, minding neither case, accents nor punctuation. Equal apart from
    /// parts like "(Remastered 2011)" or "feat. …" counts 0.9; otherwise by the words they share.
    /// </summary>
    internal static double Similarity(string? a, string? b)
    {
        var fa = Fold(a);
        var fb = Fold(b);
        if (fa.Length == 0 || fb.Length == 0)
        {
            return 0;
        }

        if (fa == fb)
        {
            return 1;
        }

        var ca = Fold(Core(a!));
        var cb = Fold(Core(b!));
        if (ca.Length > 0 && ca == cb)
        {
            return 0.9;
        }

        var wa = Words(ca.Length > 0 ? ca : fa);
        var wb = Words(cb.Length > 0 ? cb : fb);
        var common = wa.Count(wb.Contains);
        return common == 0 ? 0 : 2.0 * common / (wa.Count + wb.Count) * 0.85;
    }

    /// <summary>Lower case without accents or punctuation, words split by single spaces ("Don’t Stop!" → "dont stop").</summary>
    internal static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '\'' or '’' or '‘' or 'ʼ' or '`')
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c == '&' ? " and " : " ");
            }
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>A title without its "(…)" and "[…]" parts, " - Live…"-style endings and "feat. …".</summary>
    internal static string Core(string text) =>
        Featuring().Replace(VersionEnding().Replace(Brackets().Replace(text, ""), ""), "").Trim();

    /// <summary>The artists credited, as MusicBrainz writes them ("Kai Rivers feat. Luna Park").</summary>
    internal static string Credit(IEnumerable<MbArtistCredit>? credits) =>
        credits is null ? "" : string.Concat(credits.Select(c => c.Name + (c.JoinPhrase ?? ""))).Trim();

    /// <summary>The year of "2011", "2011-05" or "2011-05-17"; 0 when there's none.</summary>
    internal static int YearOf(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year > 0
            ? year
            : 0;

    /// <summary>
    /// The genres most people chose: MusicBrainz lists every genre users tagged, each with its votes. The most voted
    /// one, plus (up to three in all) any with at least half as many votes, as "Synth-pop; New wave" ("r&amp;b" becomes
    /// "R&amp;B"); null when there's none. One stray vote next to a well-voted genre doesn't count.
    /// </summary>
    internal static string? TopGenre(IEnumerable<MbGenre>? genres)
    {
        var voted = genres?.Where(g => g.Name.Trim().Length > 0).OrderByDescending(g => g.Count).ToList() ?? [];
        if (voted.Count == 0)
        {
            return null;
        }

        var top = Math.Max(1, voted[0].Count);
        var names = voted.Where(g => g.Count * 2 >= top).Take(3).Select(g => Cased(g.Name.Trim()));
        return Library.SongGenres.Join(names);
    }

    private static string Cased(string name)
    {
        var words = name.Split(' ').Select(w => Acronyms.Contains(w.ToLowerInvariant()) ? w.ToUpperInvariant() : w);
        var text = string.Join(' ', words);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static HashSet<string> Words(string folded) => folded.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    // ---------- Scores

    private static double LengthScore(TimeSpan? length, int? milliseconds)
    {
        if (length is not { } wanted || wanted <= TimeSpan.Zero || milliseconds is not > 0)
        {
            return 0;
        }

        var diff = Math.Abs(wanted.TotalSeconds - milliseconds.Value / 1000.0);
        return diff switch { <= 3 => 1, <= 8 => 0.6, <= 20 => 0.1, _ => -0.6 };
    }

    // A remix, live take, edit... when that's not what was searched for.
    private static double VersionScore(string searched, string found)
    {
        var wanted = VersionWords().Matches(Fold(searched)).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        return VersionWords().Matches(Fold(found)).Any(m => !wanted.Contains(m.Value)) ? -0.6 : 0;
    }

    private static double CountScore(int songs, int tracks) => tracks == 0 ? 0
        : tracks == songs ? 0.8
        : tracks > songs ? Math.Max(0, 0.4 - (tracks - songs) * 0.04)
        : -0.5;

    private static double StatusScore(MbRelease release) => release.Status switch
    {
        "Official" => 1,
        null => 0.5,
        "Bootleg" => -1,
        _ => 0,
    };

    private static double ReleaseScore(MbRelease release)
    {
        var group = release.ReleaseGroup;
        var score = StatusScore(release) * 0.25 + group?.PrimaryType switch
        {
            "Album" => 0.4,
            "EP" => 0.25,
            "Single" => 0.2,
            _ => 0,
        };
        foreach (var type in group?.SecondaryTypes ?? [])
        {
            score += type switch
            {
                "Compilation" => -0.35,
                "Soundtrack" => -0.1,
                "Live" or "Remix" => -0.4,
                "DJ-mix" or "Interview" or "Spokenword" or "Audiobook" or "Audio drama" => -0.5,
                _ => -0.3,
            };
        }

        return score;
    }

    private static string DateKey(string? date) => string.IsNullOrEmpty(date) ? "9999" : date;

    private static (MbMedium? Medium, MbTrack? Track) FirstTrack(MbRelease release)
    {
        foreach (var medium in release.Media ?? [])
        {
            if (medium.Track is { Count: > 0 } tracks)
            {
                return (medium, tracks[0]);
            }
        }

        return (null, null);
    }

    private static string? Kind(MbReleaseGroup? group)
    {
        if (group?.SecondaryTypes?.FirstOrDefault() is { } secondary)
        {
            return secondary switch
            {
                "Remix" => "Remixes",
                "DJ-mix" => "DJ mix",
                "Mixtape/Street" => "Mixtape",
                _ => secondary,
            };
        }

        return group?.PrimaryType;
    }

    // "CD", "2×CD", "12\" Vinyl + CD", "Digital".
    private static string? Format(IEnumerable<MbMedium>? media)
    {
        var parts = new List<string>();
        string? last = null;
        var count = 0;
        foreach (var format in (media ?? []).Select(m => m.Format is "Digital Media" ? "Digital" : m.Format))
        {
            if (format is null)
            {
                continue;
            }

            if (format == last)
            {
                count++;
                continue;
            }

            Flush();
            last = format;
            count = 1;
        }

        Flush();
        return parts.Count == 0 ? null : string.Join(" + ", parts);

        void Flush()
        {
            if (last is not null)
            {
                parts.Add(count > 1 ? $"{count}×{last}" : last);
            }
        }
    }

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]")]
    private static partial Regex Brackets();

    [GeneratedRegex(@"\s+[-–—]\s+[^-–—]*\b(remaster|remastered|live|version|edit|mix|remix|mono|stereo|demo|bonus|acoustic|instrumental)\b.*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionEnding();

    [GeneratedRegex(@"\s+(feat\.?|ft\.?|featuring)\s+.*$", RegexOptions.IgnoreCase)]
    private static partial Regex Featuring();

    [GeneratedRegex(@"\b(remix|mix|edit|version|live|acoustic|instrumental|karaoke|demo|extended|dub|rework|reprise|cover|slowed|sped)\b")]
    private static partial Regex VersionWords();

    // "01 - ", "01. ", "1-01 ", "07_".
    [GeneratedRegex(@"^\s*(\d{1,2}[-.])?\d{1,3}\s*[-.)_]?\s+")]
    private static partial Regex LeadingNumber();
}
