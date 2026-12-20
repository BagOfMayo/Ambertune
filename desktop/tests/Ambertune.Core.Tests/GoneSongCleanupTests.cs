using Microsoft.Data.Sqlite;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

public sealed class GoneSongCleanupTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;

    public GoneSongCleanupTests() => _database = new LibraryDatabase(_temp.Combine("library.db"));

    public void Dispose() => _temp.Dispose();

    private long Count(string sql)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private void Exec(string sql)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void WhatsKeptAboutAGoneSong_IsForgottenAfterTheKeepTime_AndKeptIfItComesBack()
    {
        new TrackRepository(_database).Upsert([new Track { FilePath = @"C:\Music\Here.mp3", Title = "Here", DateAddedUtcTicks = 1 }]);
        Exec("""
            INSERT INTO liked_songs VALUES ('C:\Music\Here.mp3', 1), ('C:\Music\Gone.mp3', 1);
            INSERT INTO song_sound VALUES ('c:\music\gone.mp3', 1, '0', 0, 1);
            INSERT INTO plays (path, played_utc, listened_ms) VALUES ('C:\Music\Gone.mp3', 1, 1000), ('C:\Music\Here.mp3', 1, 1000);
            INSERT INTO liked_albums VALUES ('here album', 1), ('gone album', 1);
            INSERT INTO playlists (id, name, created_utc, modified_utc) VALUES (1, 'P', 1, 1);
            INSERT INTO playlist_entries VALUES (1, 0, 'C:\Music\GONE.mp3'), (1, 1, 'C:\Music\Here.mp3');
            INSERT INTO kept_duplicates VALUES ('c:\music\gone.mp3' || char(10) || 'c:\music\here.mp3', 1), ('x' || char(10) || 'y', 1);
            """);
        var cleanup = new GoneSongCleanup(_database);
        var albums = new HashSet<string> { "here album" };
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Counting what's waiting changes nothing.
        var waiting = cleanup.Run(TimeSpan.Zero, albums, start, dryRun: true);
        Assert.Equal((1, 1, 1), (waiting.Songs.Count, waiting.AlbumLikes, waiting.PlaylistEntries));
        Assert.Equal(2, Count("SELECT COUNT(*) FROM playlist_entries"));
        Assert.Equal(0, Count("SELECT COUNT(*) FROM gone_items"));

        Assert.False(cleanup.Run(TimeSpan.FromDays(30), albums, start).Any); // gone: the clock starts
        Assert.Single(cleanup.Run(TimeSpan.Zero, albums, start.AddDays(1), dryRun: true).Songs);
        Assert.Equal(2, Count("SELECT COUNT(*) FROM gone_items")); // a count doesn't restart the clock either
        Assert.False(cleanup.Run(TimeSpan.FromDays(30), albums, start.AddDays(29)).Any);
        var report = cleanup.Run(TimeSpan.FromDays(30), albums, start.AddDays(31));
        Assert.Equal(@"C:\Music\Gone.mp3", Assert.Single(report.Songs), ignoreCase: true);
        Assert.Equal((1, 1, 1, 1, 1), (report.Likes, report.SoundSettings, report.Plays, report.PlaylistEntries, report.AlbumLikes));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM playlist_entries"));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM kept_duplicates"));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM liked_songs"));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM plays"));
        Assert.Equal(0, Count("SELECT COUNT(*) FROM song_sound"));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM liked_albums"));
        Assert.Equal(0, Count("SELECT COUNT(*) FROM gone_items"));

        // A song that comes back in time keeps its like; "right away" forgets at once.
        Exec(@"INSERT INTO liked_songs VALUES ('C:\Music\Back.mp3', 1);");
        cleanup.Run(TimeSpan.FromDays(30), albums, start.AddDays(40));
        new TrackRepository(_database).Upsert([new Track { FilePath = @"C:\Music\Back.mp3", Title = "Back", DateAddedUtcTicks = 1 }]);
        Assert.False(cleanup.Run(TimeSpan.FromDays(30), albums, start.AddDays(80)).Any);
        Assert.Equal(2, Count("SELECT COUNT(*) FROM liked_songs"));
        Exec(@"INSERT INTO liked_songs VALUES ('C:\Music\Other.mp3', 1);");
        Assert.Equal(1, cleanup.Run(TimeSpan.Zero, albums, start.AddDays(81)).Likes);
    }
}
