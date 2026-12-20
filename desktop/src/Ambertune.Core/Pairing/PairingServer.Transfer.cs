using System.Text.Json;
using System.Text.Json.Nodes;
using Ambertune.Core.Backup;

namespace Ambertune.Core.Pairing;

// Sending songs and the library between a paired phone and this PC (see docs/phone-transfer.md). The phone always
// starts it: "send" (phone → PC) or "get" (PC → phone), one at a time.
public sealed partial class PairingServer
{
    /// <summary>How long the other side may stay quiet in the middle of a send.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);

    private CancellationTokenSource? _transfer;

    /// <summary>The library sends work with; none: phones are told this PC can't take sends.</summary>
    public ITransferHost? Transfers { get; set; }

    /// <summary>
    /// Where songs from phones wait until a send is done (a send that's cut off keeps them, and the next one picks up
    /// where it got to).
    /// </summary>
    public string? IncomingFolder { get; set; }

    /// <summary>A send started or moved on (raised on a background thread, at most about ten times a second).</summary>
    public event EventHandler<TransferStatus>? TransferChanged;

    /// <summary>A send ended (raised on a background thread).</summary>
    public event EventHandler<TransferEnd>? TransferEnded;

    public bool IsTransferring
    {
        get
        {
            lock (_gate)
            {
                return _transfer is not null;
            }
        }
    }

    /// <summary>Stops the send going on (the phone is told).</summary>
    public void CancelTransfer()
    {
        lock (_gate)
        {
            _transfer?.Cancel();
        }
    }

    private static JsonObject? TransferMessage(string line)
    {
        try
        {
            return JsonNode.Parse(line) is JsonObject message && (string?)message["type"] is "send" or "get" ? message : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task Transfer(Stream stream, JsonObject message, CancellationTokenSource idle, CancellationToken stop)
    {
        idle.CancelAfter(IdleTimeout);
        var phoneId = (string?)message["phoneId"] ?? "";
        var phone = phoneId.Length is > 0 and <= 100 ? _phones.Check(phoneId, (string?)message["token"] ?? "", _clock()) : null;
        if (phone is null)
        {
            await TransferFrames.WriteAsync(stream, Error("unknown"), idle.Token);
            return;
        }

        Seen?.Invoke(this, new PhoneEvent(phone));
        if (Transfers is not { } host || IncomingFolder is not { } incoming)
        {
            await TransferFrames.WriteAsync(stream, Error("no-library"), idle.Token);
            return;
        }

        CancellationTokenSource? mine = null;
        lock (_gate)
        {
            if (_transfer is null)
            {
                _transfer = mine = new CancellationTokenSource();
            }
        }

        if (mine is null)
        {
            await TransferFrames.WriteAsync(stream, Error("busy"), idle.Token);
            return;
        }

        var direction = (string?)message["type"] == "send" ? TransferDirection.FromPhone : TransferDirection.ToPhone;
        var options = TransferOptions.From(message["options"]);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(mine.Token, idle.Token, stop);
        var run = new TransferRun(this, stream, phone, direction, idle, both.Token);
        try
        {
            run.Report(0, 0, 0, 0, null, false);
            RestoreResult? result = null;
            if (direction == TransferDirection.FromPhone)
            {
                result = await run.Receive(host, Path.Combine(incoming, PairingProtocol.TokenHash(phone.Id)[..16]), options);
            }
            else
            {
                await run.Send(host, incoming, options, message);
            }

            if (result is not null || direction == TransferDirection.ToPhone)
            {
                Log.Info($"Sent {(direction == TransferDirection.FromPhone ? "from" : "to")} a phone (\"{phone.Name}\").");
                TransferEnded?.Invoke(this, new TransferEnd(phone, direction, result, null));
            }
        }
        catch (Exception ex) when (mine.IsCancellationRequested)
        {
            Log.Info($"A send with a phone was stopped on this PC. ({ex.GetType().Name})");
            try
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await TransferFrames.WriteAsync(stream, Error("cancelled"), quick.Token);
            }
            catch (Exception)
            {
                // it's going away anyway
            }

            TransferEnded?.Invoke(this, new TransferEnd(phone, direction, null, TransferStop.Cancelled));
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Net.Sockets.SocketException
                                       or System.Security.Authentication.AuthenticationException)
        {
            Log.Info($"A send with a phone ended before it was done: {ex.Message}");
            TransferEnded?.Invoke(this, new TransferEnd(phone, direction, null, TransferStop.Lost));
        }
        catch (Exception ex)
        {
            Log.Warn("A send with a phone failed.", ex);
            try
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await TransferFrames.WriteAsync(stream, Error(ex is BackupException ? "library" : "failed"), quick.Token);
            }
            catch (Exception)
            {
                // it's going away anyway
            }

            TransferEnded?.Invoke(this, new TransferEnd(phone, direction, null, TransferStop.Failed));
        }
        finally
        {
            lock (_gate)
            {
                _transfer = null;
            }

            mine.Dispose();
        }
    }

