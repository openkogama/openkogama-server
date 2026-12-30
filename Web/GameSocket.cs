using System.Net;
using System.Net.WebSockets;
using System.Threading.Channels;
using OpenKogama.Photon;

namespace OpenKogama.Web;

public static class GameSocket
{
    public const string Path = "/game";
    const string Protocol = "GpBinaryV16";
    const int MaxMessage = 8 * 1024 * 1024;

    // The port is always written out, the client's Photon refuses an address without one.
    public static string Address(string publicUrl)
    {
        var url = new Uri(publicUrl);
        return $"{(url.Scheme == "https" ? "wss" : "ws")}://{url.Host}:{url.Port}{url.AbsolutePath.TrimEnd('/')}{Path}";
    }

    public static async Task ServeAsync(HttpListenerContext context, PhotonServer server, IPEndPoint from)
    {
        bool asked = context.Request.Headers["Sec-WebSocket-Protocol"]?.Split(',').Any(name => name.Trim() == Protocol) == true;
        using WebSocket socket = (await context.AcceptWebSocketAsync(asked ? Protocol : null)).WebSocket;
        Channel<byte[]> queue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        PhotonPeer peer = server.Accept(from, data => queue.Writer.TryWrite(data), () => queue.Writer.TryComplete());
        Task pump = PumpAsync(socket, queue.Reader);
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                WebSocketReceiveResult part = await socket.ReceiveAsync(buffer, CancellationToken.None);
                if (part.MessageType == WebSocketMessageType.Close || message.Length + part.Count > MaxMessage) break;
                message.Write(buffer, 0, part.Count);
                if (!part.EndOfMessage) continue;
                byte[] payload = message.ToArray();
                message.SetLength(0);
                server.Receive(peer, payload);
            }
        }
        catch (Exception error) when (error is WebSocketException or IOException or ObjectDisposedException or HttpListenerException)
        {
        }
        server.Close(peer);
        queue.Writer.TryComplete();
        await pump;
    }

    static async Task PumpAsync(WebSocket socket, ChannelReader<byte[]> queue)
    {
        try
        {
            await foreach (byte[] message in queue.ReadAllAsync())
                await socket.SendAsync(message, WebSocketMessageType.Binary, true, CancellationToken.None);
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        catch (Exception error) when (error is WebSocketException or IOException or ObjectDisposedException or HttpListenerException)
        {
        }
    }
}
