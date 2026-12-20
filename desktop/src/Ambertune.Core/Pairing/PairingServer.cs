using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ambertune.Core.Pairing;

/// <summary>A pairing code being shown: it works once, for <see cref="PairingProtocol.CodeLifetime"/>.</summary>
public sealed class PairingSession
{
    internal PairingSession(string code, DateTime expiresUtc)
    {
        Code = code;
        ExpiresUtc = expiresUtc;
    }

    public string Code { get; }

    public DateTime ExpiresUtc { get; }

    internal int WrongCodes { get; set; }

    internal bool Used { get; set; }
}

/// <summary>A phone paired, or connected again.</summary>
public sealed record PhoneEvent(TrustedPhone Phone);

/// <summary>
/// Listens for Ambertune on phones (encrypted, see <see cref="PairingProtocol"/>): pairing while a code is shown,
/// "hello" from paired phones, and "forget" when a phone unpairs. It also answers phones looking for this PC on the
/// Wi-Fi (its address may have changed since pairing).
/// </summary>
public sealed partial class PairingServer : IAsyncDisposable
{
    private readonly PcIdentity _pc;
    private readonly TrustedPhones _phones;
    private readonly IPAddress _bindTo;
    private readonly Func<DateTime> _clock;
    private readonly object _gate = new();
    private TcpListener? _listener;
    private UdpClient? _discovery;
    private CancellationTokenSource? _stop;
    private PairingSession? _session;

    public PairingServer(PcIdentity pc, TrustedPhones phones, IPAddress? bindTo = null, Func<DateTime>? clock = null)
    {
        _pc = pc;
        _phones = phones;
        _bindTo = bindTo ?? IPAddress.Any;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>A phone paired (raised on a background thread).</summary>
    public event EventHandler<PhoneEvent>? Paired;

    /// <summary>A paired phone connected (raised on a background thread).</summary>
    public event EventHandler<PhoneEvent>? Seen;

    /// <summary>The port it listens on, once started (0 before).</summary>
    public int Port { get; private set; }

    public bool IsRunning => _listener is not null;

    /// <summary>Starts listening, on <see cref="PairingProtocol.DefaultPort"/> or, when that's taken, any free port.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_listener is not null)
            {
                return;
            }

            TcpListener listener;
            try
            {
                listener = new TcpListener(_bindTo, PairingProtocol.DefaultPort);
                listener.Start();
            }
            catch (SocketException)
            {
                listener = new TcpListener(_bindTo, 0);
                listener.Start();
            }

            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _stop = new CancellationTokenSource();
            _ = AcceptLoop(listener, _stop.Token);

            try
            {
                _discovery = new UdpClient(new IPEndPoint(_bindTo, PairingProtocol.DiscoveryPort)) { EnableBroadcast = true };
                _ = DiscoveryLoop(_discovery, _stop.Token);
            }
            catch (SocketException ex)
            {
                Log.Warn("Phones can't look for this PC on the Wi-Fi (the port is taken); they'll use its last address.", ex);
            }

            Log.Info($"Listening for phones on port {Port}.");
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? stop;
        lock (_gate)
        {
            stop = _stop;
            _listener?.Stop();
            _discovery?.Dispose();
            _listener = null;
            _discovery = null;
            _stop = null;
            Port = 0;
        }

        if (stop is not null)
        {
            // Not back on the caller's thread: Ambertune waits for this on its window's thread as it closes.
            await stop.CancelAsync().ConfigureAwait(false);
            stop.Dispose();
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    /// <summary>Shows a new code (the one before stops working).</summary>
    public PairingSession StartPairing()
    {
        lock (_gate)
        {
            _session = new PairingSession(PairingProtocol.NewCode(), _clock() + PairingProtocol.CodeLifetime);
            return _session;
        }
    }

    /// <summary>The code stops working (its window closed).</summary>
    public void StopPairing()
    {
        lock (_gate)
        {
            _session = null;
        }
    }

    /// <summary>The QR code's text for <paramref name="session"/>.</summary>
    public string QrText(PairingSession session) =>
        PairingProtocol.QrText(LocalAddresses(), Port, session.Code, _pc.Fingerprint, _pc.Name);

    /// <summary>This PC's addresses on its networks (IPv4; the ones with a gateway, like the home Wi-Fi, first).</summary>
    public static IReadOnlyList<string> LocalAddresses()
    {
        var found = new List<(string Address, bool Gateway)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            var properties = nic.GetIPProperties();
            var gateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            foreach (var unicast in properties.UnicastAddresses)
            {
                var address = unicast.Address;
                if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address) && !address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                {
                    found.Add((address.ToString(), gateway));
                }
            }
        }

        return found.OrderByDescending(f => f.Gateway).Select(f => f.Address).Distinct().ToList();
    }

