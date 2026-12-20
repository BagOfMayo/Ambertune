using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Ambertune.Core.Data;

namespace Ambertune.Core.Library;

/// <summary>
/// Works out each song's <see cref="AudioHash"/> once and stores it in the library database, ready for recognising
/// songs another device already has. Runs on a background thread in Windows' background mode (lowest CPU and disk
/// priority), so playback never waits for it. A song read again after its file changed gets a new fingerprint; tag
/// and cover edits leave it as it is. Files are only read, shared for writing (saving a song's tags isn't blocked).
/// </summary>
public sealed class AudioHashService : IDisposable
{
    private const int ThreadModeBackgroundBegin = 0x00010000;

    private readonly TrackRepository _tracks;
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();

    // Songs that couldn't be fingerprinted, with the file state the library knew then: tried again once that changes.
    private readonly Dictionary<string, (long Size, long Modified)> _failed = new(StringComparer.OrdinalIgnoreCase);
    private Thread? _thread;

    public AudioHashService(LibraryService library, TrackRepository tracks)
    {
        _tracks = tracks;
        library.Changed += (_, _) => _wake.Set();
    }

    /// <summary>Starts fingerprinting the library's songs that have no fingerprint yet.</summary>
    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }

        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Audio fingerprints" };
        _thread.Start();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Set();
    }

    /// <summary>
    /// Fingerprints every song that has none yet (one pass), pausing between files. Returns how many were stored.
    /// A file that can't be read, or no longer matches what the library knows of it, is left for later.
    /// </summary>
    internal int HashWaiting(CancellationToken cancellationToken, TimeSpan pause = default)
    {
        List<AudioHashWork> waiting;
        try
        {
            waiting = _tracks.GetWithoutAudioHash();
        }
        catch (SqliteException ex)
        {
            Log.Warn("Reading which songs need a fingerprint failed.", ex);
            return 0;
        }

        var stored = 0;
        foreach (var song in waiting)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_failed.TryGetValue(song.Path, out var state) && state == (song.FileSize, song.ModifiedUtcTicks))
            {
                continue;
            }

            if (TryHash(song, cancellationToken) is not { } hash)
            {
                _failed[song.Path] = (song.FileSize, song.ModifiedUtcTicks);
                continue;
            }

            _failed.Remove(song.Path);
            try
            {
                if (_tracks.SaveAudioHash(song.Path, song.FileSize, song.ModifiedUtcTicks, hash))
                {
                    stored++;
                }
            }
            catch (SqliteException ex)
            {
                Log.Warn("Saving a song's fingerprint failed.", ex);
            }

            if (pause > TimeSpan.Zero)
            {
                Thread.Sleep(pause);
            }
        }

        return stored;
    }

    private void Run()
    {
        if (OperatingSystem.IsWindows())
        {
            SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundBegin); // low disk priority too
        }

        var token = _stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                HashWaiting(token, TimeSpan.FromMilliseconds(20));

                // Woken when the library changes; the timeout catches a file that was busy and is free again.
                _wake.WaitOne(TimeSpan.FromMinutes(5));
            }
        }
        catch (OperationCanceledException)
        {
            // Ambertune is closing.
        }
    }

    // The file's fingerprint, or null when it can't be read now or isn't the file the library knows (it was changed
    // since the last scan, or while it was read): the scan reads it again, and then it's fingerprinted.
    private static string? TryHash(AudioHashWork song, CancellationToken cancellationToken)
    {
        try
        {
            var file = new FileInfo(song.Path);
            if (!IsUnchanged(file, song))
            {
                return null;
            }

            var hash = AudioHash.Compute(song.Path, cancellationToken);
            file.Refresh();
            return IsUnchanged(file, song) ? hash : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not fingerprint '{song.Path}': {ex.Message}");
            return null;
        }
    }

    private static bool IsUnchanged(FileInfo file, AudioHashWork song) =>
        file.Exists && file.Length == song.FileSize && file.LastWriteTimeUtc.Ticks == song.ModifiedUtcTicks;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);
}
