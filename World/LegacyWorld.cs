using System.Text.Json;
using OpenKogama.Kogama.Protocols;

namespace OpenKogama.World;

public static class LegacyWorld
{
    public static byte[] Convert(byte[] data, ProtocolTable client, bool runtime = true) => Convert(data, client, runtime, out _);

    public static Snapshot KnownItems(Snapshot snapshot, ProtocolTable client, out int dropped)
    {
        var removed = WithBrokenBlueprints(snapshot.Objects, snapshot.Objects
            .Where(obj => !Game.Items.KnownBy(obj, client))
            .Select(obj => obj.Id)
            .ToHashSet());
        dropped = removed.Count;
        if (dropped == 0) return snapshot;

        return snapshot with
        {
            Objects = [.. snapshot.Objects.Where(obj => !removed.Contains(obj.Id))],
            Links = [.. snapshot.Links.Where(link => !removed.Contains(link.From) && !removed.Contains(link.To))],
            ObjectLinks = [.. snapshot.ObjectLinks.Where(link => !removed.Contains(link.From) && !removed.Contains(link.To))],
        };
    }

    public static HashSet<int> WithBrokenBlueprints(IReadOnlyList<WorldObject> objects, HashSet<int> removed)
    {
        var byId = objects.ToDictionary(obj => obj.Id);
        bool Missing(WorldObject parent, object value) =>
            value is int id && (removed.Contains(id) || !byId.TryGetValue(id, out WorldObject? child) || child.ParentId != parent.Id);

        while (true)
        {
            WithDescendants(objects, removed);
            var broken = objects
                .Where(obj => !removed.Contains(obj.Id)
                    && obj.Data.Find(pair => pair.Key == "BlueprintData").Value is List<(string Key, PackedType Type, object Value)> blueprint
                    && blueprint.Find(pair => pair.Key == "ChildrenMap").Value is List<(string Key, PackedType Type, object Value)> children
                    && children.Exists(child => Missing(obj, child.Value)))
                .Select(obj => obj.Id)
                .ToList();
            if (broken.Count == 0) return removed;
            removed.UnionWith(broken);
        }
    }

    static HashSet<int> WithDescendants(IReadOnlyList<WorldObject> objects, HashSet<int> removed)
    {
        bool grew = removed.Count > 0;
        while (grew)
        {
            grew = false;
            foreach (WorldObject obj in objects)
                if (removed.Contains(obj.ParentId) && removed.Add(obj.Id))
                    grew = true;
        }
        return removed;
    }

    public static byte[] Convert(byte[] data, ProtocolTable client, bool runtime, out int dropped)
    {
        Snapshot snapshot = WorldSerializer.Read(data, runtime);
        ProtocolTable server = ProtocolTable.For(ClientProtocols.ServerVersion);
        var types = new CodeMap(OperationRemap.ServerCodes<WorldObjectType>(server.WorldObjectType), client.WorldObjectType);
        var known = client.WorldObjectType.Values.ToHashSet();
        var items = new CodeMap(server.AvatarItemType, client.AvatarItemType);
        var removed = WithBrokenBlueprints(snapshot.Objects, snapshot.Objects
            .Where(obj => types.Map((int)obj.Type) is not int type || !known.Contains(type) || obj.Data.Find(pair => pair.Key == "itemType").Value is int item && items.Map(item) is null)
            .Select(obj => obj.Id)
            .ToHashSet());

        var objects = snapshot.Objects.Where(obj => !removed.Contains(obj.Id)).ToList();
        dropped = removed.Count;
        foreach (WorldObject obj in objects)
        {
            if (client.Objects.TryGetValue(obj.Type.ToString(), out ProtocolTable.ObjectDefaults? defaults))
                Apply(obj, defaults);
            if (client.StateTypes.Count > 0)
            {
                obj.Data = Retype(obj.Data, client.StateTypes);
                obj.Runtime = Retype(obj.Runtime, client.StateTypes);
            }
            if (client.Content.AsciiStrings == true)
            {
                obj.Data = Ascii(obj.Data);
                obj.Runtime = Ascii(obj.Runtime);
            }
            obj.Type = (WorldObjectType)types.Map((int)obj.Type)!.Value;
        }

        return WorldSerializer.Write(runtime: runtime, snapshot: snapshot with
        {
            Objects = objects,
            Links = [.. snapshot.Links.Where(link => !removed.Contains(link.From) && !removed.Contains(link.To))],
            ObjectLinks = [.. snapshot.ObjectLinks.Where(link => !removed.Contains(link.From) && !removed.Contains(link.To))],
        });
    }

