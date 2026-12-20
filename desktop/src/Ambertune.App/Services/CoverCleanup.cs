using System.IO;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Ambertune.Core;
using Ambertune.Core.Covers;
using Ambertune.Core.Library;
using Ambertune.Core.Playback;
using Ambertune.Core.Settings;

namespace Ambertune.App.Services;

/// <summary>What the Settings window can ask about the space cover pictures take.</summary>
public interface ICoverStorage
{
    /// <summary>Measures the covers folder (changes nothing).</summary>
    Task<CoverStorageReport> MeasureAsync();

    /// <summary>Deletes every picture nothing in the library uses now, without waiting.</summary>
    Task<CoverStorageReport> DeleteUnusedNowAsync();
}

/// <summary>
/// Runs the cover cleanup a few seconds after each completed scan of the music folder and after covers change, with
/// the "keep unused pictures for N days" setting; the same time applies to everything kept about songs that left the
/// library (likes, sound settings, plays, playlist entries...) and to likes of albums that left. It never runs before a scan has completed (a missing or unplugged
/// music folder never counts as "songs gone").
/// </summary>
public sealed class CoverCleanup : ICoverStorage
{
    private readonly CoverCleanupService _service;
    private readonly LibraryService _library;
    private readonly LibraryBrowser _browser;
    private readonly ArtworkService _artwork;
    private readonly AppSettings _settings;
    private readonly GoneSongCleanup _gone;
    private readonly LikeService _likes;
    private readonly SongSoundService _sounds;
    private readonly PlayHistoryService _plays;
    private readonly PlaylistService _playlists;
    private readonly DispatcherTimer _timer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _libraryScanned;

    public CoverCleanup(CoverCleanupService service, LibraryService library, LibraryBrowser browser, ArtworkService artwork, AppSettings settings,
        GoneSongCleanup gone, LikeService likes, SongSoundService sounds, PlayHistoryService plays, PlaylistService playlists)
    {
        _playlists = playlists;
        _gone = gone;
        _likes = likes;
        _sounds = sounds;
        _plays = plays;
        _service = service;
        _library = library;
        _browser = browser;
        _artwork = artwork;
        _settings = settings;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += async (_, _) =>
        {
            _timer.Stop();
            await RunScheduledAsync();
        };

        library.ScanStateChanged += (_, _) =>
        {
            if (!library.IsScanning && library.RootFolder is not null && !library.IsFolderMissing && library.LastError is null)
            {
                _libraryScanned = true;
                Schedule();
            }
        };
        browser.CoversChanged += (_, _) => Schedule();
    }

    /// <summary>Runs the cleanup soon (after a short pause, so a burst of changes runs it once).</summary>
    public void Schedule()
    {
        if (_libraryScanned)
        {
            _timer.Stop();
            _timer.Start();
        }
    }

    public Task<CoverStorageReport> MeasureAsync() => RunAsync(TimeSpan.Zero, dryRun: true);

    public Task<CoverStorageReport> DeleteUnusedNowAsync() => RunAsync(TimeSpan.Zero, dryRun: false);

    private async Task RunScheduledAsync()
    {
        try
        {
            await RunAsync(TimeSpan.FromDays(Math.Max(0, _settings.UnusedCoverDays)), dryRun: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Warn("Cleaning up unused covers failed.", ex);
        }
    }

    private async Task<CoverStorageReport> RunAsync(TimeSpan keepFor, bool dryRun)
    {
        await _gate.WaitAsync();
        try
        {
            // Never delete while a scan runs: a cover it just read may not be recorded yet.
            for (var waited = 0; !dryRun && _library.IsScanning && waited < 120; waited++)
            {
                await Task.Delay(500);
            }

            // The albums (with artists' album selections, which can have pictures too), artists, genres and years in
            // use: the library's, and the hidden songs' (their pictures and likes wait for them to come back).
            var keys = _browser.Index.Keys.With(_library.HiddenGroups());
            var report = await Task.Run(() => _service.Run(keepFor, keys.Albums, keys.Artists, DateTime.UtcNow, dryRun, keys.Tags));
            if (report.ArtworkRemoved)
            {
                await _artwork.LoadAsync(); // forget pictures of albums and artists that are gone
            }

            // Everything kept about songs (and likes of albums) gone longer than the same time.
            // Only after a completed scan: before it, a missing music folder would make every song look gone.
            if (!_libraryScanned)
            {
                return report;
            }

            var gone = await Task.Run(() => _gone.Run(keepFor, keys.Albums, DateTime.UtcNow, dryRun));
            report = report with { GoneSongs = gone.Songs.Count, GoneAlbums = gone.AlbumLikes };
            if (!dryRun)
            {
                if (gone.Likes + gone.AlbumLikes > 0)
                {
                    await _likes.LoadAsync();
                }

                if (gone.SoundSettings > 0)
                {
                    await _sounds.LoadAsync();
                }

                if (gone.Plays > 0)
                {
                    await _plays.ReloadAsync();
                }

                if (gone.Songs.Count > 0)
                {
                    foreach (var playlist in _playlists.Playlists.ToList())
                    {
                        _playlists.RemoveSongs(playlist, gone.Songs); // the database rows are gone already
                    }

                    _library.ForgetHidden(gone.Songs); // after the playlists: they still knew these songs were hidden
                }
            }

            return report;
        }
        finally
        {
            _gate.Release();
        }
    }
}
