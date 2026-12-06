using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKogama.World;

namespace OpenKogama.Game;

public static class ItemFiles
{
    public const int PickupCategory = 7;
    public const int BlueprintCategory = 8;
    const int MaxBytes = 4 * 1024 * 1024;
    const int MaxObjects = 16;
    const int MaxPrototypes = 8;
    const int MaxCubes = 100_000;
    const float MaxScale = 100;
    const float MaxOffset = 1000;
    static readonly byte[] Magic = "OKI1"u8.ToArray();

    sealed record Shape(int Category, string Name, WorldObjectType[] Logic);

    public sealed record Limit(PackedType Type, float Min, float Max, int Length);

    static readonly Dictionary<WorldObjectType, Shape> Shapes = new()
    {
        [WorldObjectType.BlueprintCustomGun] = new(PickupCategory, "Custom Gun", [WorldObjectType.PickupCustomGun]),
        [WorldObjectType.BlueprintMeleeWeapon] = new(PickupCategory, "Melee Weapon", [WorldObjectType.PickupMeleeWeapon]),
        [WorldObjectType.BlueprintCostume] = new(PickupCategory, "Costume", [WorldObjectType.PickupCostume]),
        [WorldObjectType.BlueprintDoor] = new(BlueprintCategory, "Door", [WorldObjectType.Door]),
        [WorldObjectType.WorldObjectSpawnerVehicle] = new(BlueprintCategory, "Vehicle", [WorldObjectType.HoverCraft, WorldObjectType.JetPack]),
        [WorldObjectType.WorldObjectSpawnerVehicleEnergy] = new(BlueprintCategory, "Vehicle Energy", [WorldObjectType.VehicleEnergy]),
    };

