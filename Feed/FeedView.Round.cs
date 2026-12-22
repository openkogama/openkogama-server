using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView
{
    const byte NoGoal = 0xFF;

    static readonly GameStatCounterType[] Counted =
    [
        GameStatCounterType.Kill, GameStatCounterType.Collectible, GameStatCounterType.Flag, GameStatCounterType.OculusKill, GameStatCounterType.YUp, GameStatCounterType.YDown,
    ];

    static readonly Dictionary<KilledBy, string> Causes = new()
    {
        [KilledBy.CenterGun] = "gun",
        [KilledBy.BazookaGun] = "launcher",
        [KilledBy.RailGun] = "gun.rail",
        [KilledBy.Impact] = "fall",
        [KilledBy.Sword] = "sword",
        [KilledBy.Explosive] = "blast",
        [KilledBy.Fire] = "fire",
        [KilledBy.FallOffWorld] = "void",
        [KilledBy.Mutant] = "mutant",
        [KilledBy.Shotgun] = "shotgun",
        [KilledBy.FlameThrower] = "flamethrower",
        [KilledBy.Crushed] = "crushed",
        [KilledBy.Ghost] = "ghost",
        [KilledBy.AdvancedGhost] = "ghost",
        [KilledBy.SixShooter] = "revolver",
        [KilledBy.DoubleSixShooter] = "revolver.double",
        [KilledBy.ThrowingStar] = "star",
        [KilledBy.MultiThrowingStar] = "star.triple",
        [KilledBy.KillZone] = "zone",
        [KilledBy.SlapGun] = "gun.slap",
        [KilledBy.RayHealGun] = "gun.heal",
        [KilledBy.CustomGun] = "gun.custom",
    };

    byte SideOf(int team) => session.Teams.Active.Count > 1 && Enum.IsDefined((Team)team) ? (byte)(team + 1) : (byte)0;

    void Tell()
    {
        Told();
        foreach (GameStatCounterType type in Counted)
            foreach ((Team team, int actor, int value) in session.Round.Stats.Ranking(type, higherIsBetter: true))
                Score(actor, team, type, value);
    }

    void Told()
    {
        Round round = session.Round;
        (byte goal, int needed) = Goal();
        using var writer = new FeedWriter(FeedMessage.Round);
        writer.Write((byte)(_round switch { GameStateType.Round => 0, GameStateType.RoundEnded => 1, _ => 2 }));
        writer.Write((byte)round.Reason);
        writer.Write(_round == GameStateType.RoundEnded ? round.Winner?.Actor ?? 0 : 0);
        writer.Write((byte)(_round == GameStateType.RoundEnded ? SideOf((int?)round.Winner?.Team ?? -1) : 0));
        writer.Write(round.Duration < 0 ? -1 : Math.Max(round.StartTime + round.Duration - session.Clock(), 0));
        writer.Write(goal);
        writer.Write(needed);
        send(writer.ToArray());
    }

    (byte Goal, int Needed) Goal()
    {
        static byte Kind(GameStatCounterType type) => Array.IndexOf(Counted, type) is >= 0 and int at ? (byte)at : NoGoal;
        int Asked(WorldObject limit) => (int)FeedThings.Number(limit.Data, "killLimit", 0f);

        if (session.World.FindFirst(WorldObjectType.KillLimit) is { } kills) return (Kind(GameStatCounterType.Kill), Asked(kills));
        if (session.World.FindFirst(WorldObjectType.OculusKillLimit) is { } ghosts) return (Kind(GameStatCounterType.OculusKill), Asked(ghosts));
        if (session.World.FindFirst(WorldObjectType.RoundCube) is { } cube) return (Kind((GameStatCounterType)(int)FeedThings.Number(cube.Data, "winningCondition", 0f)), 0);
        int finds = session.World.FindAll(WorldObjectType.CollectibleItem).Count;
        return finds > 0 ? (Kind(GameStatCounterType.Collectible), finds) : (NoGoal, 0);
    }

    void Scored(int actor, int team, object? code)
    {
        foreach (GameStatCounterType type in Counted)
            if (actor != 0 && StatCounters.ToClient(type, me.ClientVersion) is byte known && Convert.ToByte(code) == known && session.Round.Stats.Get(type, (Team)team, actor) is int value)
                Score(actor, (Team)team, type, value);
    }

    void Score(int actor, Team team, GameStatCounterType type, int value)
    {
        using var writer = new FeedWriter(FeedMessage.Score);
        writer.Write(actor);
        writer.Write(SideOf((int)team));
        writer.Write((byte)Array.IndexOf(Counted, type));
        writer.Write(value);
        send(writer.ToArray());
    }

    void Died(Dictionary<object, object?> data)
    {
        int Entry(int key) => Convert.ToInt32(data.FirstOrDefault(entry => Convert.ToInt32(entry.Key) == key).Value ?? 0);
        KilledBy with = KillReasons.FromClient((byte)Entry(2), me.Build);
        using var writer = new FeedWriter(FeedMessage.Died);
        writer.Write(Entry(0));
        writer.Write(Entry(1));
        writer.Text(Causes.GetValueOrDefault(with, ""));
        send(writer.ToArray());
    }

    void Wounds(int actor, Other other, Dictionary<object, object?> runtime)
    {
        (float, float) before = (other.Health, other.FullHealth);
        if (runtime.GetValueOrDefault("health") is { } health) other.Health = Convert.ToSingle(health);
        if (runtime.GetValueOrDefault("maxHealth") is { } full) other.FullHealth = Math.Max(Convert.ToSingle(full), 1f);
        if (before == (other.Health, other.FullHealth)) return;
        using var writer = new FeedWriter(FeedMessage.Wounds);
        writer.Write(actor);
        writer.Write(other.Health);
        writer.Write(other.FullHealth);
        send(writer.ToArray());
    }
}
