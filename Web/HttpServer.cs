using System.Net;
using System.Net.WebSockets;
using OpenKogama.P2p;
using OpenKogama.Photon;

namespace OpenKogama.Web;

public sealed class HttpServer(string prefix, WebApi api)
{
    const long MaxRemoteBody = 16 * 1024 * 1024;
    const int MaxRequests = 256;
    const int MaxPerClient = 16;
    const int MaxSockets = 1024;
    static readonly TimeSpan BodyTime = TimeSpan.FromMinutes(1);
    static readonly TimeSpan SendTime = TimeSpan.FromMinutes(5);

    readonly HttpListener _listener = new() { Prefixes = { prefix } };
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly Dictionary<string, int> _clients = [];
    int _requests;
    int _sockets;

    public PhotonServer? Players { get; init; }

    public Feed.FeedServer? Feed { get; init; }

    public void Start() => _listener.Start();

    public void Run()
    {
        if (!_listener.IsListening) _listener.Start();

        while (true)
        {
            HttpListenerContext context = _listener.GetContext();
            if (Interlocked.Increment(ref _requests) > MaxRequests)
            {
                Interlocked.Decrement(ref _requests);
                context.Response.Abort();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleAsync(context);
                }
                finally
                {
                    Interlocked.Decrement(ref _requests);
                }
            });
        }
    }

    async Task HandleAsync(HttpListenerContext context)
    {
        string path = context.Request.Url?.AbsolutePath ?? "/";
        try
        {
            if (path == GameSocket.Path && context.Request.IsWebSocketRequest) Play(context);
            else await ServeAsync(path, context);
        }
        catch (Exception error)
        {
            try
            {
                Console.WriteLine($"http: {path}: {error.Message}");
                context.Response.StatusCode = 500;
                context.Response.Close();
            }
            catch (Exception)
            {
            }
        }
    }

    void Play(HttpListenerContext context)
    {
        IPAddress remote = Game.Access.Plain(context.Request.RemoteEndPoint.Address);
        bool tunneled = Tunnel.Carries(remote);
        IPAddress? forwarded = Forwarded(context.Request, remote, tunneled);
        bool unknown = forwarded is null && IPAddress.IsLoopback(remote) && api.ServerInfo.Shared;
        if (Players is null || tunneled || unknown || !api.Ready.IsCompleted)
        {
            context.Response.StatusCode = 503;
            context.Response.Close();
            return;
        }
        string client = "game " + (forwarded ?? remote);
        if (!Enter(client))
        {
            context.Response.Abort();
            return;
        }
        if (Interlocked.Increment(ref _sockets) > MaxSockets)
        {
            Interlocked.Decrement(ref _sockets);
            Leave(client);
            context.Response.Abort();
            return;
        }
        var from = new IPEndPoint(forwarded ?? remote, context.Request.RemoteEndPoint.Port);
        _ = Task.Run(async () =>
        {
            try
            {
                await GameSocket.ServeAsync(context, Players, from);
            }
            catch (Exception error)
            {
                Console.WriteLine($"http: {GameSocket.Path}: {error.Message}");
            }
            finally
            {
                Interlocked.Decrement(ref _sockets);
                Leave(client);
            }
        });
    }

    async Task ServeAsync(string path, HttpListenerContext context)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;
        response.AddHeader("Access-Control-Allow-Origin", "*");
        if (request.HttpMethod == "OPTIONS")
        {
            response.AddHeader("Access-Control-Allow-Headers", request.Headers["Access-Control-Request-Headers"] ?? "*");
            response.AddHeader("Access-Control-Allow-Methods", "GET, POST, PUT, DELETE, OPTIONS");
            response.StatusCode = 204;
            response.Close();
            return;
        }

        IPAddress remote = Game.Access.Plain(request.RemoteEndPoint.Address);
        bool tunneled = Tunnel.Carries(remote);
        IPAddress? forwarded = Forwarded(request, remote, tunneled);
        string? via = tunneled ? Tunnel.Via(request.Headers["Host"]) : null;
        if (tunneled && via is null)
        {
            response.StatusCode = 400;
            response.Close();
            return;
        }

        bool local = IPAddress.IsLoopback(remote) && !tunneled && forwarded is null;
        string client = via ?? (forwarded ?? remote).ToString();
        if (!local && !Enter(client))
        {
            response.Abort();
            return;
        }
        try
        {
            using var body = new MemoryStream();
            if (request.HasEntityBody && !await ReadAsync(request.InputStream, body, local ? long.MaxValue : MaxRemoteBody, response))
            {
                response.StatusCode = 413;
                response.Close();
                return;
            }
            ApiRequest call = new(request.HttpMethod, path, request.QueryString, request.ContentType, body.ToArray(),
                local, via, request.Headers["Content-Encoding"], forwarded ?? (tunneled ? null : remote),
                request.Headers["Origin"] ?? (request.Headers["Sec-Fetch-Site"] is "cross-site" or "same-site" ? "null" : null));
            if (Feed is not null && request.IsWebSocketRequest && path.TrimEnd('/') == "/play")
            {
                if (call.Origin is not null)
                {
                    response.StatusCode = 403;
                    response.Close();
                    return;
                }
                HttpListenerWebSocketContext accepted = await context.AcceptWebSocketAsync(null);
                _ = Feed.ServeAsync(accepted.WebSocket, call, new IPEndPoint(forwarded ?? remote, request.RemoteEndPoint.Port), client);
                return;
            }
            ApiResponse result;
            await _gate.WaitAsync();
            try
            {
                if (api.Stream(call) is { } download)
                {
                    _ = Downloads.Send(request, response, download);
                    return;
                }
                if (api.Waiting(call) is Task<ApiResponse> waiting)
                {
                    _ = AnswerLaterAsync(request, response, waiting);
                    return;
                }
                result = api.Route(call);
            }
            finally
            {
                _gate.Release();
            }
            await SendAsync(request, response, result);
        }
        finally
        {
            if (!local) Leave(client);
        }
    }

    bool Enter(string client)
    {
        lock (_clients)
        {
            _clients.TryGetValue(client, out int count);
            if (count >= MaxPerClient) return false;
            _clients[client] = count + 1;
            return true;
        }
    }

    void Leave(string client)
    {
        lock (_clients)
        {
            if (_clients[client] <= 1) _clients.Remove(client);
            else _clients[client]--;
        }
    }

    static async Task<bool> ReadAsync(Stream input, MemoryStream body, long limit, HttpListenerResponse response)
    {
        using var deadline = new CancellationTokenSource(BodyTime);
        using CancellationTokenRegistration abort = deadline.Token.Register(response.Abort);
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            if (body.Length + read > limit) return false;
            body.Write(buffer, 0, read);
        }
        return true;
    }

    static async Task AnswerLaterAsync(HttpListenerRequest request, HttpListenerResponse response, Task<ApiResponse> waiting)
    {
        try
        {
            ApiResponse result;
            try
            {
                result = await waiting;
            }
            catch (Exception)
            {
                result = new ApiResponse(500, null, []);
            }
            await SendAsync(request, response, result);
        }
        catch (Exception)
        {
        }
    }

    static async Task SendAsync(HttpListenerRequest request, HttpListenerResponse response, ApiResponse result)
    {
        if (Handlers.OperationRouter.Trace) Console.WriteLine($"http {request.HttpMethod} {request.Url?.PathAndQuery} {result.Status} {result.Body.Length}");
        response.StatusCode = result.Status;
        if (result.Location is not null) response.RedirectLocation = result.Location;
        if (result.ContentType is not null) response.ContentType = result.ContentType;
        response.ContentLength64 = result.Body.Length;
        using var deadline = new CancellationTokenSource(SendTime);
        using CancellationTokenRegistration abort = deadline.Token.Register(response.Abort);
        await response.OutputStream.WriteAsync(result.Body);
        response.Close();
    }

    IPAddress? Forwarded(HttpListenerRequest request, IPAddress remote, bool tunneled)
    {
        bool proxy = !tunneled && (IPAddress.IsLoopback(remote) || remote.ToString() == api.ServerInfo.ListenHost);
        string? client = request.Headers["X-Forwarded-For"]?.Split(',')[^1].Trim();
        return proxy && IPAddress.TryParse(client, out IPAddress? address) ? Game.Access.Plain(address) : null;
    }
}
