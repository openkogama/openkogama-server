using System.Diagnostics.CodeAnalysis;

namespace OpenKogama.Game;

public static partial class AntiCheat
{
    const int MaxPartCubes = 100_000;
    const float MinAccessoryScale = 0.75f;
    const float MaxAccessoryScale = 1.25f;
    const float DefaultAccessoryScale = 1f;
    const float MinAccessoryOffset = -0.8f;
    const float MaxAccessoryOffset = 0.2f;
    const float DefaultAccessoryOffset = -0.3f;

    [return: NotNullIfNotNull(nameof(parts))]
    public static List<AvatarPart>? AvatarParts(List<AvatarPart>? parts)
    {
        if (!Crash || parts is null) return parts;
        List<AvatarPart> kept = [];
        foreach (AvatarPart part in parts)
            if (Avatar.Parts.Find(original => original.Bone == part.Bone) is { } original && PartCubes(part.Cubes) is { Count: > 0 })
                kept.Add(new AvatarPart { Bone = part.Bone, Scale = original.Scale, Cubes = part.Cubes });
        return kept;
    }

    public static CubeModel? PartCubes(string data)
    {
        try
        {
            return CubeModel.FromBytes(Convert.FromBase64String(data), Crash ? MaxPartCubes : int.MaxValue);
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IndexOutOfRangeException or InvalidDataException)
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
