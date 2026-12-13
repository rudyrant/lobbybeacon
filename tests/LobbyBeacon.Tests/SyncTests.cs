using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LobbyBeacon.Core;
using LobbyBeacon.Sync;
using Xunit;

namespace LobbyBeacon.Tests;

public sealed class SyncTransportTests
{
    [Fact]
    public void FileStateTransport_AtomicWriteAndPollDetectsChanges()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lobbybeacon-test-{Guid.NewGuid():N}");
        string filePath = Path.Combine(tempDir, "state.json");
        try
        {
            var s1 = new BeaconState
            {
                RoomCode = "ABCDEF",
                Region = "North America",
                Status = BeaconStatus.InLobby,
                Players = 4,
                MaxPlayers = 15,
                Map = "Polus",
                ModName = "EHR",
                UpdatedUtc = new DateTimeOffset(2026, 12, 7, 17, 0, 0, TimeSpan.Zero),
                Seq = 1
            };

            Assert.True(FileStateTransport.TryWriteAtomic(filePath, s1, out string? err));
            Assert.Null(err);

            DateTime lastObserved = DateTime.MinValue;
            Assert.True(FileStateTransport.TryPollIfChanged(filePath, ref lastObserved, out var read1));
            Assert.NotNull(read1);
            Assert.Equal("ABCDEF", read1!.RoomCode);
            Assert.Equal(4, read1.Players);

            // Second poll without modification should return false
            Assert.False(FileStateTransport.TryPollIfChanged(filePath, ref lastObserved, out _));

            // Ensure timestamp advances even on coarse filesystems
            var s2 = s1 with { Players = 9, Status = BeaconStatus.InGame, Seq = 2, UpdatedUtc = s1.UpdatedUtc.AddSeconds(5) };
            Assert.True(FileStateTransport.TryWriteAtomic(filePath, s2, out err));
            File.SetLastWriteTimeUtc(filePath, lastObserved.AddSeconds(2));

            Assert.True(FileStateTransport.TryPollIfChanged(filePath, ref lastObserved, out var read2));
            Assert.NotNull(read2);
            Assert.Equal(BeaconStatus.InGame, read2!.Status);
            Assert.Equal(9, read2.Players);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task EmbeddedHttpServer_BindsLoopbackByDefaultAndHandlesEndpoints()
    {
        int port = GetFreeTcpPort();
        using var server = new EmbeddedHttpServer("", _ => { }, _ => { }, allowLan: false);
        server.Start(port);

        Assert.True(server.IsListening);
        Assert.True(server.IsLoopbackOnly);
        Assert.Equal($"http://127.0.0.1:{port}/", server.BoundPrefix);

        var ct = TestContext.Current.CancellationToken;
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };

        using var health = await client.GetAsync("/health", ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("{\"ok\":true}", await health.Content.ReadAsStringAsync(ct));

        using var status = await client.GetAsync("/status", ct);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.Equal("{\"ok\":true,\"state\":\"offline\"}", await status.Content.ReadAsStringAsync(ct));

        using var notFound = await client.GetAsync("/does-not-exist", ct);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        using var noConfigHandler = await client.PostAsync("/config", new StringContent("{}"), ct);
        Assert.Equal(HttpStatusCode.NotFound, noConfigHandler.StatusCode);

        using var badJson = await client.PostAsync("/update", new StringContent("{not valid json", Encoding.UTF8, "application/json"), ct);
        Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);

        string oversized = new string('A', 20 * 1024);
        using var tooLarge = await client.PostAsync("/update", new StringContent(oversized, Encoding.UTF8, "application/json"), ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);

        var state = new BeaconState
        {
            RoomCode = "XYZQRS",
            Region = "North America",
            Status = BeaconStatus.InLobby,
            Players = 7,
            MaxPlayers = 15,
            Map = "Skeld",
            ModName = "EHR",
            UpdatedUtc = DateTimeOffset.UtcNow,
            Seq = 42
        };
        string payload = BeaconStateJson.Serialize(state);
        using var ok = await client.PostAsync("/update", new StringContent(payload, Encoding.UTF8, "application/json"), ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        Assert.True(server.TryDequeue(out var received));
        Assert.NotNull(received);
        Assert.Equal("XYZQRS", received!.RoomCode);
        Assert.Equal(42, received.Seq);
    }

    [Fact]
    public async Task EmbeddedHttpServer_ConfigRoutesValidatesAndLimitsRequests()
    {
        int port = GetFreeTcpPort();
        var accepted = new System.Collections.Concurrent.ConcurrentQueue<BeaconConfigUpdateRequest>();
        using var server = new EmbeddedHttpServer("config-token", _ => { }, _ => { }, configHandler: body =>
        {
            if (!BeaconConfigUpdateRequest.TryParse(body, out var update, out string error))
                return (400, JsonSerializer.Serialize(new { ok = false, error }));

            accepted.Enqueue(update);
            return (200, JsonSerializer.Serialize(new { ok = true, accepted = update }));
        });
        server.Start(port);

        var ct = TestContext.Current.CancellationToken;
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
        using var denied = await client.PostAsync("/config", new StringContent("{}"), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        client.DefaultRequestHeaders.Add("X-Beacon-Token", "config-token");
        using var wrongMethod = await client.GetAsync("/config", ct);
        Assert.Equal(HttpStatusCode.NotFound, wrongMethod.StatusCode);

        using var invalid = await client.PostAsync("/config", new StringContent("""{"map":3}"""), ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var error = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(ct));
        Assert.False(error.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("map", error.RootElement.GetProperty("error").GetString());

        using var oversized = await client.PostAsync("/config", new StringContent(new string(' ', 16 * 1024 + 1)), ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        Assert.Empty(accepted);

        const string updateJson = """{"map":4,"tag":"beginner","anti_spam":false,"rehost":true}""";
        string bodyAtLimit = updateJson.PadRight(16 * 1024);
        using var ok = await client.PostAsync("/config/", new StringContent(bodyAtLimit, Encoding.UTF8, "application/json"), ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("application/json", ok.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await ok.Content.ReadAsStringAsync(ct));
        Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
        var changes = json.RootElement.GetProperty("accepted");
        Assert.Equal("Airship", changes.GetProperty("map").GetString());
        Assert.Equal("FirstTime", changes.GetProperty("tag").GetString());
        Assert.False(changes.GetProperty("anti_spam").GetBoolean());
        Assert.True(changes.GetProperty("rehost").GetBoolean());
        Assert.Single(accepted);
        Assert.False(server.TryDequeue(out _));
    }

    [Fact]
    public async Task EmbeddedHttpServer_StatusUsesLatestProviderValue()
    {
        const string offlineJson = "{\"ok\":true,\"mode\":\"Beacon\",\"state\":\"offline\"}";
        const string openJson = "{\"ok\":true,\"mode\":\"Beacon\",\"state\":\"open\",\"code\":\"ABCDEF\"}";
        string currentJson = offlineJson;
        int port = GetFreeTcpPort();
        using var server = new EmbeddedHttpServer("", _ => { }, _ => { }, statusJsonProvider: () => Volatile.Read(ref currentJson));
        server.Start(port);
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
        var ct = TestContext.Current.CancellationToken;

        using var offline = await client.GetAsync("/status", ct);
        Assert.Equal(HttpStatusCode.OK, offline.StatusCode);
        Assert.Equal("application/json", offline.Content.Headers.ContentType?.MediaType);
        Assert.Equal(offlineJson, await offline.Content.ReadAsStringAsync(ct));

        Volatile.Write(ref currentJson, openJson);
        Assert.Equal(openJson, await client.GetStringAsync("/status", ct));
        Assert.Equal("{\"ok\":true}", await client.GetStringAsync("/health", ct));
    }

    [Fact]
    public async Task EmbeddedHttpServer_EnforcesTokenAuthentication()
    {
        int port = GetFreeTcpPort();
        using var server = new EmbeddedHttpServer("secret-token-123", _ => { }, _ => { }, allowLan: false);
        server.Start(port);
        Assert.True(server.IsListening);

        var ct = TestContext.Current.CancellationToken;
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };

        using var missingToken = await client.GetAsync("/health", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, missingToken.StatusCode);

        using var missingStatusToken = await client.GetAsync("/status", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, missingStatusToken.StatusCode);

        using var wrongReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        wrongReq.Headers.TryAddWithoutValidation("X-Beacon-Token", "wrong-token");
        using var wrongToken = await client.SendAsync(wrongReq, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongToken.StatusCode);

        using var rightReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        rightReq.Headers.TryAddWithoutValidation("X-Beacon-Token", "secret-token-123");
        using var rightToken = await client.SendAsync(rightReq, ct);
        Assert.Equal(HttpStatusCode.OK, rightToken.StatusCode);

        using var statusReq = new HttpRequestMessage(HttpMethod.Get, "/status");
        statusReq.Headers.TryAddWithoutValidation("X-Beacon-Token", "secret-token-123");
        using var status = await client.SendAsync(statusReq, ct);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
    }

    [Fact]
    public async Task HttpPushQueue_CoalescesConcurrentUpdatesWithoutDroppingLatestState()
    {
        var firstRequestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRequestDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sentPayloads = new List<BeaconState>();
        int callCount = 0;

        var handler = new StubHttpMessageHandler(async req =>
        {
            string body = await req.Content!.ReadAsStringAsync();
            Assert.True(BeaconStateJson.TryDeserialize(body, out var parsed));
            int n = Interlocked.Increment(ref callCount);
            lock (sentPayloads)
                sentPayloads.Add(parsed!);

            if (n == 1)
            {
                firstRequestStarted.SetResult();
                await releaseFirstRequest.Task;
            }
            else if (n == 2)
            {
                secondRequestDone.SetResult();
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var httpClient = new HttpClient(handler);
        var queue = new HttpPushQueue(httpClient);
        var t0 = new DateTimeOffset(2026, 12, 7, 17, 0, 0, TimeSpan.Zero);

        var ct = TestContext.Current.CancellationToken;
        // 1st push starts immediately and blocks inside handler
        queue.Enqueue("http://127.0.0.1/update", new BeaconState { RoomCode = "AAAAAA", Status = BeaconStatus.InLobby, UpdatedUtc = t0, Seq = 1 }, "");
        await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // Enqueue rapid updates while 1st request is in flight: intermediate is superseded, final Closed MUST be delivered
        queue.Enqueue("http://127.0.0.1/update", new BeaconState { RoomCode = "AAAAAA", Status = BeaconStatus.InGame, UpdatedUtc = t0.AddSeconds(1), Seq = 2 }, "");
        queue.Enqueue("http://127.0.0.1/update", new BeaconState { RoomCode = "", Status = BeaconStatus.Closed, UpdatedUtc = t0.AddSeconds(2), Seq = 3 }, "");

        releaseFirstRequest.SetResult();
        await secondRequestDone.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        lock (sentPayloads)
        {
            Assert.Equal(2, sentPayloads.Count);
            Assert.Equal(1, sentPayloads[0].Seq);
            Assert.Equal(3, sentPayloads[1].Seq);
            Assert.Equal(BeaconStatus.Closed, sentPayloads[1].Status);
        }
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) =>
            _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request);
    }
}
