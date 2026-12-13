using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using LobbyBeacon.Core;

namespace LobbyBeacon.Sync;

public sealed class HttpPushQueue
{
    private readonly record struct PushJob(string Url, BeaconState State, string Token, Action<string>? OnError);

    private readonly HttpClient _client;
    private readonly object _syncRoot = new();
    private PushJob? _pending;
    private bool _workerActive;

    public HttpPushQueue(HttpClient? client = null)
    {
        _client = client ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(3)
        };
    }

    public void Enqueue(string url, BeaconState state, string token, Action<string>? onError = null)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        bool startWorker = false;
        lock (_syncRoot)
        {
            // Coalesce concurrent updates so the newest state (e.g., InGame or Closed) is never dropped.
            _pending = new PushJob(url, state, token ?? "", onError);
            if (!_workerActive)
            {
                _workerActive = true;
                startWorker = true;
            }
        }

        if (startWorker)
            _ = Task.Run(DrainLoopAsync);
    }

    private async Task DrainLoopAsync()
    {
        while (true)
        {
            PushJob job;
            lock (_syncRoot)
            {
                if (_pending is null)
                {
                    _workerActive = false;
                    return;
                }
                job = _pending.Value;
                _pending = null;
            }

            try
            {
                string json = BeaconStateJson.Serialize(job.State);
                using var req = new HttpRequestMessage(HttpMethod.Post, job.Url);
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                if (!string.IsNullOrEmpty(job.Token))
                    req.Headers.TryAddWithoutValidation("X-Beacon-Token", job.Token);

                using var resp = await _client.SendAsync(req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    job.OnError?.Invoke($"HTTP push returned {(int)resp.StatusCode} {resp.ReasonPhrase}");
            }
            catch (Exception ex)
            {
                job.OnError?.Invoke($"HTTP push failed: {ex.Message}");
            }
        }
    }
}

public static class HttpPushClient
{
    private static readonly HttpPushQueue DefaultQueue = new();

    public static void PushInBackground(string url, BeaconState state, string token, Action<string>? onError = null) =>
        DefaultQueue.Enqueue(url, state, token, onError);
}

public sealed class EmbeddedHttpServer : IDisposable
{
    private const int MaxBodyBytes = 16 * 1024;
    private const int MaxConcurrentRequests = 8;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(3);

    private readonly ConcurrentQueue<BeaconState> _incoming = new();
    private readonly SemaphoreSlim _requestSlots = new(MaxConcurrentRequests, MaxConcurrentRequests);
    private readonly string _token;
    private readonly bool _allowLan;
    private readonly Action<string> _logInfo;
    private readonly Action<string> _logError;
    private readonly Func<string>? _statusJsonProvider;
    private readonly Func<string, (int StatusCode, string Json)>? _configHandler;

    private HttpListener? _listener;
    private Thread? _thread;
    private volatile bool _running;

    public EmbeddedHttpServer(
        string token,
        Action<string> logInfo,
        Action<string> logError,
        bool allowLan = false,
        Func<string>? statusJsonProvider = null,
        Func<string, (int StatusCode, string Json)>? configHandler = null)
    {
        _token = token ?? "";
        _allowLan = allowLan;
        _logInfo = logInfo;
        _logError = logError;
        _statusJsonProvider = statusJsonProvider;
        _configHandler = configHandler;
    }

    public bool IsListening { get; private set; }
    public int Port { get; private set; }
    public string BoundPrefix { get; private set; } = "";
    public bool IsLoopbackOnly { get; private set; } = true;

    public void Start(int port)
    {
        if (port <= 0 || port > 65535 || _running)
            return;

        Port = port;
        bool tryWildcard = _allowLan || !string.IsNullOrEmpty(_token);
        string[] prefixesToTry = tryWildcard
            ? new[] { $"http://*:{port}/", $"http://127.0.0.1:{port}/" }
            : new[] { $"http://127.0.0.1:{port}/" };

        foreach (string prefix in prefixesToTry)
        {
            HttpListener? candidate = null;
            try
            {
                candidate = new HttpListener();
                candidate.Prefixes.Add(prefix);
                candidate.Start();
                _listener = candidate;
                _running = true;
                IsListening = true;
                BoundPrefix = prefix;
                IsLoopbackOnly = prefix.Contains("127.0.0.1", StringComparison.Ordinal);
                _thread = new Thread(ListenLoop)
                {
                    Name = "LobbyBeacon-HttpListener",
                    IsBackground = true
                };
                _thread.Start();
                _logInfo($"HTTP listener started on {prefix}");
                return;
            }
            catch (Exception ex)
            {
                try
                {
                    candidate?.Close();
                }
                catch
                {
                    // Ignore cleanup error for failed prefix candidate.
                }
                _logError($"HTTP listener failed to bind {prefix}: {ex.Message}");
            }
        }
    }

