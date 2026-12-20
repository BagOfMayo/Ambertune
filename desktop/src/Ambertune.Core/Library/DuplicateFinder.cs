using System.Text.RegularExpressions;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

public enum DuplicateKind
{
    /// <summary>Every copy has exactly the same sound (the same audio fingerprint): only the tags or file name differ.</summary>
    Identical,

    /// <summary>The same title and artist and about the same length: probably the same song, from another source.</summary>
    Likely,
}

/// <summary>Copies of one song. The suggested copy to keep comes first.</summary>
public sealed class DuplicateGroup
{
    private readonly IReadOnlyDictionary<string, string> _hashes;

    internal DuplicateGroup(DuplicateKind kind, IReadOnlyList<Track> copies, IReadOnlyDictionary<string, string> hashes)
    {
        Kind = kind;
        Copies = copies;
        _hashes = hashes;
        Signature = SignatureOf(copies);
    }

    public DuplicateKind Kind { get; }

    /// <summary>The copies, the suggested one to keep first.</summary>
    public IReadOnlyList<Track> Copies { get; }

    public Track Suggested => Copies[0];

    /// <summary>Identifies the group by its files (to remember "keep them all").</summary>
    public string Signature { get; }

    /// <summary>About how many kilobits a second of sound the copy holds (copies that sound the same get the same number).</summary>
    public int SoundBitrate(Track copy) => DuplicateFinder.SoundBitrate(copy, Copies, _hashes);

    /// <summary>The copy sounds exactly like another copy in the group (worth knowing in a "likely" group).</summary>
    public bool SoundsIdenticalToAnother(Track copy) =>
        _hashes.TryGetValue(copy.FilePath, out var hash)
        && Copies.Any(c => !ReferenceEquals(c, copy) && _hashes.TryGetValue(c.FilePath, out var other) && other == hash);

    /// <summary>The files of a group, lowercase and sorted, one per line.</summary>
    public static string SignatureOf(IEnumerable<Track> copies) =>
        string.Join("\n", copies.Select(c => c.FilePath.ToLowerInvariant()).Order(StringComparer.Ordinal));
}

/// <summary>
/// Finds songs that are in the library more than once: exact copies by audio fingerprint, and likely copies by title,
/// main artist and length (within a few seconds). A song is in one group at most.
/// </summary>
public static partial class DuplicateFinder
{
    /// <summary>How far apart the lengths of likely copies may be.</summary>
    public static readonly TimeSpan LengthTolerance = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How much lower a copy's estimated bitrate may be than the best copy's and still count as the same quality
    /// (tags and covers add to a file's size, so the estimate is a little off; 256 against 320 kbps is lower).
    /// </summary>
    private const double SameQuality = 0.85;

