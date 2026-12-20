using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ambertune.Core.Discord;

/// <summary>What Discord shows: the song, its artist and album, and where in it playback is (for the time bar).</summary>
public sealed record NowListening(string Title, string Artist, string? Album, TimeSpan Position, TimeSpan Duration);

/// <summary>
/// "Listening to Ambertune" on Discord: talks to the Discord desktop app on this PC through its local pipe
/// (\\.\pipe\discord-ipc-0 to 9), as Discord's Rich Presence does. Nothing goes over the internet from Ambertune, and
/// nothing happens if Discord isn't running (it's tried again every so often). Updates are spaced out: Discord takes
/// at most 5 in 20 seconds.
/// </summary>
public sealed class DiscordPresence : IDisposable
{
    private const int Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4;
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(4.5);
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(20);

    private readonly string _clientId;
    private readonly string _pipePrefix;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private NowListening? _wanted; // what should show (null: nothing)
    private bool _changed;
    private bool _plainActivity; // this Discord didn't take status_display_type: sent without it

    /// <param name="clientId">The Discord application's id (Developer Portal): its name shows as "Listening to …".</param>
    /// <param name="pipePrefix">The pipe names before their number (tests use their own).</param>
    public DiscordPresence(string clientId, string pipePrefix = "discord-ipc-")
    {
        _clientId = clientId;
        _pipePrefix = pipePrefix;
    }

    /// <summary>Connected to Discord right now.</summary>
    public bool IsConnected { get; private set; }

    /// <summary>Raised (on a background thread) when <see cref="IsConnected"/> changes.</summary>
    public event EventHandler? ConnectionChanged;

    /// <summary>The image key uploaded under Rich Presence › Art Assets (the logo).</summary>
    public string LargeImage { get; init; } = "logo";

    /// <summary>Shows a song (null: clears it). Starts the connection the first time.</summary>
    public void Show(NowListening? song)
    {
        lock (_gate)
        {
            if (song == _wanted)
            {
                return;
            }

            _wanted = song;
            _changed = true;
            _loop ??= Task.Run(RunAsync);
        }

        _wake.Release();
    }

    /// <summary>The activity sent for a song (Discord's SET_ACTIVITY "activity").</summary>
    public static JsonObject Activity(NowListening song, DateTimeOffset now, string largeImage, bool withDisplayType = true)
    {
        var activity = new JsonObject
        {
            ["type"] = 2, // Listening
            ["details"] = Clip(song.Title, 128),
            ["state"] = Clip(song.Artist, 128),
            ["assets"] = new JsonObject
            {
                ["large_image"] = largeImage,
                ["large_text"] = Clip(string.IsNullOrWhiteSpace(song.Album) ? song.Title : song.Album, 128),
            },
        };
        if (withDisplayType)
        {
            activity["status_display_type"] = 2; // the member list says "Listening to <song>"
        }

        if (song.Duration > TimeSpan.Zero)
        {
            var start = now - song.Position;
            activity["timestamps"] = new JsonObject
            {
                ["start"] = start.ToUnixTimeMilliseconds(),
                ["end"] = (start + song.Duration).ToUnixTimeMilliseconds(),
            };
        }

        return activity;
    }

    // Discord wants 2 to 128 characters.
    private static string Clip(string text, int max)
    {
        text = text.Trim();
        if (text.Length < 2)
        {
            text = text.PadRight(2, '⠀'); // (a blank braille character: one-letter titles)
        }

        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    private async Task RunAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeClientStream? pipe = null;
            try
            {
                if (Wanted() is null && !_changed)
                {
                    await _wake.WaitAsync(token);
                    continue;
                }

                pipe = await ConnectAsync(token);
                if (pipe is null)
                {
                    await WaitAsync(Retry, token); // Discord isn't running
                    continue;
                }

                await HandshakeAsync(pipe, token);
                Log.Info("Connected to Discord.");
                SetConnected(true);
                lock (_gate)
                {
                    _changed = true; // whatever should show is sent on (re)connecting
                }

                await ServeAsync(pipe, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ObjectDisposedException or TimeoutException)
            {
                Log.Info($"Discord connection ended: {ex.Message}");
            }
            finally
            {
                if (pipe is not null)
                {
                    await pipe.DisposeAsync();
                    SetConnected(false);
                }
            }

            await WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
        }
    }

