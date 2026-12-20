using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Ambertune.Core.Data;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Library;

/// <summary>
/// Keeps songs' lengths right. A variable-bitrate MP3 without a proper header only gives its length as a guess from
/// its first frame, which can be minutes off (a 4:03 song listed as 7:54). The scan counts the frames of such files
/// (<see cref="MpegLength"/>); this fixes the songs read before that, once, on a background thread in Windows'
/// background mode, and any song whose length the player finds different from the library's.
/// </summary>
public sealed class TrackLengthService : IDisposable
{
    /// <summary>Stored in the library once every MP3 was checked by these rules.</summary>
    internal const string CheckKey = "mp3_length_check";

    // 2: "Info" headers are read too (TagLib only reads "Xing" ones).
    internal const string CheckVersion = "2";

    private const int ThreadModeBackgroundBegin = 0x00010000;

    // Lengths this close count as the same (the player and the file's own count may differ by a frame or two).
    private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(1.5);

    private readonly LibraryService _library;
    private readonly TrackRepository _tracks;
    private readonly LibraryDatabase _database;
    private readonly SynchronizationContext? _context;
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<string> _checkedAfterPlaying = new(StringComparer.OrdinalIgnoreCase);
    private Thread? _thread;

    public TrackLengthService(LibraryService library, TrackRepository tracks, LibraryDatabase database, PlayerService player)
    {
        _library = library;
        _tracks = tracks;
        _database = database;
        _context = SynchronizationContext.Current;
        player.LengthDiffers += (_, e) => CheckPlayed(e.Track, e.Length);
    }

    /// <summary>Checks the library's MP3s once (in the background), unless that was done before.</summary>
    public void Start()
    {
        if (_thread is not null || _database.GetInfo(CheckKey) == CheckVersion)
        {
            return;
        }

        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Song lengths" };
        _thread.Start();
    }

    public void Dispose() => _stop.Cancel();

    /// <summary>
    /// Checks every MP3 in the library, saving the counted length of those whose stored length is off. Returns how
    /// many were corrected. A file changed since the last scan is left to the scan.
    /// </summary>
    internal int CheckAll(CancellationToken cancellationToken, TimeSpan pause = default)
    {
        var fixes = new List<(string Path, TimeSpan Length)>();
        var corrected = 0;
        foreach (var song in _tracks.GetMp3Lengths())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsUnchanged(song.Path, song.FileSize, song.ModifiedUtcTicks)
                && Measure(song.Path, MpegLength.CheckFile) is { } length
                && Differs(length, song.Duration)
                && Save(song.Path, song.FileSize, song.ModifiedUtcTicks, length))
            {
                fixes.Add((song.Path, length));
                corrected++;
                if (fixes.Count >= 50)
                {
                    Apply(fixes);
                    fixes = [];
                }
            }

            if (pause > TimeSpan.Zero)
            {
                Thread.Sleep(pause);
            }
        }

        Apply(fixes);
        return corrected;
    }

    /// <summary>
    /// The player found the song <paramref name="heard"/> long, unlike the library: an MP3 is counted frame by frame,
    /// another file goes by the player; a different length is saved. Each song once while Ambertune runs.
    /// </summary>
    internal Task CheckPlayed(Track track, TimeSpan heard)
    {
        if (!_checkedAfterPlaying.Add(track.FilePath))
        {
            return Task.CompletedTask;
        }

        var (path, size, modified, known) = (track.FilePath, track.FileSize, track.ModifiedUtcTicks, track.Duration);
        return Task.Run(() =>
        {
            var length = IsMpeg(path) ? Measure(path, MpegLength.MeasureFile) ?? heard : heard;
            if (length > TimeSpan.Zero && Differs(length, known) && IsUnchanged(path, size, modified) && Save(path, size, modified, length))
            {
                Apply([(path, length)]);
            }
        });
    }

    private void Run()
    {
        if (OperatingSystem.IsWindows())
        {
            SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundBegin); // low disk priority too
        }

        try
        {
            CheckAll(_stop.Token, TimeSpan.FromMilliseconds(5));
            _database.SetInfo(CheckKey, CheckVersion);
        }
        catch (OperationCanceledException)
        {
            // Ambertune is closing: checked again next time.
        }
        catch (SqliteException ex)
        {
            Log.Warn("Checking the songs' lengths failed.", ex);
        }
    }

    private static TimeSpan? Measure(string path, Func<string, TimeSpan?> measure)
    {
        try
        {
            return measure(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Couldn't measure the length of '{path}': {ex.Message}");
            return null;
        }
    }

    private bool Save(string path, long size, long modified, TimeSpan length)
    {
        try
        {
            return _tracks.SaveDuration(path, size, modified, length);
        }
        catch (SqliteException ex)
        {
            Log.Warn("Saving a song's length failed.", ex);
            return false;
        }
    }

    private void Apply(List<(string Path, TimeSpan Length)> fixes)
    {
        if (fixes.Count == 0)
        {
            return;
        }

        if (_context is null)
        {
            _library.ApplyLengths(fixes);
        }
        else
        {
            _context.Post(_ => _library.ApplyLengths(fixes), null);
        }
    }

    private static bool Differs(TimeSpan a, TimeSpan b) => (a - b).Duration() > Tolerance;

    private static bool IsMpeg(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".mp2";

    private static bool IsUnchanged(string path, long size, long modified)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length == size && file.LastWriteTimeUtc.Ticks == modified;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);
}
