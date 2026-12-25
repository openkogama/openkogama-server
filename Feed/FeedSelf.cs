using System.Numerics;
using OpenKogama.Kogama;

namespace OpenKogama.Feed;

sealed class FeedSelf
{
    const float Near = 4f;
    const long LateMs = 2000;
    public const float DefaultHealth = 100f;

    readonly object _sync = new();
    Vector3? _expected;
    long _expectedUntil;

    public FeedPose? Pose { get; private set; }
    public float Health { get; set; } = DefaultHealth;
    public float FullHealth { get; set; } = DefaultHealth;
    public int? Checkpoint { get; set; }
    public FeedArm? Arm { get; private set; }
    public byte Material { get; private set; }
    public int Rounds { get; set; }

    public void Hold(int item, byte material) => (Arm, Material, Rounds) = (FeedArm.Of(item), material, FeedArm.Of(item)?.Weapon.MaxAmmo ?? 0);

    public void Expect(Vector3 feet)
    {
        lock (_sync)
        {
            _expected = feet;
            _expectedUntil = Environment.TickCount64 + LateMs;
        }
    }

    public TransformPackage? Take(FeedPose pose)
    {
        lock (_sync)
        {
            bool jumped = _expected is not null;
            if (_expected is Vector3 expected && Vector3.Distance(expected, pose.Feet) > Near && Environment.TickCount64 < _expectedUntil) return null;
            _expected = null;
            bool still = pose.Velocity == Vector3.Zero && Pose?.Feet == pose.Feet && Pose?.Yaw == pose.Yaw;
            Pose = pose;
            return jumped ? TransformPackage.Teleport : still ? TransformPackage.Stop : TransformPackage.Interpolate;
        }
    }
}
