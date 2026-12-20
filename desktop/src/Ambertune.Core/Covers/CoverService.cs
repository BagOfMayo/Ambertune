using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Covers;

/// <summary>Progress of writing a cover into files: <see cref="Done"/> of <see cref="Total"/>.</summary>
public readonly record struct CoverProgress(int Done, int Total);

/// <summary>What happened when a cover was set on a group of songs.</summary>
/// <param name="Songs">Songs the cover was for.</param>
/// <param name="Written">Files that now contain the cover.</param>
/// <param name="Waiting">Files that were in use (or unavailable): the cover shows already and goes into them later.</param>
/// <param name="NotWritable">Files that can't be changed (read-only or damaged); they keep the cover they had.</param>
public sealed record CoverResult(int Songs, int Written, int Waiting, int NotWritable);

/// <summary>
/// Sets cover pictures on songs by writing them into the music files, one file at a time in the background. A song's
/// cover always lives in its own file, never only in Ambertune. A file that is in use (such as the song playing) is
/// written as soon as it is free, even after a restart; meanwhile the new cover already shows. A file that can't be
/// changed keeps the cover it had. Use from the UI thread.
/// </summary>
public sealed class CoverService
{
    private readonly CoverStore _store;
    private readonly TrackRepository _tracks;
    private readonly PendingCoverWriteRepository _pendingWrites;
    private readonly LibraryService _library;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _waiting = new(StringComparer.OrdinalIgnoreCase);

    public CoverService(CoverStore store, TrackRepository tracks, PendingCoverWriteRepository pendingWrites, LibraryService library)
    {
        _store = store;
        _tracks = tracks;
        _pendingWrites = pendingWrites;
        _library = library;
    }

    private enum OutcomeKind
    {
        Written,
        Waiting,
        NotWritable,
    }

    /// <summary>True while covers wait for their file to be free (known once <see cref="RetryWaitingAsync"/> has run).</summary>
    public bool HasWaitingWrites => _waiting.Count > 0;

