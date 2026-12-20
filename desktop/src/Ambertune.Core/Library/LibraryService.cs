using Ambertune.Core.Data;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

public sealed class LibraryChangedEventArgs : EventArgs
{
    public LibraryChangedEventArgs(IReadOnlyList<Track> added, IReadOnlyList<Track> updated, IReadOnlyList<Track> removed, bool isReset = false)
    {
        Added = added;
        Updated = updated;
        Removed = removed;
        IsReset = isReset;
    }

    /// <summary>True when the whole library was (re)loaded; read <see cref="LibraryService.Tracks"/>.</summary>
    public bool IsReset { get; }

    public IReadOnlyList<Track> Added { get; }

    /// <summary>Tracks whose metadata changed in place (same instances as before).</summary>
    public IReadOnlyList<Track> Updated { get; }

    public IReadOnlyList<Track> Removed { get; }
}

/// <summary>
/// The in-memory library. Loads the SQLite cache at startup, keeps it in sync with the music folder through
/// background scans and a file system watcher, and raises its events on the thread that created it
/// (the UI thread in the app). Create and use it from that thread.
/// </summary>
/// <summary>A song's file got a new name.</summary>
public sealed class TrackRenamedEventArgs(string oldPath, Track track) : EventArgs
{
    public string OldPath { get; } = oldPath;

    public Track Track { get; } = track;
}

public sealed class LibraryService : IDisposable
{
    private static readonly TimeSpan WatcherDelay = TimeSpan.FromSeconds(2);

    private readonly TrackRepository _repository;
    private readonly LibraryScanner _scanner;
    private readonly HiddenSongRepository? _hiddenRepository;
    private readonly Dictionary<string, Track> _tracks = new(StringComparer.OrdinalIgnoreCase);

    // Hidden songs: every hidden path (also of files that are away now) → when it was hidden; and the songs of those
    // whose files are here. They're scanned like the others but kept out of Tracks, so nothing in Ambertune shows them.
    private readonly Dictionary<string, long> _hiddenPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Track> _hiddenTracks = new(StringComparer.OrdinalIgnoreCase);
    private bool _hiddenLoaded;
    private readonly SynchronizationContext? _context;
    private readonly Timer _watcherDebounce;
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource _scanCancellation = new();
    private Task _scanTask = Task.CompletedTask;
    private bool _rescanRequested;
    private bool _disposed;

    /// <param name="hidden">Where hidden songs are kept; without it nothing can be hidden.</param>
    public LibraryService(TrackRepository repository, LibraryScanner scanner, HiddenSongRepository? hidden = null)
    {
        _repository = repository;
        _scanner = scanner;
        _hiddenRepository = hidden;
        _context = SynchronizationContext.Current;
        _watcherDebounce = new Timer(_ => Post(() => _ = ScanAsync()));
    }

    /// <summary>Raised when tracks are added, updated or removed.</summary>
    public event EventHandler<LibraryChangedEventArgs>? Changed;

    public event EventHandler<ScanProgress>? ScanProgressChanged;

    /// <summary>Raised when a scan starts or finishes (check <see cref="IsScanning"/>).</summary>
    public event EventHandler? ScanStateChanged;

    /// <summary>Raised when a song's file was renamed (the song keeps its identity; its path changed).</summary>
    public event EventHandler<TrackRenamedEventArgs>? TrackRenamed;

    /// <summary>Raised when songs got a new cover in place (nothing else about them changed).</summary>
    public event EventHandler<IReadOnlyList<Track>>? CoversChanged;

    /// <summary>
    /// Raised when songs were hidden or brought back (before <see cref="Changed"/> tells everything they went or came),
    /// and when a hidden song's file came, went, changed or was renamed.
    /// </summary>
    public event EventHandler? HiddenChanged;

    /// <summary>The songs in the library: every song in the music folder except the hidden ones.</summary>
    public IReadOnlyCollection<Track> Tracks => _tracks.Values;

    /// <summary>The library song for a file path (case-insensitive), or null if it isn't in the library (or is hidden).</summary>
    public Track? FindTrack(string filePath) => _tracks.GetValueOrDefault(filePath);

