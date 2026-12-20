using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>
/// What the cache knows about a file, used to skip unchanged files, and to follow a renamed one (its song's length).
/// </summary>
public sealed record KnownFile(string Path, long Size, long ModifiedUtcTicks, TimeSpan Duration = default);

/// <summary>Tag-reading progress: <see cref="Processed"/> of <see cref="Total"/> new or changed files.</summary>
public sealed record ScanProgress(int Processed, int Total);

public sealed record ScanResult(bool FolderMissing, int FilesFound, int FilesRead, IReadOnlyList<string> RemovedPaths)
{
    /// <summary>
    /// Files renamed or moved outside Ambertune since the last scan (see <see cref="RenameFinder"/>): the songs stored
    /// under their old names. They're in neither <see cref="RemovedPaths"/> nor the batches, and nothing about them is
    /// stored yet (<see cref="TrackRepository.FollowRenames"/> does that).
    /// </summary>
    public IReadOnlyList<RenamedFile> Renamed { get; init; } = [];
}

/// <summary>
/// A file renamed or moved outside Ambertune: the song stored under <see cref="OldPath"/> is in it now. <see cref="Track"/>
/// was read from the file; <see cref="AudioHash"/> is its fingerprint when the scan worked it out.
/// </summary>
public sealed record RenamedFile(string OldPath, Track Track, string? AudioHash = null);

/// <summary>
/// Finds audio files under a folder, compares them with the cache (by size and modification time),
/// reads tags only for new or changed files, and writes the results to the database. Files renamed or moved since the
/// last scan are found (<see cref="RenameFinder"/>) and returned for the library to follow.
/// Runs synchronously; callers put it on a background thread.
/// </summary>
public sealed class LibraryScanner
{
    private const int BatchSize = 40;
    private readonly TrackRepository _repository;
    private readonly CoverStore _covers;

    public LibraryScanner(TrackRepository repository, CoverStore covers)
    {
        _repository = repository;
        _covers = covers;
    }

    public ScanResult Scan(
        string rootFolder,
        IReadOnlyCollection<KnownFile> known,
        IProgress<IReadOnlyList<Track>>? batches = null,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // A missing folder (unplugged drive, renamed folder) must never wipe the library.
        if (!Directory.Exists(rootFolder))
        {
            return new ScanResult(FolderMissing: true, 0, 0, []);
        }

        var knownByPath = new Dictionary<string, KnownFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in known)
        {
            knownByPath[file.Path] = file;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var toRead = new List<FileInfo>();
        foreach (var file in EnumerateAudioFiles(rootFolder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            seen.Add(file.FullName);
            if (knownByPath.TryGetValue(file.FullName, out var cached)
                && cached.Size == file.Length
                && cached.ModifiedUtcTicks == file.LastWriteTimeUtc.Ticks)
            {
                continue;
            }

            toRead.Add(file);
        }

        // Gone files may have been renamed or moved: paired with new files by size and time now, by fingerprint as the
        // new files are read. Their rows stay until then (a scan stopped half way leaves them for the next one).
        var finder = new RenameFinder(known.Where(k => !seen.Contains(k.Path)).ToList());
        var fresh = toRead.Where(f => !knownByPath.ContainsKey(f.FullName)).ToList();
        var byFileState = finder.PairByFileState(fresh);
        if (fresh.Count > byFileState.Count && finder.HasUnpairedIn(rootFolder))
        {
            finder.UseFingerprints(rootFolder, _repository.GetAudioHashes());
        }

        progress?.Report(new ScanProgress(0, toRead.Count));
        var processed = 0;
        var renamed = new List<RenamedFile>();
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4),
            CancellationToken = cancellationToken,
        };

