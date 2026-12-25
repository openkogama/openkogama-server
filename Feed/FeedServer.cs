using System.Collections.Specialized;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKogama.Hosting;
using OpenKogama.Photon;
using OpenKogama.Web;

namespace OpenKogama.Feed;

public sealed class FeedServer(PhotonServer server, SessionHost host, WebApi api)
{
    public const int Protocol = 1;
    public const string Client = "feed";
    const string Patches = "world-switch,teleport";
    const int MaxMessage = 1 << 20;
    const int MaxPlayers = 256;
    const int MaxPerClient = 8;
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(30);
    static readonly TimeSpan Farewell = TimeSpan.FromSeconds(2);
    static readonly TimeSpan KeepAliveEvery = TimeSpan.FromSeconds(5);
    static readonly byte[] KeepAlive = [0xF3, 6, 1, 0, 0];

    readonly Dictionary<string, int> _clients = [];

    public async Task ServeAsync(WebSocket socket, ApiRequest call, IPEndPoint from, string client)
    {
        var outbox = new FeedOutbox(socket);
        Task pump = outbox.PumpAsync();
        bool entered = Enter(client);
        using var leaving = new CancellationTokenSource();
        try
        {
            if (entered) await PlayAsync(socket, outbox, call, from, leaving);
            else Refuse(outbox, "This server has no room for more players");
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
        catch (Exception error)
        {
            Console.WriteLine($"feed {from}: {error.Message}");
            Refuse(outbox, "This server did not understand the client");
        }
        finally
        {
            outbox.Complete();
            await Task.WhenAny(pump, Task.Delay(Farewell));
            socket.Dispose();
            if (entered) Leave(client);
        }
    }

    async Task PlayAsync(WebSocket socket, FeedOutbox outbox, ApiRequest call, IPEndPoint from, CancellationTokenSource leaving)
    {
        using var silent = CancellationTokenSource.CreateLinkedTokenSource(leaving.Token);
        silent.CancelAfter(Silence);
        if (await ReceiveAsync(socket, silent.Token) is not { } hello) return;
        if (hello.Byte() != (byte)FeedAction.Hello || hello.Count() != Protocol)
        {
            Refuse(outbox, $"This server speaks version {Protocol} of the feed");
            return;
        }

        await api.Ready;
        ApiResponse answer = api.Route(call with { Path = "/session", Query = Asked(call.Query) });
        if (JsonNode.Parse(answer.Body) is not JsonObject session || answer.Status != (int)HttpStatusCode.OK)
        {
            Refuse(outbox, JsonNode.Parse(answer.Body)?["error"]?.GetValue<string>() ?? "This server refused the player");
            return;
        }

        for (Task<FeedReader?> next = ReceiveAsync(socket, silent.Token); ;)
        {
            silent.CancelAfter(Timeout.InfiniteTimeSpan);
            PhotonPeer peer = server.Accept(from, _ => { }, () =>
            {
                Refuse(outbox, "The server closed the connection");
                outbox.Complete();
                leaving.CancelAfter(Farewell);
            }, PhotonTransport.Tcp);
            using var alive = new Timer(_ => server.Receive(peer, KeepAlive), null, TimeSpan.Zero, KeepAliveEvery);
            var link = new FeedLink(host, peer, outbox.Send);
            string token = session["token"]!.GetValue<string>();
            try
            {
                if (!link.Join(token, session["planetID"]!.GetValue<int>(), Math.Min(session["gameMode"]!.GetValue<int>(), (int)GameMode.Play)))
                {
                    Refuse(outbox, "This world cannot be opened");
                    return;
                }
                silent.CancelAfter(Silence);
                while (await Task.WhenAny(next, link.Moving) == next)
                {
                    if (await next is not { } message || !peer.Connected) return;
                    silent.CancelAfter(Silence);
                    link.Handle(message);
                    next = ReceiveAsync(socket, silent.Token);
                }
            }
            finally
            {
                link.Close();
                server.Close(peer);
                host.Disconnect(peer);
            }
            if (JsonNode.Parse(api.Route(call with { Path = "/session/reauth", Query = new() { ["token"] = token } }).Body) is not JsonObject moved) return;
            session = moved;
        }
    }

    static NameValueCollection Asked(NameValueCollection query) => new()
    {
        ["client"] = Client,
        ["patches"] = Patches,
        ["mode"] = query["mode"] == "build" ? "build" : "play",
        ["world"] = query["world"],
        ["profile"] = query["profile"],
        ["name"] = query["name"],
        ["ticket"] = query["ticket"],
        ["key"] = query["key"],
        ["language"] = query["lang"],
    };

    static async Task<FeedReader?> ReceiveAsync(WebSocket socket, CancellationToken silent)
    {
        var message = new MemoryStream();
        byte[] buffer = new byte[4096];
        while (true)
        {
            WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, silent);
            if (result.MessageType == WebSocketMessageType.Close || message.Length + result.Count > MaxMessage) return null;
            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) return new FeedReader(message.ToArray());
        }
    }

    static void Refuse(FeedOutbox outbox, string why)
    {
        using var writer = new FeedWriter(FeedMessage.Bye);
        writer.Text(why);
        outbox.Send(writer.ToArray());
    }

    bool Enter(string client)
    {
        lock (_clients)
        {
            int count = _clients.GetValueOrDefault(client);
            if (count >= MaxPerClient || _clients.Values.Sum() >= MaxPlayers) return false;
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
}