    private async Task AcceptLoop(TcpListener listener, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stop);
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Serve(client, stop);
        }
    }

    private async Task Serve(TcpClient client, CancellationToken stop)
    {
        using var _ = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await using var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _pc.Certificate,
                EnabledSslProtocols = SslProtocols.None, // what Windows allows: TLS 1.2 or 1.3
                ClientCertificateRequired = false,
            }, timeout.Token);

            var line = await ReadLine(tls, timeout.Token);
            if (line is null)
            {
                return;
            }

            if (TransferMessage(line) is { } transfer)
            {
                await Transfer(tls, transfer, timeout, stop);
                return;
            }

            var answer = Answer(line);
            var bytes = Encoding.UTF8.GetBytes(answer.ToJsonString() + "\n");
            await tls.WriteAsync(bytes, timeout.Token);
            await tls.FlushAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException or SocketException)
        {
            // A phone that went away, or something that isn't Ambertune: nothing to do.
        }
        catch (Exception ex)
        {
            Log.Warn("A phone's connection failed.", ex);
        }
    }

    /// <summary>The answer to one message (internal for tests).</summary>
    internal JsonObject Answer(string line)
    {
        JsonObject message;
        try
        {
            message = JsonNode.Parse(line) as JsonObject ?? throw new JsonException();
        }
        catch (JsonException)
        {
            return Error("bad-message");
        }

        var type = (string?)message["type"];
        var phoneId = (string?)message["phoneId"] ?? "";
        if (phoneId.Length is 0 or > 100)
        {
            return Error("bad-message");
        }

        switch (type)
        {
            case "pair":
                return Pair(phoneId, (string?)message["phoneName"] ?? "Phone", (string?)message["proof"] ?? "");
            case "hello":
            {
                var phone = _phones.Check(phoneId, (string?)message["token"] ?? "", _clock());
                if (phone is null)
                {
                    return Error("unknown");
                }

                Seen?.Invoke(this, new PhoneEvent(phone));
                return Welcome("welcome");
            }
            case "forget":
                if (_phones.Check(phoneId, (string?)message["token"] ?? "", _clock()) is null)
                {
                    return Error("unknown");
                }

                _phones.Remove(phoneId);
                Log.Info("A phone unpaired itself.");
                return new JsonObject { ["type"] = "forgotten" };
            default:
                return Error("bad-message");
        }
    }

    private JsonObject Pair(string phoneId, string phoneName, string proof)
    {
        string code;
        lock (_gate)
        {
            var session = _session;
            if (session is null || session.Used)
            {
                return Error("not-pairing");
            }

            if (_clock() > session.ExpiresUtc || session.WrongCodes >= PairingProtocol.WrongCodesAllowed)
            {
                return Error("expired");
            }

            if (!PairingProtocol.Same(proof, PairingProtocol.PhoneProof(session.Code, _pc.Fingerprint, phoneId)))
            {
                session.WrongCodes++;
                Log.Warn("A phone tried to pair with a wrong code.");
                return Error("code");
            }

            session.Used = true;
            code = session.Code;
        }

        var token = PairingProtocol.NewToken();
        _phones.Add(phoneId, phoneName, token, _clock());
        var phone = _phones.All.First(p => p.Id == phoneId);
        Log.Info($"Paired with a phone (\"{phone.Name}\").");
        Paired?.Invoke(this, new PhoneEvent(phone));
        var answer = Welcome("paired");
        answer["token"] = token;
        answer["proof"] = PairingProtocol.PcProof(code, _pc.Fingerprint, phoneId, token);
        return answer;
    }

    private JsonObject Welcome(string type) => new()
    {
        ["type"] = type,
        ["version"] = PairingProtocol.Version,
        ["pcId"] = _pc.Id,
        ["pcName"] = _pc.Name,
    };

    private static JsonObject Error(string reason) => new() { ["type"] = "error", ["reason"] = reason };

    private static async Task<string?> ReadLine(Stream stream, CancellationToken cancel)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (bytes.Count < PairingProtocol.MaxLine)
        {
            if (await stream.ReadAsync(one, cancel) == 0)
            {
                return null;
            }

            if (one[0] == '\n')
            {
                return Encoding.UTF8.GetString(bytes.ToArray());
            }

            bytes.Add(one[0]);
        }

        return null;
    }

    // "AMBERTUNE-FIND 1 <pc id>" → "AMBERTUNE-HERE 1 <pc id> <port>", only for this PC's id.
    private async Task DiscoveryLoop(UdpClient udp, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await udp.ReceiveAsync(stop);
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                return;
            }

            if (received.Buffer.Length > 200)
            {
                continue;
            }

            var parts = Encoding.ASCII.GetString(received.Buffer).Split(' ');
            if (parts is ["AMBERTUNE-FIND", "1", var id] && id == _pc.Id)
            {
                var reply = Encoding.ASCII.GetBytes($"AMBERTUNE-HERE 1 {_pc.Id} {Port}");
                try
                {
                    await udp.SendAsync(reply, received.RemoteEndPoint, stop);
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }
    }
}
