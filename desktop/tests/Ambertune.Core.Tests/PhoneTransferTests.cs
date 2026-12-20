using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Ambertune.Core.Backup;
using Ambertune.Core.Pairing;

namespace Ambertune.Core.Tests;

/// <summary>
/// Sending between a paired phone and the PC: a pretend phone talks to the real listener over TLS (on this PC only),
/// with a real library on the PC and another one standing in for the phone's.
/// </summary>
public sealed class PhoneTransferTests : IDisposable
{
    private const string PhoneId = "phone-1";
    private const string Token = "secret-token";
    private readonly TempDirectory _temp = new();
    private readonly TestAmbertune _pc;
    private readonly TestAmbertune _phone;
    private static readonly DateTime Day = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    public PhoneTransferTests()
    {
        _pc = new TestAmbertune(_temp.Combine("pc"), _temp.Combine("pc-music"));
        _phone = new TestAmbertune(_temp.Combine("phone"), _temp.Combine("phone-music"));
    }

    public void Dispose()
    {
        _pc.Dispose();
        _phone.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task ThePhoneGetsTheSongsItHasnt_FromWhereItGotTo_ThenTheLibrary()
    {
        _pc.Song(@"Kai Rivers\Ocean Drive.mp3", "Ocean Drive", 440);
        var paper = _pc.Song(@"Kai Rivers\Paper Planets.mp3", "Paper Planets", 550);
        var night = _pc.Song(@"Loose\Night Bus.mp3", "Night Bus", 660);
        await _pc.OpenAsync();
        _pc.HashAll();
        var trip = _pc.Playlists.Create("Road trip");
        _pc.Playlists.SaveEntries(trip, [paper, night]);
        var (server, pc) = Start();
        await using var _ = server;
        var ended = Ended(server);

        // The phone has Ocean Drive (same place), Night Bus's audio somewhere else, and the start of Paper Planets.
        var hashes = _pc.Tracks.GetAudioHashes();
        var list = TransferFrames.SongList(
            [("Kai Rivers/Ocean Drive.mp3", null, 1), ("Elsewhere/bus.mp3", hashes[night], 1)],
            [("Kai Rivers/Paper Planets.mp3", 100)]);
        await using var tls = await Connect(server, pc);
        await TransferFrames.WriteAsync(tls, new JsonObject
        {
            ["type"] = "get", ["phoneId"] = PhoneId, ["token"] = Token, ["options"] = new TransferOptions().ToJson(),
        }, default, list);

        var paperBytes = await File.ReadAllBytesAsync(paper);
        var plan = (await TransferFrames.ReadAsync(tls, default))!;
        Assert.Equal(("plan", 1, paperBytes.Length - 100L), ((string?)plan["type"], (int?)plan["files"], (long?)plan["bytes"]));
        var file = (await TransferFrames.ReadAsync(tls, default))!;
        Assert.Equal(("file", "Kai Rivers/Paper Planets.mp3", (long)paperBytes.Length, 100L),
            ((string?)file["type"], (string?)file["path"], (long?)file["size"], (long?)file["offset"]));
        Assert.Equal(paperBytes[100..], await TransferFrames.ReadBytesAsync(tls, paperBytes.Length - 100, long.MaxValue, default));

        var library = (await TransferFrames.ReadAsync(tls, default))!;
        Assert.Equal("library", (string?)library["type"]);
        var package = _temp.Combine("got.ambertune");
        await File.WriteAllBytesAsync(package, await TransferFrames.ReadBytesAsync(tls, (long)library["size"]!, long.MaxValue, default));
        Assert.Equal("end", (string?)(await TransferFrames.ReadAsync(tls, default))!["type"]);
        var info = await LibraryBackup.ReadInfoAsync(package);
        Assert.Equal((3, 0, 1), (info.Manifest.Counts.Songs, info.Manifest.Counts.SongFiles, info.Manifest.Counts.Playlists));

        var end = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((TransferDirection.ToPhone, (TransferStop?)null), (end.Direction, end.Stopped));
        Assert.Empty(Directory.EnumerateFiles(_temp.Combine("incoming"))); // the library file sent isn't kept
    }

    [Fact]
    public async Task ThePhoneSendsSongsAndItsLibrary_ACutOffSendPicksUp_AndTheChosenPartsAreMadeTheSame()
    {
        // On the PC: Night Bus (liked), an album like.
        var pcNight = _pc.Song(@"Loose\Night Bus.mp3", "Night Bus", 660);
        await _pc.OpenAsync();
        _pc.Likes.Add([new KeyValuePair<string, long>(pcNight, Day.Ticks)]);
        _pc.Likes.AddAlbum("kai rivers\u001focean", Day.Ticks);

        // On the phone: Ocean Drive and Night Bus, a playlist of both, Ocean Drive liked.
        var ocean = _phone.Song(@"Kai Rivers\Ocean Drive.mp3", "Ocean Drive", 440);
        var night = _phone.Song(@"Loose\Night Bus.mp3", "Night Bus", 660);
        await _phone.OpenAsync();
        _phone.HashAll();
        var trip = _phone.Playlists.Create("Road trip");
        _phone.Playlists.SaveEntries(trip, [ocean, night]);
        _phone.Likes.Add([new KeyValuePair<string, long>(ocean, Day.AddDays(1).Ticks)]);
        var package = _temp.Combine("from-phone.ambertune");
        await _phone.Backup.CreateAsync(package, includeSongs: false);
        var phoneSongs = (await _phone.Backup.SongFilesAsync())!;
        var oceanBytes = await File.ReadAllBytesAsync(ocean);

        var (server, pc) = Start();
        await using var _ = server;
        var options = new TransferOptions { Replace = true, Albums = false };

        // First try: cut off half way through Ocean Drive.
        var ended = Ended(server);
        await using (var tls = await Connect(server, pc))
        {
            var theirs = await Begin(tls, options);
            var missing = TransferFrames.Missing(phoneSongs, s => (s.Path, s.Hash), theirs);
            Assert.Equal(["Kai Rivers/Ocean Drive.mp3"], missing.Select(m => m.Path));
            await TransferFrames.WriteAsync(tls, new JsonObject { ["type"] = "plan", ["files"] = 1, ["bytes"] = oceanBytes.Length }, default);
            await TransferFrames.WriteAsync(tls, new JsonObject
            {
                ["type"] = "file", ["path"] = "Kai Rivers/Ocean Drive.mp3", ["size"] = oceanBytes.Length, ["offset"] = 0,
            }, default);
            await tls.WriteAsync(oceanBytes.AsMemory(0, 1000));
            await tls.FlushAsync();
        }

        Assert.Equal(TransferStop.Lost, (await ended.Task.WaitAsync(TimeSpan.FromSeconds(10))).Stopped);
        Assert.DoesNotContain(_pc.Likes.GetAll(), l => l.Key.Contains("Ocean")); // nothing changed yet

        // Again: the PC has the first 1000 bytes, the phone sends the rest.
        ended = Ended(server);
        await using (var tls = await Connect(server, pc))
        {
            var theirs = await Begin(tls, options);
            Assert.Equal(1000, theirs.Partial["Kai Rivers/Ocean Drive.mp3"]);
            await TransferFrames.WriteAsync(tls, new JsonObject { ["type"] = "plan", ["files"] = 1, ["bytes"] = oceanBytes.Length - 1000 }, default);
            await TransferFrames.WriteAsync(tls, new JsonObject
            {
                ["type"] = "file", ["path"] = "Kai Rivers/Ocean Drive.mp3", ["size"] = oceanBytes.Length, ["offset"] = 1000,
            }, default);
            await tls.WriteAsync(oceanBytes.AsMemory(1000));
            await TransferFrames.WriteAsync(tls, new JsonObject { ["type"] = "library" }, default, await File.ReadAllBytesAsync(package));
            JsonObject answer;
            do
            {
                answer = (await TransferFrames.ReadAsync(tls, default))!;
            }
            while ((string?)answer["type"] == "working");

            Assert.Equal("done", (string?)answer["type"]);
            Assert.Equal(1, (int?)answer["result"]!["songsCopied"]);
        }

        var end = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((TransferDirection.FromPhone, (TransferStop?)null, 1), (end.Direction, end.Stopped, end.Result!.SongsCopied));

        var pcOcean = Path.Combine(_pc.Music, "Kai Rivers", "Ocean Drive.mp3");
        Assert.Equal(oceanBytes, await File.ReadAllBytesAsync(pcOcean));
        Assert.NotNull(_pc.Library.FindTrack(pcOcean));
        Assert.Equal([pcOcean, pcNight], Assert.Single(_pc.Playlists.GetAll(), p => p.Name == "Road trip").Paths);
        // Made the same: only the phone's like; the album like stays (albums weren't chosen).
        Assert.Equal([pcOcean], _pc.Likes.GetAll().Select(l => l.Key));
        Assert.Single(_pc.Likes.GetAlbums());
        Assert.NotNull(end.Result.SafetyBackup);
        Assert.False(Directory.Exists(_temp.Combine("incoming"))
                     && Directory.EnumerateFileSystemEntries(_temp.Combine("incoming")).Any()); // cleared away
    }

    [Fact]
    public async Task AnUnknownPhoneGetsNothing()
    {
        var (server, pc) = Start();
        await using var _ = server;
        await using var tls = await Connect(server, pc);
        await TransferFrames.WriteAsync(tls, new JsonObject { ["type"] = "send", ["phoneId"] = PhoneId, ["token"] = "wrong" }, default);
        Assert.Equal("unknown", (string?)(await TransferFrames.ReadAsync(tls, default))!["reason"]);
    }

    private (PairingServer Server, PcIdentity Pc) Start()
    {
        var folder = _temp.Combine("pairing");
        var pc = PcIdentity.LoadOrCreate(folder, "Test PC");
        var phones = new TrustedPhones(folder);
        if (phones.All.Count == 0)
        {
            phones.Add(PhoneId, "Pixel", Token, Day);
        }

        var server = new PairingServer(pc, phones, IPAddress.Loopback)
        {
            Transfers = new LibraryTransferHost(_pc.Backup, _pc.Paths.BackupsDirectory),
            IncomingFolder = _temp.Combine("incoming"),
        };
        server.Start();
        return (server, pc);
    }

    private static TaskCompletionSource<TransferEnd> Ended(PairingServer server)
    {
        var done = new TaskCompletionSource<TransferEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<TransferEnd>? handler = null;
        handler = (_, e) =>
        {
            server.TransferEnded -= handler;
            done.TrySetResult(e);
        };
        server.TransferEnded += handler;
        return done;
    }

    private static async Task<TransferFrames.SongListData> Begin(Stream tls, TransferOptions options)
    {
        await TransferFrames.WriteAsync(tls, new JsonObject
        {
            ["type"] = "send", ["phoneId"] = PhoneId, ["token"] = Token, ["options"] = options.ToJson(),
        }, default);
        var ready = (await TransferFrames.ReadAsync(tls, default))!;
        Assert.Equal("ready", (string?)ready["type"]);
        return TransferFrames.ReadSongList(await TransferFrames.ReadBytesAsync(tls, (long)ready["size"]!, long.MaxValue, default));
    }

    private static async Task<SslStream> Connect(PairingServer server, PcIdentity pc)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        var tls = new SslStream(client.GetStream(), false,
            (_, certificate, _, _) => certificate is not null && PairingProtocol.Fingerprint(certificate.GetRawCertData()) == pc.Fingerprint);
        await tls.AuthenticateAsClientAsync("ambertune");
        return tls;
    }
}
