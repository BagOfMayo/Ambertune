using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Import;
using Ambertune.Core.Models;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Library;

/// <summary>What happened when song info was saved.</summary>
/// <param name="Saved">Files that now contain the new info.</param>
/// <param name="Waiting">Files that were in use: the library shows the new info already, and the file gets it later.</param>
/// <param name="NotWritable">Files that can't be changed (read-only or damaged); they keep their old info.</param>
/// <param name="Renamed">Files that got a new name (from the file name pattern, "Artist - Title" by default).</param>
public sealed record TagEditResult(int Saved, int Waiting, int NotWritable, int Renamed = 0);

/// <summary>
/// Saves edited song info (title, artist, album...) into the music files, one at a time in the background. After a
/// file is written it is read again, so the library shows exactly what the file now contains. A file that is in use
/// (the song playing) is written as soon as it is free, even after a restart. On request, files are also renamed after
/// their info, by the file name pattern set in Settings ("Artist - Title" by default; playlists follow). Use from the UI
/// thread.
/// </summary>
public sealed class TagEditService
{
    private readonly LibraryService _library;
    private readonly LibraryScanner _scanner;
    private readonly TrackRepository _tracks;
    private readonly PendingTagWriteRepository _pending;
    private readonly PlaylistRepository _playlists;
    private readonly AppSettings? _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _waiting = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="settings">Where the file name pattern is set; without it, files are named "Artist - Title".</param>
    public TagEditService(LibraryService library, LibraryScanner scanner, TrackRepository tracks, PendingTagWriteRepository pending,
        PlaylistRepository playlists, AppSettings? settings = null)
    {
        _library = library;
        _scanner = scanner;
        _tracks = tracks;
        _pending = pending;
        _playlists = playlists;
        _settings = settings;
    }

    /// <summary>How renamed files are named (<see cref="FileNamePattern"/>): the pattern from Settings, or the default.</summary>
    public string RenamePattern => FileNamePattern.OrDefault(_settings?.RenamePattern);

    private enum Outcome
    {
        Saved,
        Waiting,
        NotWritable,
    }

    // One file's result: the song as read back (or as shown meanwhile), and its old path when it was renamed.
    private sealed record WriteResult(Outcome Outcome, Track? Scanned, string? OldPath = null);

    /// <summary>
    /// Song info was saved (into the files, or waiting for a file in use): the songs' paths (new ones for renamed files).
    /// Raised on the UI thread, after the library has the new info.
    /// </summary>
    public event EventHandler<IReadOnlyList<string>>? Saved;

    /// <summary>True while edits wait for their file to be free (known once <see cref="RetryWaitingAsync"/> has run).</summary>
    public bool HasWaitingWrites => _waiting.Count > 0;

