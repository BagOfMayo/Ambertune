using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Ambertune.Core.Pairing;

namespace Ambertune.Core.Tests;

/// <summary>
/// Pairing with a phone: the code and proofs, the PC's certificate kept between starts, the trusted phones, and a
/// pretend phone talking to the real listener over TLS (on this PC only).
/// </summary>
public sealed class PairingTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private DateTime _now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void CodesProofsAndQrText()
    {
        var code = PairingProtocol.NewCode();
        Assert.Equal(16, code.Length);
        Assert.All(code, c => Assert.Contains(c, PairingProtocol.CodeAlphabet));
        Assert.Equal("ABCD-EFGH-JKLM-NPQR", PairingProtocol.ShowCode("ABCDEFGHJKLMNPQR"));
        Assert.Equal("ABCDEFGHJKLMNPQR", PairingProtocol.NormalizeCode(" abcd-efgh jklm–npqr "));
        // The same proof for the code however it's typed; another certificate or phone gives another one.
        var proof = PairingProtocol.PhoneProof("ABCDEFGHJKLMNPQR", "fp", "phone-1");
        Assert.Equal(proof, PairingProtocol.PhoneProof("abcd-efgh-jklm-npqr", "fp", "phone-1"));
        Assert.NotEqual(proof, PairingProtocol.PhoneProof("ABCDEFGHJKLMNPQR", "other", "phone-1"));
        Assert.NotEqual(proof, PairingProtocol.PhoneProof("ABCDEFGHJKLMNPQR", "fp", "phone-2"));
        Assert.NotEqual(proof, PairingProtocol.PcProof("ABCDEFGHJKLMNPQR", "fp", "phone-1", "t"));
        Assert.Equal(
            "ambertune:pair?v=1&a=192.168.1.20%2C10.0.0.5&p=47321&c=ABCDEFGHJKLMNPQR&f=fp&n=Living%20room%20PC",
            PairingProtocol.QrText(["192.168.1.20", "10.0.0.5"], 47321, "ABCDEFGHJKLMNPQR", "fp", "Living room PC"));
    }

    [Fact]
    public void ThePcKeepsItsIdAndCertificate()
    {
        var folder = Path.Combine(_temp.Root, "pairing");
        var first = PcIdentity.LoadOrCreate(folder, "PC");
        var again = PcIdentity.LoadOrCreate(folder, "PC");
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(first.Fingerprint, again.Fingerprint);
        Assert.True(again.Certificate.HasPrivateKey);
        Assert.NotEqual(first.Fingerprint, PcIdentity.LoadOrCreate(Path.Combine(_temp.Root, "other")).Fingerprint);
    }

    [Fact]
    public void TrustedPhonesKeepOnlyTheTokensHash()
    {
        var folder = Path.Combine(_temp.Root, "pairing");
        var phones = new TrustedPhones(folder);
        phones.Add("p1", "Pixel\u0007 7", "secret-token", _now);
        Assert.DoesNotContain("secret-token", File.ReadAllText(Path.Combine(folder, "phones.json")));
        Assert.Null(phones.Check("p1", "wrong", _now));
        Assert.Null(phones.Check("p2", "secret-token", _now));
        var seen = phones.Check("p1", "secret-token", _now.AddHours(1));
        Assert.Equal("Pixel 7", seen!.Name);
        Assert.Equal(_now.AddHours(1), new TrustedPhones(folder).All.Single().LastSeenUtc); // kept
        Assert.True(phones.Remove("p1"));
        Assert.Empty(new TrustedPhones(folder).All);
    }

    [Fact]
    public async Task APhonePairsSaysHelloAndForgets()
    {
        var (server, pc, phones) = Start();
        await using var _ = server;
        TrustedPhone? paired = null;
        server.Paired += (_, e) => paired = e.Phone;

        // No code shown: no pairing.
        Assert.Equal("not-pairing", (string?)(await Send(server, pc.Fingerprint, Pair("phone-1", "ABCDEFGHJKLMNPQR", pc.Fingerprint)))["reason"]);

        var session = server.StartPairing();
        Assert.Contains($"c={session.Code}", server.QrText(session));
        Assert.Equal("code", (string?)(await Send(server, pc.Fingerprint, Pair("phone-1", "WRONGWRONGWRONG2", pc.Fingerprint)))["reason"]);

        var answer = await Send(server, pc.Fingerprint, Pair("phone-1", PairingProtocol.ShowCode(session.Code).ToLowerInvariant(), pc.Fingerprint));
        Assert.Equal("paired", (string?)answer["type"]);
        Assert.Equal(pc.Id, (string?)answer["pcId"]);
        var token = (string)answer["token"]!;
        Assert.Equal(PairingProtocol.PcProof(session.Code, pc.Fingerprint, "phone-1", token), (string?)answer["proof"]);
        Assert.Equal("Pixel 7", paired!.Name);

        // The code works once.
        Assert.Equal("not-pairing", (string?)(await Send(server, pc.Fingerprint, Pair("phone-2", session.Code, pc.Fingerprint)))["reason"]);

        var hello = new JsonObject { ["type"] = "hello", ["phoneId"] = "phone-1", ["token"] = token };
        Assert.Equal("welcome", (string?)(await Send(server, pc.Fingerprint, hello))["type"]);
        Assert.Equal("unknown", (string?)(await Send(server, pc.Fingerprint, new JsonObject { ["type"] = "hello", ["phoneId"] = "phone-1", ["token"] = "nope" }))["reason"]);

        var forget = new JsonObject { ["type"] = "forget", ["phoneId"] = "phone-1", ["token"] = token };
        Assert.Equal("forgotten", (string?)(await Send(server, pc.Fingerprint, forget))["type"]);
        Assert.Empty(phones.All);
        Assert.Equal("unknown", (string?)(await Send(server, pc.Fingerprint, hello))["reason"]);
    }

    [Fact]
    public async Task SomeoneInBetweenCantPairAndCodesRunOut()
    {
        var (server, pc, _) = Start();
        await using var __ = server;
        var session = server.StartPairing();
        // A proof made for another certificate (someone in between with their own) is a wrong code.
        Assert.Equal("code", (string?)(await Send(server, pc.Fingerprint, Pair("phone-1", session.Code, "their-fingerprint")))["reason"]);
        for (var i = 1; i < PairingProtocol.WrongCodesAllowed; i++)
        {
            await Send(server, pc.Fingerprint, Pair("phone-1", "WRONGWRONGWRONG2", pc.Fingerprint));
        }

        Assert.Equal("expired", (string?)(await Send(server, pc.Fingerprint, Pair("phone-1", session.Code, pc.Fingerprint)))["reason"]);

        // A new code; past its time it stops working.
        session = server.StartPairing();
        _now += PairingProtocol.CodeLifetime + TimeSpan.FromSeconds(1);
        Assert.Equal("expired", (string?)(await Send(server, pc.Fingerprint, Pair("phone-1", session.Code, pc.Fingerprint)))["reason"]);
        Assert.Equal("bad-message", (string?)server.Answer("not json")["reason"]);
    }

    [Fact]
    public async Task PhonesFindThePcOnTheNetwork()
    {
        var (server, pc, _) = Start();
        await using var _ = server;
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var ask = Encoding.ASCII.GetBytes("AMBERTUNE-FIND 1 " + pc.Id);
        await udp.SendAsync(ask, new IPEndPoint(IPAddress.Loopback, PairingProtocol.DiscoveryPort));
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reply = await udp.ReceiveAsync(wait.Token);
        Assert.Equal($"AMBERTUNE-HERE 1 {pc.Id} {server.Port}", Encoding.ASCII.GetString(reply.Buffer));
    }

    [Fact]
    public async Task StoppingDoesNotNeedTheCallersThread()
    {
        // Ambertune stops the listener from its window's thread while that thread waits for it (closing, switching
        // profile): the stop mustn't need that thread to finish, or Ambertune hangs and never closes or starts again.
        var (server, _, _) = Start();
        await Task.Delay(200); // the accept loop is waiting
        var blocked = new NeverRunsContext();
        var before = SynchronizationContext.Current;
        Task stopping;
        SynchronizationContext.SetSynchronizationContext(blocked);
        try
        {
            stopping = server.StopAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

#pragma warning disable xUnit1031 // waiting here, with a time limit, is what the test checks
        Assert.True(stopping.Wait(TimeSpan.FromSeconds(5)), "StopAsync waited for the blocked thread");
#pragma warning restore xUnit1031
    }

    // A window thread that is busy waiting: whatever is posted to it never runs.
    private sealed class NeverRunsContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }

    private (PairingServer Server, PcIdentity Pc, TrustedPhones Phones) Start()
    {
        var folder = Path.Combine(_temp.Root, "pairing");
        var pc = PcIdentity.LoadOrCreate(folder, "Test PC");
        var phones = new TrustedPhones(folder);
        var server = new PairingServer(pc, phones, IPAddress.Loopback, () => _now);
        server.Start();
        return (server, pc, phones);
    }

    private static JsonObject Pair(string phoneId, string code, string fingerprint) => new()
    {
        ["type"] = "pair",
        ["version"] = 1,
        ["phoneId"] = phoneId,
        ["phoneName"] = "Pixel 7",
        ["proof"] = PairingProtocol.PhoneProof(code, fingerprint, phoneId),
    };

    /// <summary>One message over TLS, as the phone sends it; the PC's certificate must be the one expected.</summary>
    private static async Task<JsonObject> Send(PairingServer server, string fingerprint, JsonObject message)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        await using var tls = new SslStream(client.GetStream(), false,
            (_, certificate, _, _) => certificate is not null && PairingProtocol.Fingerprint(certificate.GetRawCertData()) == fingerprint);
        await tls.AuthenticateAsClientAsync("ambertune");
        await tls.WriteAsync(Encoding.UTF8.GetBytes(message.ToJsonString() + "\n"));
        using var reader = new StreamReader(tls, Encoding.UTF8);
        return (JsonObject)JsonNode.Parse((await reader.ReadLineAsync())!)!;
    }
}