    static List<(string Key, PackedType Type, object Value)> Ascii(List<(string Key, PackedType Type, object Value)> values) =>
        [.. values.Select(pair => pair switch
        {
            (_, PackedType.String, string text) => (pair.Key, pair.Type, (object)Ascii(text)),
            (_, PackedType.Hashtable, List<(string Key, PackedType Type, object Value)> nested) => (pair.Key, pair.Type, Ascii(nested)),
            _ => pair,
        })];

    static string Ascii(string text)
    {
        string plain = text.Replace('ł', 'l').Replace('Ł', 'L').Normalize(System.Text.NormalizationForm.FormD);
        return new string([.. plain
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(c => c < 128 ? c : '?')]);
    }

    public static WorldObject Retyped(WorldObject obj, Dictionary<string, ProtocolTable.StateType> types) => new()
    {
        Id = obj.Id,
        ParentId = obj.ParentId,
        ItemId = obj.ItemId,
        Type = obj.Type,
        Position = obj.Position,
        Rotation = obj.Rotation,
        Scale = obj.Scale,
        Data = Retype(obj.Data, types),
        Owner = obj.Owner,
        PreviewOwner = obj.PreviewOwner,
        Runtime = Retype(obj.Runtime, types),
        Transient = obj.Transient,
    };

    static List<(string Key, PackedType Type, object Value)> Retype(List<(string Key, PackedType Type, object Value)> values, Dictionary<string, ProtocolTable.StateType> types) =>
        [.. values.Select(pair =>
            types.TryGetValue(pair.Key, out ProtocolTable.StateType? type) && Packed(type.Client) is PackedType packed
                ? (pair.Key, packed, StateTypes.Cast(pair.Value, type.Client))
                : pair.Value is List<(string Key, PackedType Type, object Value)> nested
                    ? (pair.Key, pair.Type, Retype(nested, types))
                    : pair)];

    static PackedType? Packed(string type) => type switch
    {
        "byte" => PackedType.Byte,
        "int" => PackedType.Int32,
        "long" => PackedType.Int64,
        "float" => PackedType.Single,
        _ => null,
    };

    static void Apply(WorldObject obj, ProtocolTable.ObjectDefaults defaults)
    {
        foreach (var (key, value) in defaults.Data ?? [])
            if (obj.Data.All(pair => pair.Key != key) && Pack(obj, value) is { } packed)
                obj.Data.Add((key, packed.Type, packed.Value));

        foreach (var (key, value) in defaults.Runtime ?? [])
            if (obj.Runtime.All(pair => pair.Key != key) && Pack(obj, value) is { } packed)
                obj.Runtime.Add((key, packed.Type, packed.Value));
    }

    static (PackedType Type, object Value)? Pack(WorldObject obj, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String when value.GetString() == "$owner" => obj.Owner is int owner ? (PackedType.Int32, owner) : null,
        JsonValueKind.String => (PackedType.String, value.GetString()!),
        JsonValueKind.True => (PackedType.Bool, true),
        JsonValueKind.False => (PackedType.Bool, false),
        JsonValueKind.Number when value.TryGetInt32(out int number) => (PackedType.Int32, number),
        JsonValueKind.Number => (PackedType.Single, value.GetSingle()),
        JsonValueKind.Object when value.TryGetProperty("byte", out JsonElement number) => (PackedType.Byte, number.GetByte()),
        _ => null,
    };
}
