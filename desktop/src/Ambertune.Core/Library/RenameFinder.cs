using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>
/// Finds files renamed or moved outside Ambertune (in File Explorer, or by another app) since the last scan, so their
/// songs keep what Ambertune knows about them (likes, playlist places, plays, when they were added...) instead of
/// leaving the library and coming back as new songs. It pairs a file that is gone with one that is new, in one scan:
/// <list type="number">
/// <item>by size and modification time, which renaming or moving a file keeps (so does copying it in File Explorer):
/// first a new file of the same name (moved to another folder), then the only gone file that fits (several copies of
/// one file: the first);</item>
/// <item>by audio fingerprint (<see cref="AudioHash"/>), for a file another app renamed after changing its song info.
/// Only gone files in the folder being scanned whose fingerprint is known take part, and only new files of the same
/// type and about the same length are fingerprinted, as that reads the whole file. A gone file of the same name goes
/// first.</item>
/// </list>
/// A gone file pairs with one new file at most. Not thread-safe, except <see cref="MayBeRetagged"/> while nothing pairs.
/// </summary>
internal sealed class RenameFinder
{
    // Lengths this close count as the same: the length stored may be the player's or the frame count's.
    private static readonly TimeSpan LengthTolerance = TimeSpan.FromSeconds(2);

    private readonly IReadOnlyList<KnownFile> _gone;
    private readonly HashSet<string> _paired = new(StringComparer.OrdinalIgnoreCase);

    // Gone files with a known fingerprint, shortest first.
    private (KnownFile File, string Fingerprint)[] _fingerprinted = [];

    public RenameFinder(IReadOnlyList<KnownFile> gone) => _gone = gone;

    /// <summary>The gone files that aren't paired (yet).</summary>
    public IEnumerable<KnownFile> Unpaired => _gone.Where(g => !_paired.Contains(g.Path));

    /// <summary>Pairs new files with gone ones of the same size and modification time: new path → gone file.</summary>
    public Dictionary<string, KnownFile> PairByFileState(IReadOnlyList<FileInfo> fresh)
    {
        var pairs = new Dictionary<string, KnownFile>(StringComparer.OrdinalIgnoreCase);
        if (_gone.Count == 0 || fresh.Count == 0)
        {
            return pairs;
        }

        var byState = _gone.GroupBy(g => (g.Size, g.ModifiedUtcTicks)).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var sameNameOnly in new[] { true, false })
        {
            foreach (var file in fresh)
            {
                if (pairs.ContainsKey(file.FullName)
                    || !byState.TryGetValue((file.Length, file.LastWriteTimeUtc.Ticks), out var candidates))
                {
                    continue;
                }

                var open = candidates.Where(c => !_paired.Contains(c.Path));
                var pick = sameNameOnly ? open.FirstOrDefault(c => SameName(c.Path, file.FullName)) : open.FirstOrDefault();
                if (pick is not null)
                {
                    pairs[file.FullName] = pick;
                    _paired.Add(pick.Path);
                }
            }
        }

        return pairs;
    }

    /// <summary>Whether any gone file not paired yet is in <paramref name="folder"/> (worth looking up fingerprints for).</summary>
    public bool HasUnpairedIn(string folder) => Unpaired.Any(g => IsIn(g.Path, folder));

    /// <summary>
    /// Gets ready to pair by fingerprint: the gone files not paired yet, in <paramref name="folder"/>, whose fingerprints
    /// are known (<paramref name="fingerprints"/>: path → fingerprint).
    /// </summary>
    public void UseFingerprints(string folder, IReadOnlyDictionary<string, string> fingerprints) =>
        _fingerprinted = Unpaired
            .Where(g => IsIn(g.Path, folder))
            .Select(g => (File: g, Fingerprint: fingerprints.GetValueOrDefault(g.Path)))
            .Where(g => g.Fingerprint is not null)
            .Select(g => (g.File, g.Fingerprint!))
            .OrderBy(g => g.File.Duration)
            .ToArray();

    /// <summary>
    /// Whether a new file's song may be a gone one with other song info: one of the same type and about the same length
    /// has a fingerprint and isn't paired. Safe to call from several threads while nothing pairs.
    /// </summary>
    public bool MayBeRetagged(Track track)
    {
        var at = FirstNotShorterThan(track.Duration - LengthTolerance);
        for (; at < _fingerprinted.Length && _fingerprinted[at].File.Duration <= track.Duration + LengthTolerance; at++)
        {
            var gone = _fingerprinted[at].File;
            if (!_paired.Contains(gone.Path) && SameType(gone.Path, track.FilePath))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The gone file with this fingerprint (one of the same name first), now paired with the new file; null when none.</summary>
    public KnownFile? PairByFingerprint(string path, string fingerprint)
    {
        var open = _fingerprinted
            .Where(g => g.Fingerprint == fingerprint && !_paired.Contains(g.File.Path))
            .Select(g => g.File)
            .ToList();
        var pick = open.FirstOrDefault(g => SameName(g.Path, path)) ?? open.FirstOrDefault();
        if (pick is not null)
        {
            _paired.Add(pick.Path);
        }

        return pick;
    }

    private int FirstNotShorterThan(TimeSpan duration)
    {
        int low = 0, high = _fingerprinted.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_fingerprinted[middle].File.Duration < duration)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static bool SameName(string a, string b) =>
        string.Equals(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);

    private static bool SameType(string a, string b) =>
        string.Equals(Path.GetExtension(a), Path.GetExtension(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsIn(string path, string folder)
    {
        var prefix = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