    /// <summary>The hidden songs whose files are in the music folder.</summary>
    public IReadOnlyCollection<Track> HiddenTracks => _hiddenTracks.Values;

    /// <summary>Every hidden song's path, also of files that are away right now.</summary>
    public IReadOnlyCollection<string> HiddenPaths => _hiddenPaths.Keys;

    public bool IsHidden(string filePath) => _hiddenPaths.ContainsKey(filePath);

    /// <summary>When the song was hidden, or null when it isn't.</summary>
    public DateTime? HiddenSinceUtc(string filePath) =>
        _hiddenPaths.TryGetValue(filePath, out var ticks) ? new DateTime(ticks, DateTimeKind.Utc) : null;

    /// <summary>Whether songs can be hidden (there's somewhere to keep them).</summary>
    public bool CanHide => _hiddenRepository is not null;

    /// <summary>The albums, artists, genres and years of the hidden songs (their pictures and likes are kept meanwhile).</summary>
    public GroupKeys HiddenGroups() => _hiddenTracks.Count == 0 ? GroupKeys.None : LibraryIndex.Build(_hiddenTracks.Values).Keys;

    /// <summary>The albums, artists, genres and years that only hidden songs have: their pictures and likes would tell what's hidden.</summary>
    public GroupKeys HiddenOnlyGroups() =>
        _hiddenTracks.Count == 0 ? GroupKeys.None : HiddenGroups().Without(LibraryIndex.Build(_tracks.Values).Keys);