    static readonly Lazy<Dictionary<string, Limit>> Limits = new(() =>
        JsonSerializer.Deserialize<Dictionary<string, Limit>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "items", "limits.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } }) ?? []);

    public static bool IsItem(byte[] file) => file.AsSpan().StartsWith(Magic);

    public static bool IsItem(Item item) => item.Category is PickupCategory or BlueprintCategory;

    public static Item? Import(int profile, string? name, byte[] file)
    {
        if (file.Length > MaxBytes || !IsItem(file) || Clean(file[Magic.Length..], profile) is not (byte[] data, Shape shape, var own))
            return null;
        return Inventories.Add(profile, ModelFiles.CleanName(name) ?? ModelFiles.CleanName(own) ?? shape.Name, shape.Category, data, profile);
    }

    public static byte[]? Export(Item item) => IsItem(item) ? [.. Magic, .. item.Bytes] : null;

    public static (byte[] Data, int Category)? Checked(byte[] data, int author) =>
        data.Length <= MaxBytes && Clean(data, author) is (byte[] clean, Shape shape, _) ? (clean, shape.Category) : null;

    static (byte[] Data, Shape Shape, string? Name)? Clean(byte[] bytes, int author)
    {
        if (WorldSerializer.ReadExact(bytes, runtime: false) is not Snapshot snapshot
            || snapshot.Objects.Count is 0 or > MaxObjects || snapshot.Prototypes.Count > MaxPrototypes
            || snapshot.Links.Count > 0 || snapshot.ObjectLinks.Count > 0)
            return null;

        var objects = new Dictionary<int, WorldObject>();
        var prototypes = new Dictionary<int, Prototype>();
        if (!snapshot.Objects.All(obj => objects.TryAdd(obj.Id, obj)) || !snapshot.Prototypes.All(p => prototypes.TryAdd(p.Id, p)))
            return null;

        if (snapshot.Objects.Where(obj => obj.ParentId == -1).ToList() is not [WorldObject root] || !Shapes.TryGetValue(root.Type, out Shape? shape))
            return null;
        if (snapshot.Objects.Any(obj => obj != root && (obj.Type != WorldObjectType.CubeModel && !shape.Logic.Contains(obj.Type) || !ReachesRoot(obj, objects, root))))
            return null;
        if (!snapshot.Objects.Any(obj => shape.Logic.Contains(obj.Type)))
            return null;
        if (prototypes.Values.Any(p => p.Cubes.Count > MaxCubes || !ValidScale(p.Scale)))
            return null;

        int model = snapshot.Objects.FirstOrDefault(obj => obj.Type == WorldObjectType.CubeModel)?.Id ?? -1;
        var clean = new List<WorldObject>();
        foreach (WorldObject obj in snapshot.Objects)
        {
            if (Pairs(obj.Data, ((int)obj.Type).ToString(), objects, prototypes, model, children: false) is not { } data) return null;
            bool top = obj == root;
            clean.Add(new WorldObject
            {
                Id = obj.Id,
                ParentId = obj.ParentId,
                ItemId = obj.ItemId,
                Type = obj.Type,
                Position = top ? [0f, 0f, 0f] : [.. obj.Position.Select(value => Bounded(value, MaxOffset))],
                Rotation = top || !obj.Rotation.All(float.IsFinite) ? [0f, 0f, 0f, 1f] : [.. obj.Rotation],
                Scale = obj.Scale.All(ValidScale) ? [.. obj.Scale] : [1f, 1f, 1f],
                Data = data,
            });
        }

        var owned = prototypes.Values.Select(p => new Prototype(p.Id, p.Scale, author, p.Cubes)).ToList();
        string? name = clean.Select(obj => Name(obj.Data)).FirstOrDefault(found => found is not null);
        return (WorldSerializer.Write(new Snapshot(owned, clean, [], []), runtime: false), shape, name);
    }

    static bool ReachesRoot(WorldObject obj, Dictionary<int, WorldObject> objects, WorldObject root)
    {
        for (int steps = 0; steps < MaxObjects; steps++)
        {
            if (!objects.TryGetValue(obj.ParentId, out WorldObject? parent) || parent == obj) return false;
            if (parent == root) return true;
            obj = parent;
        }
        return false;
    }

    static List<(string Key, PackedType Type, object Value)>? Pairs(List<(string Key, PackedType Type, object Value)> pairs, string path,
        Dictionary<int, WorldObject> objects, Dictionary<int, Prototype> prototypes, int model, bool children)
    {
        var clean = new List<(string Key, PackedType Type, object Value)>();
        foreach ((string key, PackedType type, object value) in pairs)
        {
            string at = path + "." + key;
            if (type == PackedType.Int32 && key == "protoTypeID")
            {
                if (!prototypes.ContainsKey((int)value)) return null;
                clean.Add((key, type, value));
            }
            else if (type == PackedType.Int32 && key == "CubeModelId")
                clean.Add((key, type, objects.ContainsKey((int)value) ? value : (object)model));
            else if (type == PackedType.Int32 && children)
            {
                if (!objects.ContainsKey((int)value)) return null;
                clean.Add((key, type, value));
            }
            else if (type == PackedType.Hashtable)
            {
                if (Pairs((List<(string, PackedType, object)>)value, at, objects, prototypes, model, key == "ChildrenMap") is not { } nested) return null;
                clean.Add((key, type, nested));
            }
            else if (Limits.Value.TryGetValue(at, out Limit? limit) && limit.Type == type && Clamp(value, limit) is object allowed)
                clean.Add((key, type, allowed));
        }
        return clean;
    }

    static object? Clamp(object value, Limit limit) => value switch
    {
        int number => Math.Clamp(number, (int)limit.Min, (int)limit.Max),
        float number => Math.Clamp(float.IsFinite(number) ? number : limit.Min, limit.Min, limit.Max),
        byte number => (byte)Math.Clamp(number, limit.Min, limit.Max),
        bool flag => flag,
        string text => text.Length <= limit.Max ? text : text[..(int)limit.Max],
        float[] numbers when numbers.Length == limit.Length =>
            numbers.Select(number => Math.Clamp(float.IsFinite(number) ? number : limit.Min, limit.Min, limit.Max)).ToArray(),
        _ => null,
    };

    static string? Name(List<(string Key, PackedType Type, object Value)> pairs)
    {
        foreach ((string key, PackedType type, object value) in pairs)
        {
            if (type == PackedType.String && key is "Name" or "VehicleEnergyName") return value as string;
            if (type == PackedType.Hashtable && Name((List<(string, PackedType, object)>)value) is string nested) return nested;
        }
        return null;
    }

    static float Bounded(float value, float limit) => float.IsFinite(value) ? Math.Clamp(value, -limit, limit) : 0f;

    static bool ValidScale(float scale) => float.IsFinite(scale) && scale > 0 && scale <= MaxScale;
}
