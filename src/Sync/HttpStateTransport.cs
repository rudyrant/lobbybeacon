using System.Collections.Concurrent;
using System.Net;
using System.Text;
using LobbyBeacon.Core;

namespace LobbyBeacon.Sync;

public static class HttpPushClient
{
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    private static int _inFlight;

    public static void PushInBackground(string url, BeaconState state, string token, Action<string>? onError = null)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        // Avoid piling up concurrent HTTP tasks if the target is unreachable.
        if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                string json = BeaconStateJson.Serialize(state);
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                if (!string.IsNullOrEmpty(token))
                    req.Headers.TryAddWithoutValidation("X-Beacon-Token", token);

                using var resp = await Client.SendAsync(req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    onError?.Invoke($"HTTP push returned {(int)resp.StatusCode} {resp.ReasonPhrase}");
            }
            catch (Exception ex)
            {
                onError?.Invoke($"HTTP push failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _inFlight, 0);
            }
        });
    }
}

public sealed class EmbeddedHttpServer : IDisposable
{
    private const int MaxBodyBytes = 16 * 1024;

    private readonly ConcurrentQueue<BeaconState> _incoming = new();
    private readonly string _token;
    private readonly Action<string> _logInfo;
    private readonly Action<string> _logError;

    private HttpListener? _listener;
    private Thread? _thread;
    private volatile bool _running;

    public EmbeddedHttpServer(string token, Action<string> logInfo, Action<string> logError)
    {
        _token = token ?? "";
        _logInfo = logInfo;
        _logError = logError;
    }

    public bool IsListening { get; private set; }
    public int Port { get; private set; }

    public void Start(int port)
    {
        if (port <= 0 || port > 65535 || _running)
            return;

        Port = port;
        string[] prefixesToTry =
        {
            $"http://*:{port}/",
            $"http://127.0.0.1:{port}/"
        };

        foreach (string prefix in prefixesToTry)
        {
            try
            {
                var candidate = new HttpListener();
                candidate.Prefixes.Add(prefix);
                candidate.Start();
                _listener = candidate;
                _running = true;
                IsListening = true;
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

            HandleContext(ctx);
        }
    }

    private void HandleContext(HttpListenerContext ctx)
    {
        try
        {
            var req = ctx.Request;
            var resp = ctx.Response;

            if (!string.IsNullOrEmpty(_token))
            {
                string? provided = req.Headers["X-Beacon-Token"];
                if (!string.Equals(provided, _token, StringComparison.Ordinal))
                {
                    WriteResponse(resp, 401, "{\"error\":\"unauthorized\"}");
                    return;
                }
            }

            string path = req.Url?.AbsolutePath?.TrimEnd('/') ?? "";
            if (req.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                (path == "" || path.Equals("/health", StringComparison.OrdinalIgnoreCase)))
            {
                WriteResponse(resp, 200, "{\"ok\":true}");
                return;
            }

            if (!req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) ||
                !path.Equals("/update", StringComparison.OrdinalIgnoreCase))
            {
                WriteResponse(resp, 404, "{\"error\":\"not_found\"}");
                return;
            }

            if (req.ContentLength64 > MaxBodyBytes)
            {
                WriteResponse(resp, 413, "{\"error\":\"payload_too_large\"}");
                return;
            }

            string body = ReadBodyLimited(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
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
    }

    private static string ReadBodyLimited(Stream stream, Encoding encoding)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[2048];
        int total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > MaxBodyBytes)
                return string.Empty;
            ms.Write(buffer, 0, read);
        }
        return encoding.GetString(ms.ToArray());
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