    /// <summary>
    /// A song's lyrics for showing: what's stored in its file (with lyrics still waiting for the file, while it plays,
    /// applied on top), else the .lrc file next to it. Null when it has none.
    /// </summary>
    public Task<SongLyrics?> ReadLyricsAsync(string path) => Task.Run(() =>
    {
        string? text;
        if (_pending.Get(path) is { Lyrics: { } waiting })
        {
            text = SongLyrics.Normalize(waiting);
        }
        else
        {
            try
            {
                using var file = TagLib.File.Create(path);
                text = LyricsReader.ReadEmbedded(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
            {
                text = null;
            }
        }

        if (SongLyrics.Parse(text) is { } lyrics)
        {
            return lyrics;
        }

        try
        {
            return LyricsReader.LrcFileFor(path) is { } lrc ? SongLyrics.Parse(File.ReadAllText(lrc), lrc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    });

    /// <summary>
    /// The info tags of each file, for the editor: as stored, with edits still waiting for the file applied on top (the
    /// library shows those already). A file that can't be read shows what the library knows about it.
    /// </summary>
    public Task<IReadOnlyList<SongTags>> ReadTagsAsync(IReadOnlyList<Track> tracks)
    {
        var songs = tracks.Select(t => (t.FilePath, Fallback: SongTags.From(t))).ToList();
        return Task.Run<IReadOnlyList<SongTags>>(() => songs
            .Select(song =>
            {
                var tags = ReadTags(song.FilePath) ?? song.Fallback;
                return _pending.Get(song.FilePath) is { } waiting ? waiting.ApplyTo(tags) : tags;
            })
            .ToList());
    }

    /// <summary>Writes each song's changes into its file (and renames it, if asked) and updates the library.</summary>
    public async Task<TagEditResult> SaveAsync(IReadOnlyList<(Track Track, TagChanges Changes)> edits, IProgress<CoverProgress>? progress = null,
        bool renameFiles = false)
    {
        var work = edits
            .Select(e => (e.Track, Changes: renameFiles ? e.Changes with { RenameFile = true } : e.Changes))
            .Where(e => !e.Changes.IsEmpty && ReferenceEquals(_library.FindTrack(e.Track.FilePath), e.Track))
            .ToList();
        if (work.Count == 0)
        {
            return new TagEditResult(0, 0, 0);
        }

        await _gate.WaitAsync();
        var results = new List<WriteResult>();
        int saved = 0, waiting = 0, notWritable = 0;
        try
        {
            for (var i = 0; i < work.Count; i++)
            {
                progress?.Report(new CoverProgress(i, work.Count));
                var (track, changes) = work[i];
                var path = track.FilePath;
                var cover = track.EmbeddedCoverId;
                var result = await Task.Run(() => Write(path, changes, cover));
                results.Add(result);
                Count(result.Outcome, result.Scanned?.FilePath ?? path, ref saved, ref waiting, ref notWritable);
            }

            progress?.Report(new CoverProgress(work.Count, work.Count));
        }
        finally
        {
            // Listeners re-sort and regroup once, at the end. One that fails mustn't keep the lock: every later save
            // would wait for it forever (its error still reaches the caller).
            try
            {
                Apply(results);
            }
            finally
            {
                _gate.Release();
            }
        }

        return new TagEditResult(saved, waiting, notWritable, results.Count(r => r.OldPath is not null));
    }

    /// <summary>Writes edits that were waiting for their file. Call when a file may have been released.</summary>
    public async Task RetryWaitingAsync()
    {
        if (!await _gate.WaitAsync(0))
        {
            return;
        }

        var results = new List<WriteResult>();
        try
        {
            var rows = await Task.Run(_pending.GetAll);
            _waiting.Clear();
            _waiting.UnionWith(rows.Select(r => r.Path));
            foreach (var (path, _) in rows)
            {
                if (_library.FindTrack(path) is not { } track)
                {
                    await Task.Run(() => _pending.Delete(path)); // the song left the library
                    _waiting.Remove(path);
                    continue;
                }

                var cover = track.EmbeddedCoverId;
                var result = await Task.Run(() => Write(path, new TagChanges(), cover));
                results.Add(result);
                int s = 0, w = 0, n = 0;
                Count(result.Outcome, path, ref s, ref w, ref n);
            }
        }
        finally
        {
            try
            {
                Apply(results);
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
            return;
        }

        try
        {
            var stopwatch = Stopwatch.StartNew();
            foreach (var (path, _) in _pending.GetAll())
            {
                if (stopwatch.Elapsed > timeLimit)
                {
                    break;
                }

                if (_library.FindTrack(path) is { } track)
                {
                    Write(path, new TagChanges(), track.EmbeddedCoverId);
                }
                else
                {
                    _pending.Delete(path);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Warn("Writing waiting song info failed.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    // UI thread: renamed songs keep their identity (queue, playlists) under the new path; the rest update in place.
    private void Apply(List<WriteResult> results)
    {
        foreach (var result in results.Where(r => r is { OldPath: not null, Scanned: not null }))
        {
            _library.ApplyRename(result.OldPath!, result.Scanned!);
        }

        _library.ApplyScanned(results.Where(r => r is { OldPath: null, Scanned: not null }).Select(r => r.Scanned!).ToList());
        var paths = results.Select(r => r.Scanned?.FilePath).OfType<string>().ToList();
        if (paths.Count > 0)
        {
            Saved?.Invoke(this, paths);
        }
    }

    private void Count(Outcome outcome, string path, ref int saved, ref int waiting, ref int notWritable)
    {
        switch (outcome)
        {
            case Outcome.Saved:
                saved++;
                _waiting.Remove(path);
                break;
            case Outcome.Waiting:
                waiting++;
                _waiting.Add(path);
                break;
            default:
                notWritable++;
                _waiting.Remove(path);
                break;
        }
    }

    // Background thread: file and database work only. Anything still waiting for this file is written along with it.
    private WriteResult Write(string path, TagChanges changes, string? embeddedCoverId)
    {
        var all = _pending.Get(path)?.MergedWith(changes) ?? changes;
        if (all.IsEmpty)
        {
            return new WriteResult(Outcome.Saved, null);
        }

        try
        {
            TagWriter.WriteTags(path, all);
            var target = all.FileName is { } name ? RenameTo(path, name) : all.RenameFile ? Rename(path) : path;
            if (target != path)
            {
                _tracks.RenamePath(path, target);
                _playlists.RepointPaths(path, target);
                _pending.Delete(path);
            }

            var scanned = _scanner.ReadTrack(new FileInfo(target), protectCover: true);
            _tracks.Upsert([scanned]);
            _pending.Delete(target);
            return new WriteResult(Outcome.Saved, scanned, target == path ? null : path);
        }
        catch (TagWriteException ex) when (ex.Reason is TagWriteFailure.InUse or TagWriteFailure.Missing)
        {
            _pending.Save(path, all);
            return new WriteResult(Outcome.Waiting, ShowNow(path, all, embeddedCoverId));
        }
        catch (TagWriteException ex)
        {
            Log.Warn($"Could not save song info into '{path}' ({ex.Reason}).", ex.InnerException ?? ex);
            _pending.Delete(path);
            return new WriteResult(Outcome.NotWritable, null);
        }
    }

    // Renames the file after its (just written) info, by the file name pattern. Returns the new path, or the old one
    // when the name already fits or there's no title. Throws TagWriteException (InUse...) when the file can't be moved now.
    private string Rename(string path)
    {
        var tags = TagReader.ReadTags(path);
        var title = tags.Title ?? FileNameParser.Parse(path).Title;
        if (FileNamePattern.Apply(RenamePattern, tags with { Title = title }) is not { } name)
        {
            return path;
        }

        return RenameTo(path, name);
    }

    // Renames the file to this name (same folder and extension), or a free variant of it ("Name (2)") if it's taken.
    private static string RenameTo(string path, string name)
    {
        name = SongFiles.SafeName(name);
        var folder = Path.GetDirectoryName(path)!;
        var extension = Path.GetExtension(path);
        if (name.Length == 0 || string.Equals(name + extension, Path.GetFileName(path), StringComparison.Ordinal))
        {
            return path;
        }

        // Only the letter case changes: Windows sees the same name, so it's not "taken".
        var target = string.Equals(name + extension, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(folder, name + extension)
            : SongFiles.FreePath(folder, name, extension);
        try
        {
            File.Move(path, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw ex switch
            {
                UnauthorizedAccessException => new TagWriteException(TagWriteFailure.ReadOnly, "Windows denied renaming the file.", ex),
                IOException io when (io.HResult & 0xFFFF) is 32 or 33 => new TagWriteException(TagWriteFailure.InUse, "The file is in use.", ex),
                _ => new TagWriteException(TagWriteFailure.Failed, ex.Message, ex),
            };
        }
    }

    // The file can't be written yet: the library shows the new info meanwhile (the file is still readable while playing).
    private Track? ShowNow(string path, TagChanges changes, string? embeddedCoverId)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return null;
            }

            var shown = LibraryScanner.BuildTrack(file, changes.ApplyTo(TagReader.Read(path)), embeddedCoverId);
            _tracks.Upsert([shown]);
            return shown;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        {
            return null;
        }
    }

    private static SongTags? ReadTags(string path)
    {
        try
        {
            return TagReader.ReadTags(path);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the tags of '{path}': {ex.Message}");
            return null;
        }
    }
}
