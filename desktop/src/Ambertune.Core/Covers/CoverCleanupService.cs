using Microsoft.Data.Sqlite;
using Ambertune.Core.Data;

namespace Ambertune.Core.Covers;

/// <summary>How much space cover pictures take, how much of it is unused, and what a cleanup deleted.</summary>
/// <param name="UnusedFiles">
/// Pictures no song, album or artist in the library shows right now (album and artist pictures waiting in case their
/// album or artist comes back, and anything else left over).
/// </param>
/// <param name="ArtworkRemoved">Pictures of albums or artists no longer in the library were forgotten.</param>
/// <param name="GoneSongs">Songs that left the library whose likes, plays, playlist entries... are kept (waiting to be
/// forgotten), or were forgotten by a cleanup.</param>
/// <param name="GoneAlbums">The same for likes of albums that left.</param>
public sealed record CoverStorageReport(
    int Files, long Bytes, int UnusedFiles, long UnusedBytes, int DeletedFiles, long DeletedBytes, bool ArtworkRemoved,
    int GoneSongs = 0, int GoneAlbums = 0);

/// <summary>
/// Deletes cover pictures that nothing uses any more, so Ambertune's covers folder doesn't keep growing.
/// <list type="bullet">
/// <item>A song's cover lives in its own file; Ambertune only keeps a working copy while the song is in the library.
/// When the song leaves (or gets another cover), the copy is deleted at the next cleanup. If the song comes back, its
/// cover is simply read from the file again.</item>
/// <item>An album's or artist's own picture exists only in Ambertune, so it is kept for a while (the "keep for" setting)
/// after its album or artist left, in case it comes back, and deleted after that.</item>
/// </list>
/// Safe to call from a background thread, but not during a library scan (a cover it just read may not be recorded yet).
/// </summary>
public sealed class CoverCleanupService
{
    // A picture saved this recently may belong to a cover change that is still being recorded.
    private static readonly TimeSpan RecentlySaved = TimeSpan.FromMinutes(10);

    private readonly CoverStore _store;
    private readonly LibraryDatabase _database;

    public CoverCleanupService(CoverStore store, LibraryDatabase database)
    {
        _store = store;
        _database = database;
    }

    /// <param name="keepFor">How long an album's or artist's own picture is kept after it left; zero deletes it now.</param>
    /// <param name="albumKeys">Keys of the albums in the library now.</param>
    /// <param name="artistKeys">Keys of the artists in the library now.</param>
    /// <param name="dryRun">Only measure; change nothing.</param>
    /// <param name="tagKeys">Keys of the genres, years and decades in the library now.</param>
    public CoverStorageReport Run(
        TimeSpan keepFor, IReadOnlySet<string> albumKeys, IReadOnlySet<string> artistKeys, DateTime nowUtc, bool dryRun,
        IReadOnlySet<string>? tagKeys = null)
    {
        var now = nowUtc.Ticks;
        var cutoff = (nowUtc - keepFor).Ticks;
        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        var live = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new HashSet<string>(StringComparer.Ordinal);

        // Pictures of albums and artists that left the library. Their owner is on record, so unlike a picture with no
        // owner yet, one saved a minute ago is still unused (and deleted when nothing is kept).
        var ofGone = new HashSet<string>(StringComparer.Ordinal);

        // Album covers and artist pictures are in use while their album or artist is in the library, and wait a while
        // after it left.
        var artworkRemoved = false;
        foreach (var (kind, key, coverId, unusedSince) in Rows(connection, transaction,
                     "SELECT kind, group_key, cover_id, unused_since FROM artwork;",
                     r => (r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? (long?)null : r.GetInt64(3))))
        {
            var present = kind switch
            {
                nameof(ArtworkKind.Album) => albumKeys.Contains(key),
                nameof(ArtworkKind.Genre) or nameof(ArtworkKind.Year) => tagKeys?.Contains(key) == true,
                _ => artistKeys.Contains(key),
            };
            if (present)
            {
                live.Add(coverId);
                if (unusedSince is not null && !dryRun)
                {
                    Execute(connection, transaction, "UPDATE artwork SET unused_since = NULL WHERE kind = $a AND group_key = $b;", kind, key);
                }

                continue;
            }

            ofGone.Add(coverId);
            if (unusedSince is null && !dryRun)
            {
                Execute(connection, transaction, "UPDATE artwork SET unused_since = $c WHERE kind = $a AND group_key = $b;", kind, key, now);
            }

            if ((unusedSince ?? now) > cutoff)
            {
                waiting.Add(coverId);
            }
            else if (!dryRun)
            {
                Execute(connection, transaction, "DELETE FROM artwork WHERE kind = $a AND group_key = $b;", kind, key);
                artworkRemoved = true;
            }
        }

        // Covers of the songs in the library (from their files), covers waiting to be written into a file, and
        // playlists' own covers (in use as long as the playlist exists).
        live.UnionWith(Rows(connection, transaction, """
            SELECT embedded_cover FROM tracks WHERE embedded_cover IS NOT NULL
            UNION SELECT custom_cover FROM tracks WHERE custom_cover IS NOT NULL
            UNION SELECT cover_id FROM pending_cover_writes
            UNION SELECT cover_id FROM playlists WHERE cover_id IS NOT NULL;
            """, r => r.GetString(0)));
        transaction.Commit();

        // The picture files: anything not in use and not waiting goes now.
        int files = 0, unusedFiles = 0, deletedFiles = 0;
        long bytes = 0, unusedBytes = 0, deletedBytes = 0;
        foreach (var (id, size) in _store.Files().ToList())
        {
            files++;
            bytes += size;
            if (live.Contains(id) || (!ofGone.Contains(id) && _store.WasSavedRecently(id, RecentlySaved)))
            {
                continue;
            }

            unusedFiles++;
            unusedBytes += size;
            if (!dryRun && !waiting.Contains(id) && _store.Delete(id))
            {
                deletedFiles++;
                deletedBytes += size;
            }
        }

        if (deletedFiles > 0)
        {
            Log.Info($"Deleted {deletedFiles} unused cover pictures ({deletedBytes / 1024} KB).");
        }

        return new CoverStorageReport(files, bytes, unusedFiles, unusedBytes, deletedFiles, deletedBytes, artworkRemoved);
    }

    private static List<T> Rows<T>(SqliteConnection connection, SqliteTransaction transaction, string sql, Func<SqliteDataReader, T> read)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, string a, string? b = null, long? c = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$a", a);
        if (b is not null)
        {
            command.Parameters.AddWithValue("$b", b);
        }

        if (c is not null)
        {
            command.Parameters.AddWithValue("$c", c.Value);
        }

        command.ExecuteNonQuery();
    }
}
