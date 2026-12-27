using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Game;

// Regama numbers its own materials from 59 on, where worlds keep the ones of newer KoGaMa, and has other files of hats and sounds.
public sealed class RegamaTranslator : IMessageTranslator
{
    const byte FirstOwn = 59, OwnCount = 2, Shift = 10;
    const string MaterialKey = "material";

    static readonly Dictionary<byte, byte> Lookalikes = new()
    {
        [59] = 25, [60] = 33, [61] = 50, [62] = 40, [63] = 39, [64] = 60, [65] = 11, [66] = 51, [67] = 46, [68] = 58,
    };

    public static byte ToClient(byte material) =>
        material >= FirstOwn + Shift ? (byte)(material - Shift) : Lookalikes.GetValueOrDefault(material, material);

    public static byte FromClient(byte material) =>
        material is >= FirstOwn and < FirstOwn + OwnCount ? (byte)(material + Shift) : material;

    public void Incoming(OperationRequest request)
    {
        switch ((OperationCode)request.OperationCode)
        {
            case OperationCode.UpdatePrototype: Cubes(request.Parameters, FromClient); break;
            case OperationCode.RuntimeEvent: Built(request.Parameters, FromClient); break;
            default: Held(request.Parameters, FromClient, BundleSets.FromRegama); break;
        }
    }

    public EventData Outgoing(EventData data)
    {
        var parameters = new Dictionary<byte, object?>(data.Parameters);
        switch ((EventCode)data.Code)
        {
            case EventCode.UpdatePrototype: Cubes(parameters, ToClient); break;
            case EventCode.RuntimeEvent: Built(parameters, ToClient); break;
            case EventCode.AddItemToInventory:
                if (parameters.GetValueOrDefault((byte)ParameterKey.ItemData) is byte[] item) parameters[(byte)ParameterKey.ItemData] = ForClient(item);
                break;
            default: Held(parameters, ToClient, BundleSets.ToRegama); break;
        }
        return new EventData(data.Code) { Parameters = parameters };
    }

    public OperationResponse Outgoing(OperationResponse response)
    {
        byte key = (byte)((OperationCode)response.OperationCode == OperationCode.GetNextResultSet ? ParameterKey.DBQueryOutData : ParameterKey.Data);
        if ((OperationCode)response.OperationCode is OperationCode.GetNextResultSet or OperationCode.GetItemInventory or OperationCode.GetItemShopInventory
            && response.Parameters.GetValueOrDefault(key) is PhotonDictionary rows)
            foreach (PhotonDictionary row in rows.Entries.Values.OfType<PhotonDictionary>())
                if (row.Entries.GetValueOrDefault((byte)DBQueryKey.ItemData) is byte[] item)
                    row[(byte)DBQueryKey.ItemData] = ForClient(item);
        return response;
    }

    public static byte[] ForClient(byte[] item)
    {
        try
        {
            Snapshot snapshot = WorldSerializer.Read(item, runtime: false);
            return snapshot.Prototypes.Any(prototype => Differs(prototype.Cubes)) ? WorldSerializer.Write(ForClient(snapshot), runtime: false) : item;
        }
        catch (Exception error) when (error is FormatException or EndOfStreamException or ArgumentException or InvalidDataException or IndexOutOfRangeException)
        {
            return item;
        }
    }

    public static Snapshot ForClient(Snapshot snapshot) => snapshot with
    {
        Prototypes = [.. snapshot.Prototypes.Select(prototype => Differs(prototype.Cubes)
            ? new Prototype(prototype.Id, prototype.Scale, prototype.AuthorId, prototype.Cubes.WithMaterials(ToClient)) : prototype)],
        Objects = [.. snapshot.Objects.Select(ForClient)],
        RuntimeEvents = [.. snapshot.RuntimeEvents.Select(change => Built(change, ToClient))],
    };

    static bool Differs(CubeModel cubes) => cubes.HasMaterial(material => material >= FirstOwn);

    static WorldObject ForClient(WorldObject obj) => !Holds(obj.Data) && !Holds(obj.Runtime) ? obj : new WorldObject
    {
        Id = obj.Id,
        ParentId = obj.ParentId,
        ItemId = obj.ItemId,
        Type = obj.Type,
        Position = obj.Position,
        Rotation = obj.Rotation,
        Scale = obj.Scale,
        Data = Held(obj.Data),
        Owner = obj.Owner,
        PreviewOwner = obj.PreviewOwner,
        Runtime = Held(obj.Runtime),
        Transient = obj.Transient,
    };

    static bool Holds(List<(string Key, PackedType Type, object Value)> pairs) => pairs.Exists(pair =>
        pair.Key == MaterialKey || pair.Value is string text && BundleSets.ToRegama(text) != text
        || pair.Value is List<(string Key, PackedType Type, object Value)> nested && Holds(nested));

    static List<(string Key, PackedType Type, object Value)> Held(List<(string Key, PackedType Type, object Value)> pairs) =>
        [.. pairs.Select(pair => (pair.Key, pair.Type, Held(pair.Key, pair.Value, ToClient, BundleSets.ToRegama)!))];

    static void Held(Dictionary<byte, object?> parameters, Func<byte, byte> change, Func<string, string> rename)
    {
        foreach (ParameterKey key in new[] { ParameterKey.WorldObjectData, ParameterKey.WorldObjectRunTimeData })
            if (parameters.GetValueOrDefault((byte)key) is { } value)
                parameters[(byte)key] = Held(null, value, change, rename);
    }

    static object? Held(object? key, object? value, Func<byte, byte> change, Func<string, string> rename) => value switch
    {
        byte material when key is MaterialKey => change(material),
        int material when key is MaterialKey && material is >= 0 and <= byte.MaxValue => (int)change((byte)material),
        string text => rename(text),
        List<(string Key, PackedType Type, object Value)> pairs => Held(pairs),
        PhotonDictionary table => new PhotonDictionary
        {
            KeyType = table.KeyType,
            ValueType = table.ValueType,
            Entries = table.Entries.ToDictionary(entry => entry.Key, entry => Held(entry.Key, entry.Value, change, rename)),
        },
        Dictionary<object, object?> table => table.ToDictionary(entry => entry.Key, entry => Held(entry.Key, entry.Value, change, rename)),
        _ => value,
    };

    static void Cubes(Dictionary<byte, object?> parameters, Func<byte, byte> change)
    {
        if (parameters.GetValueOrDefault((byte)ParameterKey.WorldInventoryData) is byte[] changes)
            parameters[(byte)ParameterKey.WorldInventoryData] = CubeModel.WithMaterials(changes, change);
    }

    static void Built(Dictionary<byte, object?> parameters, Func<byte, byte> change)
    {
        if (parameters.GetValueOrDefault((byte)ParameterKey.Data) is byte[] data)
            parameters[(byte)ParameterKey.Data] = Built(data, change);
    }

    static byte[] Built(byte[] data, Func<byte, byte> change) =>
        data is [TerrainEvents.CubeAdd, var material, .. var position] ? [TerrainEvents.CubeAdd, change(material), .. position] : data;
}