    private async Task WaitAsync(TimeSpan time, CancellationToken token)
    {
        try
        {
            // A new song wakes it early (so a Discord started meanwhile is found when there's something to show).
            await _wake.WaitAsync(time, token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private NowListening? Wanted()
    {
        lock (_gate)
        {
            return _wanted;
        }
    }

    private async Task<NamedPipeClientStream?> ConnectAsync(CancellationToken token)
    {
        for (var i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", _pipePrefix + i, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(200, token);
                return pipe;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                await pipe.DisposeAsync();
            }
        }

        return null;
    }

    private async Task HandshakeAsync(Stream pipe, CancellationToken token)
    {
        await WriteAsync(pipe, Handshake, new JsonObject { ["v"] = 1, ["client_id"] = _clientId }, token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var (op, reply) = await ReadAsync(pipe, timeout.Token);
        if (op != Frame || reply?["evt"]?.GetValue<string>() != "READY")
        {
            var why = (reply?["message"] ?? reply?["data"]?["message"])?.ToString();
            throw new InvalidDataException($"Discord said no: {why}");
        }
    }

    // Connected: sends what should show whenever it changes (spaced out), and answers Discord's pings.
    private async Task ServeAsync(Stream pipe, CancellationToken token)
    {
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(token);
        var read = ReadAsync(pipe, reading.Token);
        var lastSent = DateTime.MinValue;
        var nonce = 0;
        Task? wake = null; // kept until it's woken (a new wait each round would leave one behind to swallow the next wake-up)
        try
        {
            while (true)
            {
                NowListening? song;
                bool send;
                lock (_gate)
                {
                    song = _wanted;
                    send = _changed;
                }

                if (send)
                {
                    var wait = lastSent + Spacing - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero)
                    {
                        var woke = await Task.WhenAny(read, Task.Delay(wait, token));
                        if (woke != read)
                        {
                            continue;
                        }
                    }
                    else
                    {
                        lock (_gate)
                        {
                            _changed = false;
                        }

                        var args = new JsonObject { ["pid"] = Environment.ProcessId };
                        if (song is not null)
                        {
                            args["activity"] = Activity(song, DateTimeOffset.UtcNow, LargeImage, !_plainActivity);
                        }

                        await WriteAsync(pipe, Frame, new JsonObject { ["cmd"] = "SET_ACTIVITY", ["args"] = args, ["nonce"] = (++nonce).ToString() }, token);
                        Log.Info(song is null ? "Discord: cleared." : $"Discord: listening to '{song.Title}'.");
                        lastSent = DateTime.UtcNow;
                        continue;
                    }
                }
                else
                {
                    wake ??= _wake.WaitAsync(reading.Token); // (cancelled when the connection ends)
                    if (await Task.WhenAny(read, wake) == wake)
                    {
                        wake = null;
                        continue;
                    }
                }

                var (op, message) = await read;
                switch (op)
                {
                    case Ping:
                        await WriteAsync(pipe, Pong, message ?? new JsonObject(), token);
                        break;
                    case Close:
                        return;
                    case Frame when IsError(message) && _plainActivity:
                        Log.Warn($"Discord didn't take the activity: {message?.ToJsonString()}");
                        break;
                    case Frame when (IsError(message) && !_plainActivity):
                        // An older Discord that doesn't know status_display_type: the activity again, without it.
                        var why = message?["data"]?["message"]?.ToString();
                        Log.Info($"Discord: {why}; sending the plain activity.");
                        _plainActivity = true;
                        lock (_gate)
                        {
                            _changed = true;
                        }

                        break;
                }

                read = ReadAsync(pipe, reading.Token);
            }
        }
        finally
        {
            reading.Cancel();
            try
            {
                await read;
            }
            catch (Exception)
            {
                // (the read was stopped)
            }
        }
    }

    private static bool IsError(JsonNode? message) => message?["evt"]?.GetValue<string>() == "ERROR";

    private static async Task WriteAsync(Stream pipe, int op, JsonNode message, CancellationToken token)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        await pipe.WriteAsync(frame, token);
        await pipe.FlushAsync(token);
    }

    private static async Task<(int Op, JsonNode? Message)> ReadAsync(Stream pipe, CancellationToken token)
    {
        var header = new byte[8];
        await pipe.ReadExactlyAsync(header, token);
        var op = BinaryPrimitives.ReadInt32LittleEndian(header);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length is < 0 or > 1 << 20)
        {
            throw new InvalidDataException("Discord sent a frame of a strange size.");
        }

        var body = new byte[length];
        await pipe.ReadExactlyAsync(body, token);
        return (op, length == 0 ? null : JsonNode.Parse(body));
    }

    private void SetConnected(bool connected)
    {
        if (IsConnected != connected)
        {
            IsConnected = connected;
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _stop.Dispose();
    }
}
