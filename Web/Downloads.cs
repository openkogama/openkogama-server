using System.Globalization;
using System.Net;

namespace OpenKogama.Web;

public sealed record Download(string? Path, byte[]? Data, long Length, string ContentType);

public static class Downloads
{
    const int Chunk = 81920;
    const int MaxSending = 64;
    static readonly TimeSpan Stall = TimeSpan.FromSeconds(30);
    static int _sending;

    public static async Task Send(HttpListenerRequest request, HttpListenerResponse response, Download download)
    {
        if (Interlocked.Increment(ref _sending) > MaxSending)
        {
            Interlocked.Decrement(ref _sending);
            Busy(response);
            return;
        }
        using var stall = new CancellationTokenSource();
        using CancellationTokenRegistration abort = stall.Token.Register(response.Abort);
        try
        {
            long length = download.Length;
            (long From, long To)? range = Range(request.Headers["Range"], length);
            response.AddHeader("Accept-Ranges", "bytes");
            response.ContentType = download.ContentType;
            if (range is { From: < 0 })
            {
                response.StatusCode = 416;
                response.AddHeader("Content-Range", $"bytes */{length}");
                response.Close();
                return;
            }
            long from = range?.From ?? 0, to = range?.To ?? length - 1;
            long left = to - from + 1;
            response.StatusCode = range is null ? 200 : 206;
            if (range is not null) response.AddHeader("Content-Range", $"bytes {from}-{to}/{length}");
            response.ContentLength64 = left;
            if (request.HttpMethod == "HEAD")
            {
                response.Close();
                return;
            }
            await using Stream source = download.Data is byte[] data
                ? new MemoryStream(data, false)
                : new FileStream(download.Path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Chunk, FileOptions.Asynchronous | FileOptions.SequentialScan);
            source.Position = from;
            byte[] buffer = new byte[Chunk];
            while (left > 0)
            {
                int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)));
                if (read <= 0) break;
                stall.CancelAfter(Stall);
                await response.OutputStream.WriteAsync(buffer.AsMemory(0, read));
                left -= read;
            }
            response.Close();
        }
        catch (Exception)
        {
            try
            {
                response.Abort();
            }
            catch (Exception)
            {
            }
        }
        finally
        {
            Interlocked.Decrement(ref _sending);
        }
    }

    static void Busy(HttpListenerResponse response)
    {
        try
        {
            response.StatusCode = 503;
            response.AddHeader("Retry-After", "5");
            response.Close();
        }
        catch (Exception)
        {
            response.Abort();
        }
    }

    public static (long From, long To)? Range(string? header, long length)
    {
        if (header is null || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(',')) return null;
        string[] ends = header[6..].Split('-');
        if (ends.Length != 2) return null;
        bool first = long.TryParse(ends[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long from);
        bool last = long.TryParse(ends[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long to);
        if (!first && !last) return null;
        if (!first)
        {
            from = Math.Max(0, length - to);
            to = length - 1;
        }
        else if (!last || to >= length) to = length - 1;
        return from >= length || from > to ? (-1, -1) : (from, to);
    }
}
