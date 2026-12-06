namespace OpenKogama.Api;

public interface IWorld : IWorldBuilder
{
    int Id { get; }
    string Name { get; }
    bool Play { get; }
    bool Platformer { get; set; }
    bool KeepOpen { get; set; }
    IReadOnlyList<IPlayer> Players { get; }
    IReadOnlyList<INpc> Npcs { get; }
    IWorldTheme Theme { get; }

    INpc SpawnNpc(string name, System.Numerics.Vector3 position, float yaw = 0, IPlayer? skinOf = null);
    INpc SpawnNpc(string name, System.Numerics.Vector3 position, float yaw, AvatarSkin? skin, float size = 1f, int level = 1);

    bool LineOfSight(System.Numerics.Vector3 from, System.Numerics.Vector3 to);
    RayHit? Raycast(System.Numerics.Vector3 from, System.Numerics.Vector3 to);
    RayHit? Raycast(System.Numerics.Vector3 from, System.Numerics.Vector3 to, IReadOnlyCollection<int> ignore);
    bool IsSolid(int id);
    bool SetSolid(int id, bool solid);
    bool? Toggled(int id);
    bool? PickupReady(int id);
    float? Cast(System.Numerics.Vector3 origin, System.Numerics.Vector3 direction, float distance, float radius = 0.1f);
    bool? Powered(int id);
    bool SetToggled(int id, bool on);
    bool Press(int id);

    void Broadcast(string text, string? color = null);
    void Notify(string text, bool brief = false);
    void Announce(string text, string? icon = null);
}
