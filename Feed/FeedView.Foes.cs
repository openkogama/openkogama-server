using System.Numerics;
using OpenKogama.Game;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView
{
    public const int FoeStepMs = 100;
    const int FarStepMs = 1000;
    const float FarFoe = 100f;
    const float FarthestFoe = 250f;
    const ushort RayMs = 1100;
    const float BurstRadius = 5f;

    sealed class FoeSeen
    {
        public FoeMood Mood;
        public int Health = -1;
        public long MovedAt;
        public Vector3 Position;
    }

    readonly Dictionary<int, FoeSeen> _foes = [];

    public void Foes(List<Foes.Ray> rays, List<Vector3> fell)
    {
        long now = Environment.TickCount64;
        foreach (Foe foe in session.Foes.All)
        {
            if (!_things.ContainsKey(foe.Id)) continue;
            if (!_foes.TryGetValue(foe.Id, out FoeSeen? seen)) _foes[foe.Id] = seen = new FoeSeen();
            int health = (int)MathF.Ceiling(foe.Health * byte.MaxValue);
            bool rose = seen.Mood == FoeMood.Down && foe.Mood != FoeMood.Down;
            if (seen.Mood != foe.Mood || seen.Health != health)
            {
                bool turned = seen.Mood != foe.Mood;
                (seen.Mood, seen.Health) = (foe.Mood, health);
                if (foe.Type != WorldObjectType.SentryGun && foe.Mood != FoeMood.Down) Roam(foe, seen, now, rose || seen.MovedAt == 0);
                Refresh(foe.Id);
                if (turned && foe.Type == WorldObjectType.AdvancedGhost)
                    foreach (int part in _things.Where(entry => entry.Value.Parent == foe.Id).Select(entry => entry.Key).ToList()) Refresh(part);
            }
            if (foe.Type != WorldObjectType.SentryGun && foe.Mood != FoeMood.Down) Roam(foe, seen, now, false);
        }
        foreach (Foes.Ray ray in rays) Ray(ray);
        foreach (Vector3 burst in fell) Effect(Explosion, burst, Vector3.Zero, BurstRadius);
    }

    void Roam(Foe foe, FoeSeen seen, long now, bool jump)
    {
        float far = self.Pose is { } pose ? Vector3.Distance(pose.Feet, foe.Position) : 0f;
        int step = far > FarFoe ? FarStepMs : FoeStepMs;
        if (!jump && (now - seen.MovedAt < step || far > FarthestFoe && seen.MovedAt != 0 || seen.Position == foe.Position)) return;
        if (!_things.TryGetValue(foe.Id, out FeedThing? thing) || !Matrix4x4.Invert(session.World.WorldMatrix(thing.Parent), out Matrix4x4 inward)) return;
        int glide = jump || seen.MovedAt == 0 ? 0 : (int)Math.Min(now - seen.MovedAt, FarStepMs);
        (seen.MovedAt, seen.Position) = (now, foe.Position);
        Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(foe.Facing.X, foe.Facing.Z));
        if (Matrix4x4.Decompose(inward, out _, out Quaternion turned, out _)) turn = Quaternion.Normalize(turned * turn);
        _things[foe.Id] = thing = thing with { Position = Vector3.Transform(foe.Position, inward), Turn = turn };
        Move(foe.Id, thing, glide);
    }

    void Ray(Foes.Ray ray)
    {
        using var writer = new FeedWriter(FeedMessage.Ray);
        writer.Write(ray.Foe);
        writer.Write(ray.Actor);
        writer.Text(ray.Ice ? "ice" : "fire");
        writer.Write(RayMs);
        send(writer.ToArray());
    }
}
