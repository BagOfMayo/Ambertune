using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ambertune.Core.Backup;

namespace Ambertune.Core.Pairing;

/// <summary>
/// What a send between the phone and the PC brings over, chosen on the phone before sending. It's a restore of the
/// other side's library, straight from it: <see cref="Replace"/> makes the chosen parts the same as on the sending side
/// (so what was removed there goes here too), otherwise sending only adds.
/// </summary>
public sealed record TransferOptions
{
    /// <summary>Song files this side doesn't have (by place in the music folder, or by the same audio elsewhere).</summary>
    public bool Songs { get; init; } = true;

    public bool Playlists { get; init; } = true;

    /// <summary>Liked songs.</summary>
    public bool Likes { get; init; } = true;

    /// <summary>Liked albums and album pictures.</summary>
    public bool Albums { get; init; } = true;

    /// <summary>Artist, genre and year pictures.</summary>
    public bool Pictures { get; init; } = true;

    /// <summary>Play history (merged: a play that's on both sides counts once).</summary>
    public bool Plays { get; init; } = true;

    /// <summary>Songs' own sound settings.</summary>
    public bool SongSounds { get; init; } = true;

    /// <summary>Make the chosen parts the same as on the sending side (what's only here goes) instead of adding.</summary>
    public bool Replace { get; init; }

    public static TransferOptions From(JsonNode? node) => new()
    {
        Songs = Flag(node, "songs", true),
        Playlists = Flag(node, "playlists", true),
        Likes = Flag(node, "likes", true),
        Albums = Flag(node, "albums", true),
        Pictures = Flag(node, "pictures", true),
        Plays = Flag(node, "plays", true),
        SongSounds = Flag(node, "songSounds", true),
        Replace = Flag(node, "replace", false),
    };

    public JsonObject ToJson() => new()
    {
        ["songs"] = Songs,
        ["playlists"] = Playlists,
        ["likes"] = Likes,
        ["albums"] = Albums,
        ["pictures"] = Pictures,
        ["plays"] = Plays,
        ["songSounds"] = SongSounds,
        ["replace"] = Replace,
    };

    /// <summary>As restore options (pictures: album ones go with <see cref="Albums"/>).</summary>
    public RestoreOptions ToRestore(string? safetyFolder) => new()
    {
        Songs = Songs,
        Playlists = Playlists,
        Likes = Likes || Albums,
        Albums = Albums,
        Pictures = Pictures || Albums,
        Plays = Plays,
        SongSounds = SongSounds,
        Replace = Replace,
        LikedSongs = Likes,
        OtherPictures = Pictures,
        SafetyFolder = safetyFolder,
    };

    private static bool Flag(JsonNode? node, string name, bool fallback)
    {
        try
        {
            return node?[name]?.GetValue<bool>() ?? fallback;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return fallback;
        }
    }
}

/// <summary>Which way songs go, as seen from the PC.</summary>
public enum TransferDirection
{
    FromPhone,
    ToPhone,
}

/// <summary>How a send is going (for the PC's window).</summary>
public sealed record TransferStatus(TrustedPhone Phone, TransferDirection Direction, long Done, long Total, int Files, int FilesDone,
    string? Current, bool Finishing)
{
    /// <summary>While finishing: how far adding the songs that came has got (0 to 1), when known.</summary>
    public double? FinishingShare { get; init; }
}

/// <summary>How a send ended: <see cref="Result"/> for songs that came to this PC, or why it stopped.</summary>
public sealed record TransferEnd(TrustedPhone Phone, TransferDirection Direction, RestoreResult? Result, TransferStop? Stopped);

public enum TransferStop
{
    /// <summary>Stopped on this PC.</summary>
    Cancelled,

    /// <summary>The phone stopped it, or the connection was lost (sending again picks up where it got to).</summary>
    Lost,

    /// <summary>This side couldn't take it in (see the log).</summary>
    Failed,
}

/// <summary>The library a send works with (Ambertune's, or a test one).</summary>
public interface ITransferHost
{
    /// <summary>The songs, as <see cref="LibraryBackup.SongFilesAsync"/> lists them; null with no music folder.</summary>
    Task<IReadOnlyList<(string Path, string? Hash, long Size, string File)>?> SongFilesAsync();

    /// <summary>Writes the library file to send (without songs: they go one by one).</summary>
    Task WritePackageAsync(string path, CancellationToken cancellationToken);