    public bool TryDequeue(out BeaconState? state) => _incoming.TryDequeue(out state);

    private void ListenLoop()
    {
        while (_running && _listener is { IsListening: true })
        {
            HttpListenerContext ctx;
            try
            {
                ctx = _listener.GetContext();
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (_running)
                    _logError($"HTTP listener accept error: {ex.Message}");
                continue;
            }

            if (!_requestSlots.Wait(0))
            {
                try
                {
                    WriteResponse(ctx.Response, 503, "{\"error\":\"busy\"}");
                }
                catch
                {
                    // Ignore response failure.
                }
                continue;
            }

            _ = Task.Run(() => HandleContextAsync(ctx));
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx)
    {
        try
        {
            var req = ctx.Request;
            var resp = ctx.Response;

            if (!string.IsNullOrEmpty(_token))
            {
                string? provided = req.Headers["X-Beacon-Token"];
                if (!TokensMatch(provided, _token))
                {
                    WriteResponse(resp, 401, "{\"error\":\"unauthorized\"}");
                    return;
                }
            }

            string path = req.Url?.AbsolutePath?.TrimEnd('/') ?? "";
            if (req.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                if (path == "" || path.Equals("/health", StringComparison.OrdinalIgnoreCase))
                {
                    WriteResponse(resp, 200, "{\"ok\":true}");
                    return;
                }

                if (path.Equals("/status", StringComparison.OrdinalIgnoreCase))
                {
                    WriteResponse(resp, 200, _statusJsonProvider?.Invoke() ?? "{\"ok\":true,\"state\":\"offline\"}");
                    return;
                }
            }

            bool isConfig = path.Equals("/config", StringComparison.OrdinalIgnoreCase);
            bool isUpdate = path.Equals("/update", StringComparison.OrdinalIgnoreCase);
            if (!req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) ||
                (!isUpdate && (!isConfig || _configHandler is null)))
            {
                WriteResponse(resp, 404, "{\"error\":\"not_found\"}");
                return;
            }

            if (req.ContentLength64 > MaxBodyBytes)
            {
                WriteResponse(resp, 413, "{\"error\":\"payload_too_large\"}");
                return;
            }

            var (body, tooLarge, timedOut) = await ReadBodyLimitedAsync(req.InputStream, req.ContentEncoding ?? Encoding.UTF8).ConfigureAwait(false);
            if (timedOut)
            {
                WriteResponse(resp, 408, "{\"error\":\"request_timeout\"}");
                return;
            }
            if (tooLarge)
            {
                WriteResponse(resp, 413, "{\"error\":\"payload_too_large\"}");
                return;
            }

            if (isConfig)
            {
                var (statusCode, json) = _configHandler!(body);
                WriteResponse(resp, statusCode, json);
                return;
            }

            if (!BeaconStateJson.TryDeserialize(body, out var state) || state is null)
            {
                WriteResponse(resp, 400, "{\"error\":\"invalid_json\"}");
                return;
            }

            _incoming.Enqueue(state);
            WriteResponse(resp, 200, "{\"ok\":true}");
        }
        catch (Exception ex)
        {
            _logError($"HTTP request error: {ex.Message}");
            try
            {
                WriteResponse(ctx.Response, 500, "{\"error\":\"internal_error\"}");
            }
            catch
            {
                // Ignore response failure.
            }
        }
        finally
        {
            _requestSlots.Release();
        }
    }

    private static bool TokensMatch(string? provided, string expected)
    {
        if (string.IsNullOrEmpty(provided))
            return false;

        byte[] a = Encoding.UTF8.GetBytes(provided);
        byte[] b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static async Task<(string Body, bool TooLarge, bool TimedOut)> ReadBodyLimitedAsync(Stream stream, Encoding encoding)
    {
        using var cts = new CancellationTokenSource(ReadTimeout);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[2048];
        int total = 0;

        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > MaxBodyBytes)
                    return (string.Empty, true, false);
                ms.Write(buffer, 0, read);
            }
            return (encoding.GetString(ms.ToArray()), false, false);
        }
        catch (OperationCanceledException)
        {
            return (string.Empty, false, true);
        }
    }

    private static void WriteResponse(HttpListenerResponse resp, int statusCode, string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        resp.StatusCode = statusCode;
        resp.ContentType = "application/json; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        resp.OutputStream.Write(bytes, 0, bytes.Length);
        resp.Close();
    }

    public void Stop()
    {
        _running = false;
        IsListening = false;
        try
        {
            _listener?.Stop();
            _listener?.Close();
        }
        catch
        {
            // Ignore shutdown exceptions.
        }
        _listener = null;
    }

    public void Dispose() => Stop();
}
