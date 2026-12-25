using System.Numerics;

namespace OpenKogama.Feed;

sealed record FeedPose(Vector3 Feet, Vector3 Velocity, float Yaw, float Pitch, FeedState State)
{
    const float DegreesPerRadian = 180f / MathF.PI;
    const float Turn = 360f;
    const float Still = 0.5f;

    public const string Idle = "Idle";
    public const string Walk = "Walk";
    public const string Jump = "Jump";
    public const string Swim = "Swim";
    public const string Dead = "Dead";

    public float[] Rotation => [0f, MathF.Sin(-Yaw / 2f), 0f, MathF.Cos(-Yaw / 2f)];

    public float HeadPitch => (Turn - Pitch * DegreesPerRadian % Turn) % Turn;

    public string Animation =>
        State.HasFlag(FeedState.Dead) ? Dead
        : State.HasFlag(FeedState.Swimming) ? Swim
        : !State.HasFlag(FeedState.Ground) || State.HasFlag(FeedState.Jumping) ? Jump
        : new Vector2(Velocity.X, Velocity.Z).Length() > Still ? Walk
        : Idle;

    public static FeedState StateOf(string animation) => animation switch
    {
        Dead => FeedState.Dead,
        Swim => FeedState.Swimming,
        Jump => FeedState.Jumping,
        _ => FeedState.Ground,
    };

    public static float YawOf(Quaternion turn)
    {
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, turn);
        return -MathF.Atan2(forward.X, forward.Z);
    }

    public static float PitchOf(float headPitch)
    {
        float degrees = headPitch > Turn / 2f ? headPitch - Turn : headPitch;
        return -degrees / DegreesPerRadian;
    }
}
