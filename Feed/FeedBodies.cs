using System.Numerics;
using OpenKogama.World;

namespace OpenKogama.Feed;

static class FeedBodies
{
    sealed record Bone(string Part, int Parent, Vector3 Rest, float Hang, Vector3 Offset, Vector3 Forward, Vector3 Up)
    {
        public Quaternion Attached { get; } = Quaternion.CreateFromRotationMatrix(Facing(Forward, Up));
    }

    const int NoParent = -1;

    static readonly Bone[] Bones =
    [
        new("Torso", NoParent, new(0f, 0.4826f, -0.0338f), 0f, new(0f, -2.8f, -1.5f), -Vector3.UnitX, Vector3.UnitY),
        new("Head", 0, new(0f, 0.6166f, 0.0338f), 0f, new(0f, -7.7f, -1.5f), Vector3.UnitX, Vector3.UnitY),
        new("LArm", 0, new(-0.3595f, 0.5477f, 0.0236f), 76f, new(0.5f, -7.5f, 2f), -Vector3.UnitY, Vector3.UnitX),
        new("RArm", 0, new(0.3595f, 0.5477f, 0.0236f), -76f, new(0.5f, -7.5f, 2f), -Vector3.UnitY, -Vector3.UnitX),
        new("LUpLeg", 0, new(-0.18f, 0f, 0f), 0f, new(-1f, -1.5f, 0f), Vector3.UnitZ, Vector3.UnitY),
        new("LLowLeg", 4, new(0f, -0.2457f, 0f), 0f, new(-1f, -1.5f, 0f), Vector3.UnitX, Vector3.UnitY),
        new("RUpLeg", 0, new(0.18f, 0f, 0f), 0f, new(-1f, -1.5f, 0f), Vector3.UnitZ, Vector3.UnitY),
        new("RLowLeg", 6, new(0f, -0.2457f, 0f), 0f, new(-1f, -1.5f, 0f), Vector3.UnitX, Vector3.UnitY),
    ];

    public static int? PartOf(WorldObject body, int partId)
    {
        if (FeedThings.Value(body.Data, "BlueprintData") is not List<(string Key, PackedType Type, object Value)> blueprint
            || FeedThings.Value(blueprint, "ClientSideType") is not byte and not int
            || Convert.ToInt32(FeedThings.Value(blueprint, "ClientSideType")) != (int)BlueprintType.Body
            || FeedThings.Value(blueprint, "ChildrenMap") is not List<(string Key, PackedType Type, object Value)> children) return null;
        string? part = children.Find(child => child.Value is int id && id == partId).Key;
        int bone = Array.FindIndex(Bones, bone => bone.Part == part);
        return bone >= 0 ? bone : null;
    }

    public static bool Has(int bone) => bone >= 0 && bone < Bones.Length;

    public static (int Bone, Quaternion Turn) Lying(string part) => Array.FindIndex(Bones, bone => bone.Part == part) is var bone ? (bone, Bones[bone].Attached) : default;

    public static (Vector3 Position, Quaternion Turn, Vector3 Scale) Attached(int bone, Vector3 scale) =>
        (Vector3.Transform(Bones[bone].Offset * scale, Bones[bone].Attached), Bones[bone].Attached, scale);

    public static (Vector3 Position, Quaternion Turn, Vector3 Scale) Standing(int bone, Vector3 scale)
    {
        (Vector3 position, Quaternion turn, _) = Attached(bone, scale);
        for (int at = bone; at >= 0; at = Bones[at].Parent)
        {
            Quaternion hang = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, Bones[at].Hang * MathF.PI / 180f);
            position = Vector3.Transform(position, hang) + Bones[at].Rest;
            turn = hang * turn;
        }
        return (position, turn, scale);
    }

    static Matrix4x4 Facing(Vector3 forward, Vector3 up)
    {
        Vector3 right = Vector3.Cross(up, forward);
        return new Matrix4x4(right.X, right.Y, right.Z, 0f, up.X, up.Y, up.Z, 0f, forward.X, forward.Y, forward.Z, 0f, 0f, 0f, 0f, 1f);
    }
}