    private static readonly HashSet<string> LosslessExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".flac", ".wav", ".aif", ".aiff", ".ape", ".wv",
    };

    /// <param name="tracks">The library's songs.</param>
    /// <param name="hashes">Audio fingerprints known so far, by path.</param>
    /// <param name="kept">Signatures of groups the user chose to keep whole: those aren't returned.</param>
    /// <param name="playlistCounts">How many playlists each path is in (a copy in playlists is a better one to keep).</param>
    public static IReadOnlyList<DuplicateGroup> Find(IEnumerable<Track> tracks, IReadOnlyDictionary<string, string> hashes,
        IReadOnlySet<string>? kept = null, IReadOnlyDictionary<string, int>? playlistCounts = null)
    {
        var all = tracks.ToList();
        var parent = Enumerable.Range(0, all.Count).ToArray();
        int Root(int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }

            return i;
        }

        void Join(int a, int b) => parent[Root(a)] = Root(b);

        // Exact copies: the same fingerprint.
        var byHash = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < all.Count; i++)
        {
            if (hashes.TryGetValue(all[i].FilePath, out var hash))
            {
                if (byHash.TryGetValue(hash, out var first))
                {
                    Join(i, first);
                }
                else
                {
                    byHash[hash] = i;
                }
            }
        }

        // Likely copies: the same title and main artist (known), lengths within the tolerance of the next one.
        var byName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < all.Count; i++)
        {
            var track = all[i];
            var title = TitleKey(track.Title);
            var artist = LibraryIndex.GenreKey(LibraryIndex.MainArtist(track)); // letters and digits, lowercase
            if (title.Length == 0 || track.Duration <= TimeSpan.Zero
                || LibraryIndex.MainArtist(track).Equals(Track.UnknownArtist, StringComparison.OrdinalIgnoreCase) || artist.Length == 0)
            {
                continue;
            }

            var key = artist + "\u001F" + title;
            if (!byName.TryGetValue(key, out var list))
            {
                byName[key] = list = [];
            }

            list.Add(i);
        }

        foreach (var list in byName.Values.Where(l => l.Count > 1))
        {
            list.Sort((a, b) => all[a].Duration.CompareTo(all[b].Duration));
            for (var k = 1; k < list.Count; k++)
            {
                if (all[list[k]].Duration - all[list[k - 1]].Duration <= LengthTolerance)
                {
                    Join(list[k], list[k - 1]);
                }
            }
        }

        var groups = new List<DuplicateGroup>();
        foreach (var members in Enumerable.Range(0, all.Count).GroupBy(Root).Where(g => g.Count() > 1))
        {
            var copies = members.Select(i => all[i]).ToList();
            var best = BestQuality(copies, hashes);
            copies.Sort((a, b) => CompareForKeeping(a, b, best, playlistCounts));
            var firstHash = hashes.GetValueOrDefault(copies[0].FilePath);
            var identical = firstHash is not null && copies.All(c => hashes.GetValueOrDefault(c.FilePath) == firstHash);
            var group = new DuplicateGroup(identical ? DuplicateKind.Identical : DuplicateKind.Likely, copies, hashes);
            if (kept is null || !kept.Contains(group.Signature))
            {
                groups.Add(group);
            }
        }

        // Exact copies first, then by title.
        return groups
            .OrderBy(g => g.Kind)
            .ThenBy(g => g.Suggested.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.Suggested.Artist, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The title likely copies are matched by: lowercase letters and digits, without video-site extras in brackets
    /// ("(Official Video)", "[Lyrics]", "(HD)"...). "(Live)" or "(Remix)" stay: those are other versions.
    /// </summary>
    public static string TitleKey(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return "";
        }

        var cleaned = VideoExtras().Replace(title.ToLowerInvariant(), " ");
        var words = WordRuns().Matches(cleaned).Select(m => m.Value);
        return string.Join(' ', words);
    }

    /// <summary>"MP3", "FLAC", "M4A"...</summary>
    public static string FormatOf(Track track) => Path.GetExtension(track.FilePath).TrimStart('.').ToUpperInvariant();

    public static bool IsLossless(Track track) => LosslessExtensions.Contains(Path.GetExtension(track.FilePath));

    /// <summary>About how many kilobits a second the file holds (from its size and length; tags count too). 0 if unknown.</summary>
    public static int EstimatedBitrate(Track track) =>
        track.Duration.TotalSeconds < 1 || track.FileSize <= 0 ? 0 : (int)Math.Round(track.FileSize * 8 / track.Duration.TotalSeconds / 1000);

    /// <summary>
    /// About how many kilobits a second of sound a copy holds. Copies with the same fingerprint have the same sound, so
    /// they all get the smallest file's estimate (the rest of a bigger file is tags and covers).
    /// </summary>
    internal static int SoundBitrate(Track copy, IEnumerable<Track> copies, IReadOnlyDictionary<string, string> hashes) =>
        hashes.TryGetValue(copy.FilePath, out var hash)
            ? copies.Where(c => ReferenceEquals(c, copy) || hashes.GetValueOrDefault(c.FilePath) == hash).Min(EstimatedBitrate)
            : EstimatedBitrate(copy);

    /// <summary>How much song info a copy has (cover, album, year, genre, track number, artist): more is better.</summary>
    public static int InfoScore(Track track) =>
        (track.CoverId is not null ? 1 : 0)
        + (string.IsNullOrWhiteSpace(track.Album) || track.Album == Track.UnknownAlbum ? 0 : 1)
        + (track.Year > 0 ? 1 : 0)
        + (string.IsNullOrWhiteSpace(track.Genre) ? 0 : 1)
        + (track.TrackNumber > 0 ? 1 : 0)
        + (track.Artist == Track.UnknownArtist ? 0 : 1);

    // The copies of the best sound in a group: lossless ones if there are any, and of those the ones whose sound
    // bitrate is close to the highest (copies with the same fingerprint count the same).
    private static HashSet<Track> BestQuality(IReadOnlyList<Track> copies, IReadOnlyDictionary<string, string> hashes)
    {
        var lossless = copies.Any(IsLossless);
        var candidates = copies.Where(c => IsLossless(c) == lossless).ToList();
        int Sound(Track copy) => SoundBitrate(copy, candidates, hashes);

        var highest = candidates.Max(Sound);
        return new HashSet<Track>(candidates.Where(c => Sound(c) >= highest * SameQuality), ReferenceEqualityComparer.Instance);
    }

    // The better copy to keep first: of the best sound, then more song info, liked, in more playlists, added earlier.
    private static int CompareForKeeping(Track a, Track b, HashSet<Track> best, IReadOnlyDictionary<string, int>? playlistCounts)
    {
        var result = best.Contains(b).CompareTo(best.Contains(a));
        if (result == 0)
        {
            result = InfoScore(b).CompareTo(InfoScore(a));
        }

        if (result == 0)
        {
            result = b.IsLiked.CompareTo(a.IsLiked);
        }

        if (result == 0 && playlistCounts is not null)
        {
            result = playlistCounts.GetValueOrDefault(b.FilePath).CompareTo(playlistCounts.GetValueOrDefault(a.FilePath));
        }

        if (result == 0)
        {
            result = a.DateAddedUtcTicks.CompareTo(b.DateAddedUtcTicks);
        }

        return result != 0 ? result : string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"[\(\[][^\)\]]*\b(?:official|video|audio|lyrics?|visuali[sz]er|hd|hq|4k|mv)\b[^\)\]]*[\)\]]", RegexOptions.CultureInvariant)]
    private static partial Regex VideoExtras();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRuns();
}