        foreach (var chunk in toRead.Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tracks = new Track[chunk.Length];
            var fingerprints = new string?[chunk.Length];
            Parallel.For(0, chunk.Length, parallel, i =>
            {
                tracks[i] = ReadTrack(chunk[i]);
                if (!knownByPath.ContainsKey(chunk[i].FullName) && !byFileState.ContainsKey(chunk[i].FullName)
                    && finder.MayBeRetagged(tracks[i]))
                {
                    fingerprints[i] = TryFingerprint(chunk[i], cancellationToken);
                }
            });

            var stored = new List<Track>(chunk.Length);
            for (var i = 0; i < chunk.Length; i++)
            {
                if (byFileState.TryGetValue(chunk[i].FullName, out var gone))
                {
                    renamed.Add(new RenamedFile(gone.Path, tracks[i]));
                }
                else if (fingerprints[i] is { } fingerprint && finder.PairByFingerprint(chunk[i].FullName, fingerprint) is { } retagged)
                {
                    renamed.Add(new RenamedFile(retagged.Path, tracks[i], fingerprint));
                }
                else
                {
                    stored.Add(tracks[i]);
                }
            }

            _repository.Upsert(stored);
            for (var i = 0; i < chunk.Length; i++)
            {
                // A new song fingerprinted for nothing: its fingerprint is kept, so it isn't worked out again.
                if (fingerprints[i] is { } fingerprint && stored.Contains(tracks[i]))
                {
                    _repository.SaveAudioHash(tracks[i].FilePath, tracks[i].FileSize, tracks[i].ModifiedUtcTicks, fingerprint);
                }
            }

            processed += chunk.Length;
            if (stored.Count > 0)
            {
                batches?.Report(stored);
            }

            progress?.Report(new ScanProgress(processed, toRead.Count));
        }

        var removed = finder.Unpaired.Select(k => k.Path).ToList();
        _repository.DeleteByPaths(removed);
        return new ScanResult(FolderMissing: false, seen.Count, toRead.Count, removed) { Renamed = renamed };
    }

    // The file's audio fingerprint, or null when it can't be read now.
    private static string? TryFingerprint(FileInfo file, CancellationToken cancellationToken)
    {
        try
        {
            return AudioHash.Compute(file.FullName, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not fingerprint '{file.FullName}' to see whether it was renamed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Reads a file's tags (and stores its cover) into a track, falling back to the file name for anything missing.</summary>
    /// <param name="protectCover">Keep the cleanup away from the cover until the track is saved (outside a scan).</param>
    public Track ReadTrack(FileInfo file, bool protectCover = false)
    {
        TrackMetadata? tags = null;
        try
        {
            tags = TagReader.Read(file.FullName);
        }
        catch (Exception ex)
        {
            // Corrupt or unusual files still appear in the library (named after the file).
            Log.Warn($"Could not read tags from '{file.FullName}': {ex.Message}");
        }

        string? coverId = null;
        if (tags?.CoverData is { Length: > 0 } cover)
        {
            try
            {
                coverId = _covers.Save(cover, protectFromCleanup: protectCover);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Could not cache the cover of '{file.FullName}'.", ex);
            }
        }

        return BuildTrack(file, tags, coverId);
    }

    /// <summary>
    /// A track from tags read earlier (or none). The file name fills in a missing title, and the artist only for a
    /// file without song info (no title or artist tag): a tagged song with a blank artist is "Unknown Artist".
    /// </summary>
    public static Track BuildTrack(FileInfo file, TrackMetadata? tags, string? coverId)
    {
        var (guessedArtist, guessedTitle) = FileNameParser.Parse(file.FullName);

        // "Artist - Title" in the file name only counts for a file with no title tag: a cleared artist stays cleared
        // (even in a file "Save and rename" named "Artist - Title"), and "Song - Game OST Soundtrack" isn't an artist.
        if (tags?.Title is not null)
        {
            guessedArtist = null;
        }

        return new Track
        {
            FilePath = file.FullName,
            FileSize = file.Length,
            ModifiedUtcTicks = file.LastWriteTimeUtc.Ticks,
            DateAddedUtcTicks = DateTime.UtcNow.Ticks,
            Title = tags?.Title ?? guessedTitle,
            Artist = tags?.Artist ?? guessedArtist ?? Track.UnknownArtist,
            Album = tags?.Album ?? Track.UnknownAlbum,
            AlbumArtist = tags?.AlbumArtist,
            TrackNumber = tags?.TrackNumber ?? 0,
            DiscNumber = tags?.DiscNumber ?? 0,
            Year = tags?.Year ?? 0,
            Genre = tags?.Genre,
            Rating = tags?.Rating ?? 0,
            Loudness = tags?.ReplayGainTrackGain is { } gain ? Playback.Loudness.FromReplayGain(gain) : null,
            Peak = tags?.ReplayGainTrackGain is null ? null : tags.ReplayGainTrackPeak,
            Duration = tags?.Duration ?? TimeSpan.Zero,
            EmbeddedCoverId = coverId,
        };
    }

    private static IEnumerable<FileInfo> EnumerateAudioFiles(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
        };
        return new DirectoryInfo(root).EnumerateFiles("*", options).Where(f => AudioFormats.IsSupported(f.Name));
    }
}
