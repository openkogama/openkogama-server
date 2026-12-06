namespace OpenKogama.Game;

public static class Timing
{
    public const int TickMs = 65;
    const int AssumedRoundTripMs = 150;
    const int MaxRoundTripMs = 400;
    const int SpareMs = 15;

    public static int Stamp(Player player, int gapMs) =>
        player.Peer.ServerTime - Reauths.ClientDelay(player) + gapMs + RoundTrip(player) + SpareMs;

    static int RoundTrip(Player player) =>
        player.Peer.RoundTripTime is int average
            ? Math.Clamp(average + 2 * player.Peer.RoundTripVariance, 0, MaxRoundTripMs)
            : AssumedRoundTripMs;
}
