using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace OpenKogama.Game;

public static partial class AntiCheat
{
    const float MinAccessoryScale = 0.75f;
    const float MaxAccessoryScale = 1.25f;
    const float DefaultAccessoryScale = 1f;
    const float MinAccessoryOffset = -0.8f;
    const float MaxAccessoryOffset = 0.2f;
    const float DefaultAccessoryOffset = -0.3f;

    static readonly Dictionary<string, PartBox> PartBoxes = new()
    {
        ["Head"] = new(-4, 7, -2, 3, 15, 5),
        ["Torso"] = new(-4, 2, -2, 3, 8, 5),
        ["RArm"] = new(-3, 1, -5, 3, 7, 1),
        ["LArm"] = new(-3, 1, -5, 3, 7, 1),
        ["RUpLeg"] = new(-3, -3, -3, 3, 2, 3),
        ["LUpLeg"] = new(-3, -3, -3, 3, 2, 3),
        ["RLowLeg"] = new(-3, -1, -3, 3, 3, 3),
        ["LLowLeg"] = new(-3, -1, -3, 3, 3, 3),
    };

    sealed record PartBox(int MinX, int MinY, int MinZ, int MaxX, int MaxY, int MaxZ)
    {
        public int Volume => (MaxX - MinX + 1) * (MaxY - MinY + 1) * (MaxZ - MinZ + 1);

        public bool Holds(int x, int y, int z) => x >= MinX && y >= MinY && z >= MinZ && x <= MaxX && y <= MaxY && z <= MaxZ;
    }

    [return: NotNullIfNotNull(nameof(parts))]
    public static List<AvatarPart>? AvatarParts(List<AvatarPart>? parts)
    {
        if (!Crash || parts is null) return parts;
        List<AvatarPart> kept = [];
        foreach (AvatarPart part in parts)
            if (Avatar.Parts.Find(original => original.Bone == part.Bone) is { } original && PartCubes(part.Bone, part.Cubes) is { Count: > 0 } cubes)
                kept.Add(new AvatarPart { Bone = part.Bone, Scale = original.Scale, Cubes = Convert.ToBase64String(cubes.ToBytes()) });
        return kept;
    }

    public static CubeModel? PartCubes(string bone, string data)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(data);
            if (!Crash) return CubeModel.FromBytes(bytes);
            if (!PartBoxes.TryGetValue(bone, out PartBox? box) || BinaryPrimitives.ReadInt32BigEndian(bytes) > box.Volume) return null;

            CubeModel cubes = CubeModel.FromBytes(bytes);
            List<byte> outside = [];
            foreach ((short x, short y, short z) in cubes.Positions())
                if (!box.Holds(x, y, z)) CubeModel.AppendDeleted(outside, x, y, z);
            cubes.Apply([.. outside]);
            return cubes;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    public static List<WornAccessory> WornAccessories(List<WornAccessory> worn) =>
        [.. worn.Select(accessory => accessory with { Offset = AccessoryOffset(accessory.Offset), Scale = AccessoryScale(accessory.Scale) })];

    public static float AccessoryScale(float scale) =>
        Crash ? Within(scale, MinAccessoryScale, MaxAccessoryScale, DefaultAccessoryScale) : scale;

    public static float AccessoryOffset(float offset) =>
        Crash ? Within(offset, MinAccessoryOffset, MaxAccessoryOffset, DefaultAccessoryOffset) : offset;

    static float Within(float value, float min, float max, float fallback) => float.IsNaN(value) ? fallback : Math.Clamp(value, min, max);
}
