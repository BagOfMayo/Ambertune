using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Ambertune.Core.Discord;

namespace Ambertune.Core.Tests;

/// <summary>Discord's "Listening to": the messages sent to a fake Discord on its own pipe name.</summary>
public sealed class DiscordPresenceTests
{
    private static readonly NowListening Song = new("Summer Rain", "Luna Park", "Blue Hours", TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(3));

    // A fake Discord app: one pipe, frames of (op, length, JSON).
    private sealed class FakeDiscord : IAsyncDisposable
    {
        public readonly string Prefix;

        public FakeDiscord(string? prefix = null) => Prefix = prefix ?? $"ambertune-test-{Guid.NewGuid():N}-";
        private NamedPipeServerStream? _pipe;

        public async Task AcceptAsync(TimeSpan timeout)
        {
            _pipe = new NamedPipeServerStream(Prefix + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var cts = new CancellationTokenSource(timeout);
            await _pipe.WaitForConnectionAsync(cts.Token);
        }

        public async Task<(int Op, JsonNode? Body)> ReadAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            var header = new byte[8];
            await _pipe!.ReadExactlyAsync(header, cts.Token);
            var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4))];
            await _pipe.ReadExactlyAsync(body, cts.Token);
            return (BinaryPrimitives.ReadInt32LittleEndian(header), body.Length == 0 ? null : JsonNode.Parse(body));
        }

        public async Task WriteAsync(int op, JsonNode body)
        {
            var bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
            var frame = new byte[8 + bytes.Length];
            BinaryPrimitives.WriteInt32LittleEndian(frame, op);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), bytes.Length);
            bytes.CopyTo(frame, 8);
            await _pipe!.WriteAsync(frame);
            await _pipe.FlushAsync();
        }

        // Accepts Ambertune and answers its handshake; returns the handshake.
        public async Task<JsonNode> ConnectAsync()
        {
            await AcceptAsync(TimeSpan.FromSeconds(15));
            var (op, hello) = await ReadAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, op);
            await WriteAsync(1, new JsonObject { ["cmd"] = "DISPATCH", ["evt"] = "READY", ["data"] = new JsonObject { ["v"] = 1 } });
            return hello!;
        }

        public async ValueTask DisposeAsync()
        {
            if (_pipe is not null)
            {
                await _pipe.DisposeAsync();
            }
        }
    }

    [Fact]
    public void TheActivity_IsListening_WithTheSongArtistAlbumAndTimeBar()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
        var activity = DiscordPresence.Activity(Song, now, "logo");

        Assert.Equal(2, (int)activity["type"]!);
        Assert.Equal("Summer Rain", (string)activity["details"]!);
        Assert.Equal("Luna Park", (string)activity["state"]!);
        Assert.Equal("logo", (string)activity["assets"]!["large_image"]!);
        Assert.Equal("Blue Hours", (string)activity["assets"]!["large_text"]!);
        Assert.Equal(2, (int)activity["status_display_type"]!);
        Assert.Equal(1_800_000_000_000 - 30_000, (long)activity["timestamps"]!["start"]!); // started 30 s ago
        Assert.Equal(1_800_000_000_000 + 150_000, (long)activity["timestamps"]!["end"]!); // 2:30 left
        Assert.Null(DiscordPresence.Activity(Song, now, "logo", withDisplayType: false)["status_display_type"]);
    }

    [Fact]
    public void ShortAndLongTexts_FitDiscordsLimits()
    {
        var activity = DiscordPresence.Activity(new NowListening("X", new string('a', 300), null, TimeSpan.Zero, TimeSpan.Zero), DateTimeOffset.UtcNow, "logo");

        Assert.Equal(2, ((string)activity["details"]!).Length);
        Assert.Equal(128, ((string)activity["state"]!).Length);
        Assert.Null(activity["timestamps"]); // no length known: no time bar
    }

    [Fact]
    public async Task ItShakesHands_ThenSendsTheSong_AnswersPings_AndClearsIt()
    {
        await using var discord = new FakeDiscord();
        using var presence = new DiscordPresence("123456", discord.Prefix);
        presence.Show(Song);

        var hello = await discord.ConnectAsync();
        Assert.Equal("123456", (string)hello["client_id"]!);
        Assert.Equal(1, (int)hello["v"]!);

        var (op, set) = await discord.ReadAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, op);
        Assert.Equal("SET_ACTIVITY", (string)set!["cmd"]!);
        Assert.Equal(Environment.ProcessId, (int)set["args"]!["pid"]!);
        Assert.Equal("Summer Rain", (string)set["args"]!["activity"]!["details"]!);
        Assert.True(presence.IsConnected);

        await discord.WriteAsync(3, new JsonObject { ["n"] = 7 });
        var (pong, body) = await discord.ReadAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(4, pong);
        Assert.Equal(7, (int)body!["n"]!);

        presence.Show(null); // paused: nothing shows (after the spacing Discord asks for)
        var (_, cleared) = await discord.ReadAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("SET_ACTIVITY", (string)cleared!["cmd"]!);
        Assert.Null(cleared["args"]!["activity"]);
    }

    [Fact]
    public async Task UpdatesComingFast_AreSpacedOut_AndOnlyTheLatestIsSent()
    {
        await using var discord = new FakeDiscord();
        using var presence = new DiscordPresence("1", discord.Prefix);
        presence.Show(Song);
        await discord.ConnectAsync();
        await discord.ReadAsync(TimeSpan.FromSeconds(5));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        presence.Show(Song with { Title = "Two" });
        presence.Show(Song with { Title = "Three" });
        presence.Show(Song with { Title = "Four" });
        var (_, next) = await discord.ReadAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Four", (string)next!["args"]!["activity"]!["details"]!);
        Assert.InRange(clock.Elapsed.TotalSeconds, 3.5, 6); // 4.5 s after the last one
    }

    [Fact]
    public async Task AnOlderDiscord_ThatRefusesTheDisplayType_GetsThePlainActivity()
    {
        await using var discord = new FakeDiscord();
        using var presence = new DiscordPresence("1", discord.Prefix);
        presence.Show(Song);
        await discord.ConnectAsync();
        var (_, first) = await discord.ReadAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(first!["args"]!["activity"]!["status_display_type"]);

        await discord.WriteAsync(1, new JsonObject { ["evt"] = "ERROR", ["data"] = new JsonObject { ["code"] = 4000, ["message"] = "child \"activity\" fails" } });
        var (_, again) = await discord.ReadAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Summer Rain", (string)again!["args"]!["activity"]!["details"]!);
        Assert.Null(again["args"]!["activity"]!["status_display_type"]);
    }

    [Fact]
    public async Task WithoutDiscord_NothingFails_AndADiscordStartedLater_IsFoundWithTheNextSong()
    {
        await using var discord = new FakeDiscord();
        using var presence = new DiscordPresence("1", discord.Prefix);
        presence.Show(Song); // nobody listening
        await Task.Delay(1500);
        Assert.False(presence.IsConnected);

        var accept = discord.ConnectAsync(); // Discord starts
        presence.Show(Song with { Title = "Next" });
        await accept;
        var (_, set) = await discord.ReadAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Next", (string)set!["args"]!["activity"]!["details"]!);
    }

    [Fact]
    public async Task WhenDiscordCloses_ItConnectsAgain_AndSendsTheSongAgain()
    {
        var discord = new FakeDiscord();
        using var presence = new DiscordPresence("1", discord.Prefix);
        presence.Show(Song);
        await discord.ConnectAsync();
        await discord.ReadAsync(TimeSpan.FromSeconds(5));
        await discord.DisposeAsync(); // Discord quit

        await using var restarted = new FakeDiscord(discord.Prefix);
        await restarted.ConnectAsync();
        var (_, set) = await restarted.ReadAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Summer Rain", (string)set!["args"]!["activity"]!["details"]!);
    }
}