    /// <summary>
    /// Forgets the hidden marks of songs gone so long that everything about them was forgotten (the database's rows went
    /// with the rest).
    /// </summary>
    public void ForgetHidden(IReadOnlyCollection<string> paths)
    {
        var forgot = false;
        foreach (var path in paths)
        {
            if (!_hiddenTracks.ContainsKey(path))
            {
                forgot |= _hiddenPaths.Remove(path);
            }
        }

        if (forgot)
        {
            HiddenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Hides songs: their files stay, but they leave the library (every list, the playlists, search...) as if they'd been
    /// deleted, while their likes, plays and playlist places are kept for when they're brought back. Returns the songs
    /// hidden (the library's own objects). UI thread.
    /// </summary>
    public IReadOnlyList<Track> Hide(IEnumerable<Track> tracks)
    {
        if (_hiddenRepository is null)
        {
            return [];
        }

        var hiding = tracks.Select(t => _tracks.GetValueOrDefault(t.FilePath)).OfType<Track>().Distinct().ToList();
        if (hiding.Count == 0)
        {
            return [];
        }

        var now = DateTime.UtcNow.Ticks;
        _hiddenRepository.Hide(hiding.Select(t => t.FilePath).ToList(), now); // first: if it fails, nothing changed
        foreach (var track in hiding)
        {
            _tracks.Remove(track.FilePath);
            _hiddenTracks[track.FilePath] = track;
            _hiddenPaths[track.FilePath] = now;
        }

        Log.Info($"Hid {hiding.Count} song(s).");
        HiddenChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, new LibraryChangedEventArgs([], [], hiding));
        return hiding;
    }

    /// <summary>
    /// Brings hidden songs back into the library, with their likes, plays and playlist places. A path whose file is away
    /// just stops being hidden. Returns the songs that came back. UI thread.
    /// </summary>
    public IReadOnlyList<Track> Unhide(IEnumerable<string> paths)
    {
        if (_hiddenRepository is null)
        {
            return [];
        }

        var unhiding = paths.Where(_hiddenPaths.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (unhiding.Count == 0)
        {
            return [];
        }

        _hiddenRepository.Unhide(unhiding);
        var shown = new List<Track>();
        foreach (var path in unhiding)
        {
            _hiddenPaths.Remove(path);
            if (_hiddenTracks.Remove(path, out var track))
            {
                _tracks[track.FilePath] = track;
                shown.Add(track);
            }
        }

        Log.Info($"Brought back {unhiding.Count} hidden song(s).");
        HiddenChanged?.Invoke(this, EventArgs.Empty);
        if (shown.Count > 0)
        {
            Changed?.Invoke(this, new LibraryChangedEventArgs(shown, [], []));
        }

        return shown;
    }

    public string? RootFolder { get; private set; }

    public bool IsScanning { get; private set; }

    public bool IsFolderMissing { get; private set; }

    /// <summary>Message describing the last scan problem, or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Loads the cached library from the database (fast; no file access).</summary>
    public async Task LoadCacheAsync()
    {
        var (cached, hidden) = await Task.Run(() => (_repository.GetAll(), _hiddenRepository?.GetAll()));
        _tracks.Clear();
        _hiddenTracks.Clear();
        _hiddenPaths.Clear();
        foreach (var (path, ticks) in hidden ?? [])
        {
            _hiddenPaths[path] = ticks;
        }

        _hiddenLoaded = hidden is not null;

        foreach (var track in cached)
        {
            (_hiddenPaths.ContainsKey(track.FilePath) ? _hiddenTracks : _tracks)[track.FilePath] = track;
        }

        HiddenChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, new LibraryChangedEventArgs([], [], [], isReset: true));
    }

    /// <summary>
    /// Songs whose real length turned out different from the one stored (measured, or found by the player): the
    /// library's song objects take it and listeners are told. UI thread.
    /// </summary>
    public void ApplyLengths(IReadOnlyList<(string Path, TimeSpan Length)> lengths)
    {
        var updated = new List<Track>();
        foreach (var (path, length) in lengths)
        {
            if (_tracks.TryGetValue(path, out var track) && track.Duration != length)
            {
                track.Duration = length;
                updated.Add(track);
            }
        }

        if (updated.Count > 0)
        {
            Changed?.Invoke(this, new LibraryChangedEventArgs([], updated, []));
        }
    }

    /// <summary>
    /// Takes freshly read versions of songs (after their tags were edited): their info is copied into the library's
    /// own song objects and listeners are told, as for a scan.
    /// </summary>
    public void ApplyScanned(IReadOnlyList<Track> scanned)
    {
        if (scanned.Count > 0)
        {
            ApplyBatch(scanned);
        }
    }

    /// <summary>
    /// A song's file was renamed (by Ambertune): the same song object moves to the new path and takes the file's info,
    /// so the queue and playlists keep it. Unknown songs are simply added.
    /// </summary>
    public void ApplyRename(string oldPath, Track scanned) => ApplyRenames([(oldPath, scanned)]);

    /// <summary>
    /// Songs whose files got new names (renamed in Ambertune, or renamed or moved outside it and found by a scan), as
    /// <see cref="ApplyRename"/> does for one: <see cref="TrackRenamed"/> for each, then one <see cref="Changed"/>.
    /// The database must have been changed already.
    /// </summary>
    public void ApplyRenames(IReadOnlyList<(string OldPath, Track Scanned)> renames)
    {
        var moved = new List<Track>();
        var unknown = new List<Track>();
        var hiddenMoved = false;
        foreach (var (oldPath, scanned) in renames)
        {
            // A hidden song (an edit that waited for its file, or a file renamed outside Ambertune): it stays hidden
            // under its new name. The database's mark moved with the rename.
            if (_hiddenPaths.Remove(oldPath, out var hiddenAt))
            {
                _hiddenPaths[scanned.FilePath] = hiddenAt;
                var hidden = _hiddenTracks.Remove(oldPath, out var known) ? known : scanned;
                if (!ReferenceEquals(hidden, scanned))
                {
                    hidden.MoveTo(scanned.FilePath);
                    hidden.Id = scanned.Id;
                    hidden.UpdateFrom(scanned);
                }

                _hiddenTracks[scanned.FilePath] = hidden;
                TrackRenamed?.Invoke(this, new TrackRenamedEventArgs(oldPath, hidden));
                hiddenMoved = true;
                continue;
            }

            if (!_tracks.Remove(oldPath, out var track))
            {
                unknown.Add(scanned);
                continue;
            }

            track.MoveTo(scanned.FilePath);
            track.Id = scanned.Id;
            track.UpdateFrom(scanned);
            _tracks[scanned.FilePath] = track;
            TrackRenamed?.Invoke(this, new TrackRenamedEventArgs(oldPath, track));
            moved.Add(track);
        }

        if (hiddenMoved)
        {
            HiddenChanged?.Invoke(this, EventArgs.Empty);
        }

        if (moved.Count > 0)
        {
            Changed?.Invoke(this, new LibraryChangedEventArgs([], moved, []));
        }

        if (unknown.Count > 0)
        {
            ApplyBatch(unknown);
        }
    }

    /// <summary>
    /// Songs whose files Ambertune deleted on purpose (duplicates sent to the Recycle Bin): they leave the library at once
    /// (and its database), as if a scan had found them gone.
    /// </summary>
    public void ApplyDeleted(IReadOnlyList<string> paths)
    {
        _repository.ForgetFiles(paths);
        var removed = new List<Track>();
        var hiddenGone = false;
        foreach (var path in paths)
        {
            if (_tracks.Remove(path, out var track))
            {
                removed.Add(track);
            }
            else
            {
                hiddenGone |= _hiddenTracks.Remove(path);
            }
        }

        if (hiddenGone)
        {
            HiddenChanged?.Invoke(this, EventArgs.Empty);
        }

        if (removed.Count > 0)
        {
            Changed?.Invoke(this, new LibraryChangedEventArgs([], [], removed));
        }
    }

    /// <summary>Tells listeners (album and artist covers) that these songs' covers changed.</summary>
    public void NotifyCoversChanged(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count > 0)
        {
            CoversChanged?.Invoke(this, tracks);
        }
    }