    /// <summary>Restores what came, with the song files that came with it (place in the package → file).</summary>
    Task<RestoreResult> ReceiveAsync(string packagePath, IReadOnlyDictionary<string, string> songFiles, TransferOptions options,
        IProgress<BackupProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>Sends straight from and restores straight into a <see cref="LibraryBackup"/> (tests and tools).</summary>
public sealed class LibraryTransferHost(LibraryBackup backup, string safetyFolder) : ITransferHost
{
    public Task<IReadOnlyList<(string Path, string? Hash, long Size, string File)>?> SongFilesAsync() => backup.SongFilesAsync();

    public Task WritePackageAsync(string path, CancellationToken cancellationToken) =>
        backup.CreateAsync(path, includeSongs: false, cancellationToken: cancellationToken);

    public Task<RestoreResult> ReceiveAsync(string packagePath, IReadOnlyDictionary<string, string> songFiles, TransferOptions options,
        IProgress<BackupProgress>? progress, CancellationToken cancellationToken) =>
        backup.RestoreAsync(packagePath, options.ToRestore(safetyFolder), progress, cancellationToken: cancellationToken, songFiles: songFiles);
}

/// <summary>
/// The wire format of a send (see docs/phone-transfer.md): a line of JSON (a header), sometimes followed by exactly
/// "size" bytes (a song file, a song list, the library file).
/// </summary>
public static class TransferFrames
{
    /// <summary>Biggest song list (about 300 000 songs).</summary>
    public const int MaxListBytes = 64 << 20;

    /// <summary>Biggest library file (it has pictures).</summary>
    public const long MaxLibraryBytes = 2L << 30;

    /// <summary>Biggest song file.</summary>
    public const long MaxSongBytes = 8L << 30;

    public static async Task WriteAsync(Stream stream, JsonObject header, CancellationToken cancel, byte[]? body = null)
    {
        if (body is not null)
        {
            header["size"] = body.Length;
        }

        await stream.WriteAsync(Encoding.UTF8.GetBytes(header.ToJsonString() + "\n"), cancel);
        if (body is not null)
        {
            await stream.WriteAsync(body, cancel);
        }

        await stream.FlushAsync(cancel);
    }

    /// <summary>The next header, or null when the other side closed the connection.</summary>
    public static async Task<JsonObject?> ReadAsync(Stream stream, CancellationToken cancel)
    {
        var bytes = new List<byte>(256);
        var one = new byte[1];
        while (bytes.Count < PairingProtocol.MaxLine)
        {
            if (await stream.ReadAsync(one, cancel) == 0)
            {
                return null;
            }

            if (one[0] == '\n')
            {
                try
                {
                    return JsonNode.Parse(Encoding.UTF8.GetString(bytes.ToArray())) as JsonObject;
                }
                catch (JsonException)
                {
                    throw new IOException("Not a message.");
                }
            }

            bytes.Add(one[0]);
        }

        throw new IOException("Message too long.");
    }

    public static async Task<byte[]> ReadBytesAsync(Stream stream, long size, long max, CancellationToken cancel)
    {
        if (size < 0 || size > max)
        {
            throw new IOException("Too big.");
        }

        var bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, cancel);
        return bytes;
    }

    /// <summary>Copies exactly <paramref name="size"/> bytes (IOException when the connection ends first).</summary>
    public static async Task CopyAsync(Stream from, Stream to, long size, Action<int>? copied, CancellationToken cancel)
    {
        var buffer = new byte[1 << 16];
        var left = size;
        while (left > 0)
        {
            var read = await from.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancel);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            await to.WriteAsync(buffer.AsMemory(0, read), cancel);
            left -= read;
            copied?.Invoke(read);
        }
    }

    /// <summary>A song list: {"hashVersion", "songs": [{"path", "hash", "size"}], "partial": [{"path", "have"}]}.</summary>
    public static byte[] SongList(IEnumerable<(string Path, string? Hash, long Size)> songs, IEnumerable<(string Path, long Have)> partial)
    {
        var list = new JsonArray();
        foreach (var (path, hash, size) in songs)
        {
            var song = new JsonObject { ["path"] = path, ["size"] = size };
            if (hash is not null)
            {
                song["hash"] = hash;
            }

            list.Add(song);
        }

        var parts = new JsonArray();
        foreach (var (path, have) in partial)
        {
            parts.Add(new JsonObject { ["path"] = path, ["have"] = have });
        }

        return Encoding.UTF8.GetBytes(new JsonObject
        {
            ["hashVersion"] = Library.AudioHash.Version,
            ["songs"] = list,
            ["partial"] = parts,
        }.ToJsonString());
    }

    public sealed record SongListData(int HashVersion, IReadOnlyList<(string Path, string? Hash)> Songs, IReadOnlyDictionary<string, long> Partial);

    public static SongListData ReadSongList(byte[] body)
    {
        var root = JsonNode.Parse(body) as JsonObject ?? throw new IOException("Not a song list.");
        var songs = new List<(string, string?)>();
        foreach (var song in root["songs"] as JsonArray ?? [])
        {
            if ((string?)song?["path"] is { Length: > 0 } path)
            {
                songs.Add((path, (string?)song["hash"]));
            }
        }

        var partial = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in root["partial"] as JsonArray ?? [])
        {
            if ((string?)part?["path"] is { Length: > 0 } path && (long?)part["have"] is { } have)
            {
                partial[path] = have;
            }
        }

        return new SongListData((int?)root["hashVersion"] ?? 0, songs, partial);
    }

    /// <summary>The songs in <paramref name="mine"/> the other side doesn't have: not at the same place, nor the same audio elsewhere.</summary>
    public static List<T> Missing<T>(IEnumerable<T> mine, Func<T, (string Path, string? Hash)> key, SongListData theirs)
    {
        var paths = new HashSet<string>(theirs.Songs.Select(s => s.Path), StringComparer.OrdinalIgnoreCase);
        var hashes = theirs.HashVersion == Library.AudioHash.Version
            ? new HashSet<string>(theirs.Songs.Select(s => s.Hash).OfType<string>(), StringComparer.Ordinal)
            : [];
        return mine.Where(m =>
        {
            var (path, hash) = key(m);
            return !paths.Contains(path) && (hash is null || !hashes.Contains(hash));
        }).ToList();
    }
}
