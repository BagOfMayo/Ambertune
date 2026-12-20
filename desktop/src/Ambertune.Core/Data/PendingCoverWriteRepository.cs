using Microsoft.Data.Sqlite;

namespace Ambertune.Core.Data;

/// <summary>A cover waiting to be written into a music file.</summary>
public sealed record PendingCoverWrite(string Path, string CoverId);

/// <summary>
/// Covers queued for writing into music files. Rows are added before a batch starts and removed as each file is
/// done, so writes cut short (file in use, app closed) are picked up again later. Safe to call from background threads.
/// </summary>
public sealed class PendingCoverWriteRepository(LibraryDatabase database)
{
    public List<PendingCoverWrite> GetAll()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, cover_id FROM pending_cover_writes ORDER BY rowid;";
        using var reader = command.ExecuteReader();
        var rows = new List<PendingCoverWrite>();
        while (reader.Read())
        {
            rows.Add(new PendingCoverWrite(reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }

    /// <summary>Queues <paramref name="coverId"/> for every path (replacing anything queued for them before).</summary>
    public void Add(IReadOnlyCollection<string> paths, string coverId)
    {
        Run(paths, """
            INSERT INTO pending_cover_writes (path, cover_id) VALUES ($path, $cover)
            ON CONFLICT(path) DO UPDATE SET cover_id = excluded.cover_id;
            """, coverId);
    }

    public void Delete(IReadOnlyCollection<string> paths) =>
        Run(paths, "DELETE FROM pending_cover_writes WHERE path = $path;", coverId: null);

    private void Run(IReadOnlyCollection<string> paths, string sql, string? coverId)
    {
        if (paths.Count == 0)
        {
            return;
        }

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var path = command.Parameters.Add("$path", SqliteType.Text);
        if (coverId is not null)
        {
            command.Parameters.Add("$cover", SqliteType.Text).Value = coverId;
        }

        foreach (var p in paths)
        {
            path.Value = p;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }
}