    // The latest progress of the restore, straight from its thread (not posted anywhere).
    private sealed class LatestProgress : IProgress<BackupProgress>
    {
        private long _done;
        private long _total;

        public (long Done, long Total) Latest => (Interlocked.Read(ref _done), Interlocked.Read(ref _total));

        public void Report(BackupProgress value)
        {
            Interlocked.Exchange(ref _done, value.Done);
            Interlocked.Exchange(ref _total, value.Total);
        }
    }

    private sealed class TransferRun(PairingServer server, Stream stream, TrustedPhone phone, TransferDirection direction,
        CancellationTokenSource idle, CancellationToken cancel)
    {
        private long _lastReport;

        private CancellationToken Net()
        {
            idle.CancelAfter(IdleTimeout);
            return cancel;
        }

        // While this side works (writing the library file, restoring), the other side waits as long as it takes.
        private void Busy() => idle.CancelAfter(Timeout.InfiniteTimeSpan);

        public void Report(long done, long total, int files, int filesDone, string? current, bool finishing, bool force = true)
        {
            var now = Environment.TickCount64;
            if (!force && now - _lastReport < 100)
            {
                return;
            }

            _lastReport = now;
            server.TransferChanged?.Invoke(server, new TransferStatus(phone, direction, done, total, files, filesDone, current, finishing));
        }

        // Phone → PC: tell the phone what's here, take the songs and the library file, then restore it.
        public async Task<RestoreResult?> Receive(ITransferHost host, string staging, TransferOptions options)
        {
            Busy();
            var songs = await host.SongFilesAsync();
            if (songs is null)
            {
                await TransferFrames.WriteAsync(stream, Error("no-folder"), Net());
                return null;
            }

            var music = Path.Combine(staging, "music");
            var partial = Directory.Exists(music)
                ? Directory.EnumerateFiles(music, "*", SearchOption.AllDirectories)
                    .Select(f => (Path.GetRelativePath(music, f).Replace('\\', '/'), new FileInfo(f).Length)).ToList()
                : [];
            await TransferFrames.WriteAsync(stream, new JsonObject { ["type"] = "ready" }, Net(),
                TransferFrames.SongList(songs.Select(s => (s.Path, s.Hash, s.Size)), partial));

            long done = 0, total = 0;
            int files = 0, filesDone = 0;
            string? library = null;
            while (library is null)
            {
                var header = await TransferFrames.ReadAsync(stream, Net()) ?? throw new EndOfStreamException();
                var size = (long?)header["size"] ?? -1;
                switch ((string?)header["type"])
                {
                    case "plan":
                        files = (int?)header["files"] ?? 0;
                        total = (long?)header["bytes"] ?? 0;
                        Report(0, total, files, 0, null, false);
                        break;
                    case "file":
                    {
                        var path = (string?)header["path"] ?? "";
                        var offset = (long?)header["offset"] ?? 0;
                        var local = Path.IsPathFullyQualified(path) ? null : LibraryPackage.ToLocalPath(path, music);
                        if (local is null || !Library.AudioFormats.IsSupported(local) || size < 0 || size > TransferFrames.MaxSongBytes || offset < 0 || offset > size)
                        {
                            throw new IOException("A song that can't go into the music folder.");
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                        await using (var file = new FileStream(local, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1 << 16))
                        {
                            if (offset > file.Length)
                            {
                                throw new IOException("A song picks up after its end.");
                            }

                            file.SetLength(offset);
                            file.Position = offset;
                            var name = Path.GetFileName(local);
                            await TransferFrames.CopyAsync(stream, file, size - offset, read =>
                            {
                                done += read;
                                Report(done, total, files, filesDone, name, false, force: false);
                            }, Net());
                        }

                        filesDone++;
                        Report(done, total, files, filesDone, null, false);
                        break;
                    }
                    case "library":
                    {
                        if (size < 0 || size > TransferFrames.MaxLibraryBytes)
                        {
                            throw new IOException("The library file is too big.");
                        }

                        Directory.CreateDirectory(staging);
                        library = Path.Combine(staging, "library" + LibraryPackage.Extension);
                        await using var file = new FileStream(library, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                        await TransferFrames.CopyAsync(stream, file, size, null, Net());
                        break;
                    }
                    default:
                        throw new IOException("Not a message of a send.");
                }
            }

            // Everything's here: restore it, telling the phone it's still going every few seconds.
            Report(done, total, files, filesDone, null, true);
            var songFiles = Directory.Exists(music)
                ? Directory.EnumerateFiles(music, "*", SearchOption.AllDirectories)
                    .ToDictionary(f => Path.GetRelativePath(music, f).Replace('\\', '/'), f => f, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>();
            Busy();
            var copying = new LatestProgress();
            var restore = host.ReceiveAsync(library, songFiles, options, copying, cancel);
            while (await Task.WhenAny(restore, Task.Delay(1000, CancellationToken.None)) != restore)
            {
                var (copied, of) = copying.Latest;
                var working = new JsonObject { ["type"] = "working" };
                if (of > 0)
                {
                    working["done"] = copied;
                    working["total"] = of;
                }

                server.TransferChanged?.Invoke(server, new TransferStatus(phone, direction, done, total, files, filesDone, null, true)
                {
                    FinishingShare = of > 0 ? (double)copied / of : null,
                });
                await TransferFrames.WriteAsync(stream, working, Net());
                Busy();
            }

            var result = await restore;
            var answer = new JsonObject
            {
                ["type"] = "done",
                ["result"] = JsonSerializer.SerializeToNode(result, LibraryPackage.Json),
            };
            try
            {
                Directory.Delete(staging, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Couldn't clear away the songs a phone sent.", ex);
            }

            await TransferFrames.WriteAsync(stream, answer, Net());
            return result;
        }

        // PC → phone: the songs the phone doesn't have (from where it got to), then the library file.
        public async Task Send(ITransferHost host, string incoming, TransferOptions options, JsonObject message)
        {
            var theirs = TransferFrames.ReadSongList(
                await TransferFrames.ReadBytesAsync(stream, (long?)message["size"] ?? -1, TransferFrames.MaxListBytes, Net()));
            Busy();
            var songs = await host.SongFilesAsync();
            if (songs is null)
            {
                await TransferFrames.WriteAsync(stream, Error("no-folder"), Net());
                return;
            }

            var plan = new List<(string Path, string File, long Size, long Offset)>();
            if (options.Songs)
            {
                foreach (var song in TransferFrames.Missing(songs, s => (s.Path, s.Hash), theirs))
                {
                    var info = new FileInfo(song.File);
                    if (!info.Exists)
                    {
                        continue;
                    }

                    var have = theirs.Partial.GetValueOrDefault(song.Path);
                    if (have == info.Length)
                    {
                        continue; // the phone has all of it already, from a send that was cut off
                    }

                    plan.Add((song.Path, song.File, info.Length, have > 0 && have < info.Length ? have : 0));
                }
            }

            var total = plan.Sum(p => p.Size - p.Offset);
            await TransferFrames.WriteAsync(stream, new JsonObject { ["type"] = "plan", ["files"] = plan.Count, ["bytes"] = total }, Net());
            Report(0, total, plan.Count, 0, null, false);
            long done = 0;
            var filesDone = 0;
            foreach (var (path, file, size, offset) in plan)
            {
                FileStream input;
                try
                {
                    input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Couldn't send '{file}' to a phone; it's left out.", ex);
                    done += size - offset;
                    continue;
                }

                await using (input)
                {
                    var length = input.Length; // the file now (it may have changed since the library read it)
                    var from = offset < length ? offset : 0;
                    input.Position = from;
                    await TransferFrames.WriteAsync(stream, new JsonObject
                    {
                        ["type"] = "file",
                        ["path"] = path,
                        ["size"] = length,
                        ["offset"] = from,
                        ["modified"] = File.GetLastWriteTimeUtc(file).ToString("o"),
                    }, Net());
                    var name = Path.GetFileName(file);
                    await TransferFrames.CopyAsync(input, stream, length - from, read =>
                    {
                        done += read;
                        Report(done, total, plan.Count, filesDone, name, false, force: false);
                    }, Net());
                }

                filesDone++;
                Report(done, total, plan.Count, filesDone, null, false);
            }

            // The library file last.
            Report(done, total, plan.Count, filesDone, null, true);
            Directory.CreateDirectory(incoming);
            var package = Path.Combine(incoming, $"to-phone-{Guid.NewGuid():N}{LibraryPackage.Extension}");
            try
            {
                Busy();
                await host.WritePackageAsync(package, cancel);
                await using (var input = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                {
                    await TransferFrames.WriteAsync(stream, new JsonObject { ["type"] = "library", ["size"] = input.Length }, Net());
                    await TransferFrames.CopyAsync(input, stream, input.Length, null, Net());
                }

                await TransferFrames.WriteAsync(stream, new JsonObject { ["type"] = "end" }, Net());
            }
            finally
            {
                try
                {
                    File.Delete(package);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
