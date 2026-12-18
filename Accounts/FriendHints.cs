using System.Collections.Concurrent;
using System.Net.Http.Json;

namespace OpenKogama.Accounts;

public static class FriendHints
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    static readonly ConcurrentDictionary<int, string> TicketsOf = [];

    public static string? Url { get; set; }

    public static void Remember(int profile, string ticket) => TicketsOf[profile] = ticket;

    public static bool Knows(int profile) => TicketsOf.ContainsKey(profile);

    public static void Pass(int profile, int other)
    {
        if (Url is not string url || !TicketsOf.TryGetValue(profile, out string? from) || !TicketsOf.TryGetValue(other, out string? to)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using HttpResponseMessage response = await Http.PostAsJsonAsync(url.TrimEnd('/') + "/social/hint", new { from, to });
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            {
                Console.WriteLine($"accounts: friend request not passed on: {error.Message}");
            }
        });
    }
}
