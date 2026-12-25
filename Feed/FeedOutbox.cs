using System.IO.Compression;
using System.Net.WebSockets;
using System.Threading.Channels;

namespace OpenKogama.Feed;

sealed class FeedOutbox(WebSocket socket)
{
    const int FrameSize = 512 * 1024;
    const int WorthPacking = 256;
    const long MostWaiting = 128L << 20;

    readonly Channel<byte[]> _messages = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    long _waiting;

    public void Send(byte[] message)
    {
        if (Interlocked.Add(ref _waiting, message.Length) > MostWaiting) _messages.Writer.TryComplete();
        else _messages.Writer.TryWrite(message);
    }

    public void Complete() => _messages.Writer.TryComplete();

    public async Task PumpAsync()
    {
        try
        {
            var batch = new List<byte[]>();
            await foreach (byte[] first in _messages.Reader.ReadAllAsync())
            {
                batch.Clear();
                batch.Add(first);
                int size = first.Length;
                while (size < FrameSize && _messages.Reader.TryRead(out byte[]? next))
                {
                    batch.Add(next);
                    size += next.Length;
                }
                Interlocked.Add(ref _waiting, -size);
                foreach (byte[] frame in Frames(batch, size))
                    await socket.SendAsync(frame, WebSocketMessageType.Binary, true, CancellationToken.None);
            }
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        catch (Exception error) when (error is WebSocketException or ObjectDisposedException or IOException or InvalidOperationException or OperationCanceledException)
        {
        }
    }

    static List<byte[]> Frames(List<byte[]> batch, int size)
    {
        if (size < WorthPacking) return batch;
        byte[] packed = Packed(batch, size);
        return packed.Length < size ? [packed] : batch;
    }

    static byte[] Packed(List<byte[]> batch, int size)
    {
        using var output = new MemoryStream();
        using (var header = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            header.Write((byte)FeedMessage.Packed);
            header.Write(size + batch.Count * sizeof(int));
        }
        using (var deflate = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new BinaryWriter(deflate))
            foreach (byte[] message in batch)
            {
                writer.Write(message.Length);
                writer.Write(message);
            }
        return output.ToArray();
    }
}
