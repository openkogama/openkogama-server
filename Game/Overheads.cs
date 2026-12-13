using OpenKogama.Api;
using OpenKogama.Content;

namespace OpenKogama.Game;

public static class Overheads
{
    public const string Channel = "openkogama:overhead";
    const string Carrier = "openkogama-overhead";
    static int _used;

    public static void Changed(Session session)
    {
        if (Interlocked.Exchange(ref _used, 1) == 0 && !ClientScripts.Any())
            ClientScripts.Add(Carrier, new Dictionary<string, byte[]> { ["main.lua"] = [] });
        string state = State(session);
        foreach (Player player in session.Players)
            ScriptMessages.Send(player.Token, Channel, state);
    }

    public static void Joined(Session session, Player player)
    {
        if (Volatile.Read(ref _used) == 0) return;
        ScriptMessages.Send(player.Token, Channel, State(session));
    }

    static string State(Session session)
    {
        var hidden = new List<string>();
        foreach (Npc npc in session.Npcs)
            if (npc.Overhead != Overhead.All) hidden.Add(Entry(npc.AvatarId, npc.Overhead));
        foreach (Player player in session.Players)
            if (player.Overhead != Overhead.All)
                foreach (int avatar in player.ClassAvatars.Values.Append(player.AvatarId).Append(player.BuildAvatarId).Where(id => id >= 0).Distinct())
                    hidden.Add(Entry(avatar, player.Overhead));
        return string.Join(' ', hidden);
    }

    static string Entry(int avatar, Overhead shown) => $"{avatar}:{(int)(Overhead.All & ~shown)}";
}