    /// <summary>Tells listeners that these songs changed in the library's own data (when they were added, after a restore).</summary>
    public void NotifyUpdated(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count > 0)
        {
            Changed?.Invoke(this, new LibraryChangedEventArgs([], tracks, []));
        }
    }

    /// <summary>Sets the music folder, starts watching it and scans it.</summary>
    public Task SetRootFolderAsync(string folder)
    {
        RootFolder = Path.GetFullPath(folder);

        // A scan of the previous folder is no longer useful.
        _scanCancellation.Cancel();
        _scanCancellation = new CancellationTokenSource();
        StartWatcher();
        return ScanAsync();
    }

    /// <summary>Starts an incremental scan, or queues one if a scan is already running.</summary>
    public Task ScanAsync()
    {
        if (RootFolder is null || _disposed)
        {
            return Task.CompletedTask;
        }

        if (IsScanning)
        {
            _rescanRequested = true;
            return _scanTask;
        }

        _scanTask = RunScansAsync();
        return _scanTask;
    }

    private async Task RunScansAsync()
    {
        IsScanning = true;
        ScanStateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            do
            {
                _rescanRequested = false;
                var root = RootFolder!;
                var token = _scanCancellation.Token;
                try
                {
                    await ScanOnceAsync(root, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // Folder changed or app closing.
                }
                catch (Exception ex)
                {
                    LastError = $"Scan failed: {ex.Message}";
                    Log.Error($"Scanning '{root}' failed.", ex);
                }
            }
            while (_rescanRequested && !_disposed);
        }
        finally
        {
            IsScanning = false;
            ScanStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task ScanOnceAsync(string root, CancellationToken token)
    {
        // Scanning without the cache loaded first: the hidden songs stay hidden all the same.
        if (!_hiddenLoaded && _hiddenRepository is { } repository)
        {
            foreach (var (path, ticks) in await Task.Run(() => repository.GetAll(), token))
            {
                _hiddenPaths.TryAdd(path, ticks);
            }

            _hiddenLoaded = true;
        }

        // Hidden songs are scanned too: they stay up to date (for when they come back) and aren't "gone".
        var known = _tracks.Values.Concat(_hiddenTracks.Values)
            .Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks, t.Duration))
            .ToList();

        // Progress<T> captures the current (UI) context, so batches are applied on this thread.
        var batches = new Progress<IReadOnlyList<Track>>(ApplyBatch);
        var progress = new Progress<ScanProgress>(p => ScanProgressChanged?.Invoke(this, p));
        var result = await Task.Run(() => _scanner.Scan(root, known, batches, progress, token), token);

        IsFolderMissing = result.FolderMissing;
        if (result.FolderMissing)
        {
            LastError = $"Music folder not found: {root}";
            Log.Warn(LastError);
            return;
        }

        LastError = null;

        // Files renamed or moved outside Ambertune: their songs move along as for a rename in Ambertune (the database
        // first, in one go that isn't stopped half way, then the songs here), so they keep their likes, playlist places,
        // plays, sound settings and the day they were added.
        if (result.Renamed.Count > 0)
        {
            await Task.Run(() => _repository.FollowRenames(result.Renamed));
            ApplyRenames(result.Renamed.Select(r => (r.OldPath, r.Track)).ToList());
        }

        var removed = new List<Track>();
        var hiddenGone = false;
        foreach (var path in result.RemovedPaths)
        {
            if (_tracks.Remove(path, out var track))
            {
                removed.Add(track);
            }
            else
            {
                hiddenGone |= _hiddenTracks.Remove(path); // its mark waits for the file, like a like
            }
        }

        if (hiddenGone)
        {
            HiddenChanged?.Invoke(this, EventArgs.Empty);
        }

        if (removed.Count > 0)
        {
            Changed?.Invoke(this, new LibraryChangedEventArgs([], [], removed));
        }

        Log.Info($"Scanned '{root}': {result.FilesFound} audio files, {result.FilesRead} read, {removed.Count} removed, "
                 + $"{result.Renamed.Count} followed to a new name or folder.");
    }

    private void ApplyBatch(IReadOnlyList<Track> scanned)
    {
        var added = new List<Track>();
        var updated = new List<Track>();
        var hiddenChanged = false;
        foreach (var track in scanned)
        {
            // A hidden song's file (new, changed, or back): it stays out of the library.
            if (_hiddenPaths.ContainsKey(track.FilePath))
            {
                if (_hiddenTracks.TryGetValue(track.FilePath, out var hidden))
                {
                    hidden.UpdateFrom(track);
                }
                else
                {
                    _hiddenTracks[track.FilePath] = track;
                }

                hiddenChanged = true;
                continue;
            }

            if (_tracks.TryGetValue(track.FilePath, out var existing))
            {
                existing.UpdateFrom(track);
                updated.Add(existing);
            }
            else
            {
                _tracks[track.FilePath] = track;
                added.Add(track);
            }
        }

        if (hiddenChanged)
        {
            HiddenChanged?.Invoke(this, EventArgs.Empty);
        }

        if (added.Count > 0 || updated.Count > 0 || !hiddenChanged)
        {
            Changed?.Invoke(this, new LibraryChangedEventArgs(added, updated, []));
        }
    }

    private void StartWatcher()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (RootFolder is null || !Directory.Exists(RootFolder))
        {
            return;
        }

        try
        {
            var watcher = new FileSystemWatcher(RootFolder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += OnFileSystemChanged;
            watcher.Changed += OnFileSystemChanged;
            watcher.Deleted += OnFileSystemChanged;
            watcher.Renamed += OnFileSystemChanged;
            watcher.Error += (_, e) =>
            {
                Log.Warn("File watcher overflowed; rescanning.", e.GetException());
                ScheduleScan();
            };
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not watch '{RootFolder}' for changes.", ex);
        }
    }

    private void OnFileSystemChanged(object sender, FileSystemEventArgs e)
    {
        // Ignore content changes of non-audio files (thumbnails, playlists...). Anything else, including
        // folder renames and deletes, triggers a debounced incremental scan, which is cheap when nothing changed.
        var isAudio = AudioFormats.IsSupported(e.FullPath)
                      || (e is RenamedEventArgs renamed && AudioFormats.IsSupported(renamed.OldFullPath));
        if (isAudio || e.ChangeType != WatcherChangeTypes.Changed)
        {
            ScheduleScan();
        }
    }

    private void ScheduleScan()
    {
        if (!_disposed)
        {
            _watcherDebounce.Change(WatcherDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void Post(Action action)
    {
        if (_context is null)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _scanCancellation.Cancel();
        _watcher?.Dispose();
        _watcherDebounce.Dispose();
    }
}