    /// <summary>Writes <paramref name="image"/> as the cover of every song in <paramref name="tracks"/>.</summary>
    public async Task<CoverResult> SetCoverAsync(IReadOnlyList<Track> tracks, byte[] image, IProgress<CoverProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(image);

        // Library songs only (a playlist's missing entry is just a placeholder), each file once.
        var songs = tracks
            .Where(t => ReferenceEquals(_library.FindTrack(t.FilePath), t))
            .DistinctBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (songs.Count == 0)
        {
            return new CoverResult(0, 0, 0, 0);
        }

        await _gate.WaitAsync();
        try
        {
            var coverId = await Task.Run(() => _store.Save(image));

            // Files that already contain exactly this picture need nothing. The others are queued first, so writes cut
            // short (the app closed) resume on the next start; the newest choice replaces anything still queued.
            var toWrite = songs.Where(s => s.EmbeddedCoverId != coverId).ToList();
            var done = songs.Except(toWrite).Where(s => s.CustomCoverId is not null).ToList();
            var allPaths = songs.Select(s => s.FilePath).ToList();
            var writePaths = toWrite.Select(s => s.FilePath).ToList();
            await Task.Run(() =>
            {
                _pendingWrites.Delete(allPaths);
                _pendingWrites.Add(writePaths, coverId);
                foreach (var song in done)
                {
                    _tracks.SetCustomCover(song.FilePath, null); // an older write that was still waiting is no longer needed
                }
            });

            foreach (var song in done)
            {
                song.CustomCoverId = null;
            }

            _waiting.ExceptWith(allPaths);
            _waiting.UnionWith(writePaths);
            int written = songs.Count - toWrite.Count, waiting = 0, notWritable = 0;
            for (var i = 0; i < toWrite.Count; i++)
            {
                progress?.Report(new CoverProgress(i, toWrite.Count));
                var song = toWrite[i];
                var (kind, state) = await Task.Run(() => Write(song.FilePath, image, coverId));
                Apply(song, kind, state, coverId);
                switch (kind)
                {
                    case OutcomeKind.Written:
                        written++;
                        break;
                    case OutcomeKind.Waiting:
                        waiting++;
                        break;
                    default:
                        notWritable++;
                        break;
                }
            }

            progress?.Report(new CoverProgress(toWrite.Count, toWrite.Count));
            _library.NotifyCoversChanged(songs);
            return new CoverResult(songs.Count, written, waiting, notWritable);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Writes covers that are waiting for their file (it was in use, e.g. playing). Call once the library has loaded,
    /// and whenever a file may have been released. Does nothing while a cover is being set.
    /// </summary>
    public async Task RetryWaitingAsync()
    {
        if (!await _gate.WaitAsync(0))
        {
            return;
        }

        var changed = new List<Track>();
        try
        {
            var rows = await Task.Run(_pendingWrites.GetAll);
            _waiting.Clear();
            _waiting.UnionWith(rows.Select(r => r.Path));
            foreach (var row in rows)
            {
                if (Resolve(row) is not { } song)
                {
                    await Task.Run(() => Forget(row.Path));
                    _waiting.Remove(row.Path);
                    continue;
                }

                var image = await File.ReadAllBytesAsync(_store.GetPath(row.CoverId));
                var (kind, state) = await Task.Run(() => Write(row.Path, image, row.CoverId));
                Apply(song, kind, state, row.CoverId);
                if (kind != OutcomeKind.Waiting)
                {
                    changed.Add(song);
                }
            }
        }
        finally
        {
            // A listener that fails mustn't keep the lock (every later cover save would wait for it forever).
            try
            {
                _library.NotifyCoversChanged(changed);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>Like <see cref="RetryWaitingAsync"/>, but synchronous and within a time limit (for when the app closes).</summary>
    public void FlushWaiting(TimeSpan timeLimit)
    {
        if (!_gate.Wait(0))
        {
            return; // a batch is still running; what's left of it resumes on the next start
        }

        try
        {
            var stopwatch = Stopwatch.StartNew();
            foreach (var row in _pendingWrites.GetAll())
            {
                if (stopwatch.Elapsed > timeLimit)
                {
                    break;
                }

                if (Resolve(row) is not { } song)
                {
                    Forget(row.Path);
                    continue;
                }

                var (kind, state) = Write(row.Path, File.ReadAllBytes(_store.GetPath(row.CoverId)), row.CoverId);
                Apply(song, kind, state, row.CoverId);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Warn("Writing waiting covers failed.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    // The song a queued write is for, or null when it is no longer wanted (the song left the library or the picture is gone).
    private Track? Resolve(PendingCoverWrite row) =>
        _library.FindTrack(row.Path) is { } song && _store.Exists(row.CoverId) ? song : null;

    private void Forget(string path)
    {
        _pendingWrites.Delete([path]);
        _tracks.SetCustomCover(path, null);
    }

    // Background thread: file and database work only.
    private (OutcomeKind Kind, CoverState? State) Write(string path, byte[] image, string coverId)
    {
        try
        {
            TagWriter.WriteCover(path, image);
            var file = new FileInfo(path);
            var state = new CoverState(path, file.Length, file.LastWriteTimeUtc.Ticks, coverId, CustomCoverId: null);
            _tracks.SaveCoverStates([state]);
            _pendingWrites.Delete([path]);
            return (OutcomeKind.Written, state);
        }
        catch (TagWriteException ex) when (ex.Reason is TagWriteFailure.InUse or TagWriteFailure.Missing)
        {
            // Stays queued. The new cover shows meanwhile, so the song doesn't look unchanged until it's free.
            _tracks.SetCustomCover(path, coverId);
            return (OutcomeKind.Waiting, null);
        }
        catch (TagWriteException ex)
        {
            Log.Warn($"Could not write the cover into '{path}' ({ex.Reason}); it keeps its old cover.", ex.InnerException ?? ex);
            Forget(path);
            return (OutcomeKind.NotWritable, null);
        }
    }

    // UI thread: update the song the views are bound to.
    private void Apply(Track song, OutcomeKind kind, CoverState? state, string coverId)
    {
        switch (kind)
        {
            case OutcomeKind.Waiting:
                _waiting.Add(song.FilePath);
                song.CustomCoverId = coverId;
                break;
            case OutcomeKind.Written:
                // Set the file's cover before dropping the waiting one, so the shown picture never flickers.
                _waiting.Remove(song.FilePath);
                song.FileSize = state!.FileSize;
                song.ModifiedUtcTicks = state.ModifiedUtcTicks;
                song.EmbeddedCoverId = state.EmbeddedCoverId;
                song.CustomCoverId = null;
                break;
            default:
                _waiting.Remove(song.FilePath);
                song.CustomCoverId = null;
                break;
        }
    }
}
