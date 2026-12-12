using System.Buffers.Binary;
using OpenKogama.Game;

namespace OpenKogama.World;

public sealed record Link(int Id, int From, int To);

public sealed record Snapshot(
    IReadOnlyList<Prototype> Prototypes,
    IReadOnlyList<WorldObject> Objects,
    IReadOnlyList<Link> Links,
    IReadOnlyList<Link> ObjectLinks)
{
    public IReadOnlyList<byte[]> RuntimeEvents { get; init; } = [];
}

// The packed world (BytePacker v11), the same bytes the client gets in GetGameBatch:
//   int32 prototypeCount    + records
//   int32 worldObjectCount  + records
//   int32 linkCount         + records
//   int32 objectLinkCount   + records
//   int32 runtimeEventCount + records
public static class WorldSerializer
{
    const int MaxPrototypes = 1_000_000;
    const int MaxObjects = 10_000_000;
    const float MaxScale = 1000f;
    const byte HasOwner = 1;
    const byte HasPreviewOwner = 2;

    public static byte[] Write(Snapshot snapshot, bool runtime = true, bool linkState = false, bool objectLinkState = false, bool events = true) =>
        Pack(snapshot, runtime, linkState, objectLinkState, events).ToArray();

    public static BytePackerWriter Pack(Snapshot snapshot, bool runtime = true, bool linkState = false, bool objectLinkState = false, bool events = true)
    {
        var writer = new BytePackerWriter();

        writer.WriteInt32(snapshot.Prototypes.Count);
        foreach (Prototype prototype in snapshot.Prototypes)
            WritePrototype(writer, prototype);

        writer.WriteInt32(snapshot.Objects.Count);
        foreach (WorldObject obj in snapshot.Objects)
            WriteObject(writer, obj, runtime);

        WriteLinks(writer, snapshot.Links, runtime && linkState);
        WriteLinks(writer, snapshot.ObjectLinks, runtime && objectLinkState);
        if (!runtime || !events) return writer;

        writer.WriteInt32(snapshot.RuntimeEvents.Count);
        foreach (byte[] runtimeEvent in snapshot.RuntimeEvents)
            writer.WriteBytes(runtimeEvent);

        return writer;
    }

    public static bool LooksLikeSnapshot(ReadOnlySpan<byte> head)
    {
        if (head.Length < 8) return false;
        int prototypes = BinaryPrimitives.ReadInt32BigEndian(head);
        if (prototypes is < 0 or > MaxPrototypes) return false;
        if (prototypes == 0) return BinaryPrimitives.ReadInt32BigEndian(head[4..]) is >= 0 and <= MaxObjects;
        if (head.Length < 20) return false;
        float scale = BinaryPrimitives.ReadSingleBigEndian(head[8..]);
        return float.IsFinite(scale) && scale > 0f && scale <= MaxScale && BinaryPrimitives.ReadInt32BigEndian(head[16..]) >= 0;
    }

    public static byte[] Write(IReadOnlyList<Prototype> prototypes, IReadOnlyList<WorldObject> objects) =>
        Write(new Snapshot(prototypes, objects, [], []));

    public static Snapshot Read(byte[] data, bool runtime = true, bool events = false, int maxCubes = int.MaxValue) =>
        Read(new BytePackerReader(data), runtime, events, maxCubes);

    public static Snapshot? ReadExact(byte[] data, bool runtime, int maxCubes = int.MaxValue)
    {
        var reader = new BytePackerReader(data);
        try
        {
            Snapshot snapshot = Read(reader, runtime, maxCubes: maxCubes);
            return reader.AtEnd ? snapshot : null;
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    static Snapshot Read(BytePackerReader reader, bool runtime, bool events = false, int maxCubes = int.MaxValue)
    {
        var prototypes = new List<Prototype>();
        for (int i = reader.ReadInt32(); i > 0; i--)
        {
            Prototype prototype = ReadPrototype(reader, maxCubes);
            maxCubes -= prototype.Cubes.Count;
            prototypes.Add(prototype);
        }

        var objects = new List<WorldObject>();
        for (int i = reader.ReadInt32(); i > 0; i--)
            objects.Add(ReadObject(reader, runtime));

        List<Link> links = ReadLinks(reader);
        List<Link> objectLinks = ReadLinks(reader);

        return new Snapshot(prototypes, objects, links, objectLinks)
        {
            RuntimeEvents = events && !reader.AtEnd ? ReadRuntimeEvents(reader) : [],
        };
    }

    static List<byte[]> ReadRuntimeEvents(BytePackerReader reader)
    {
        var runtimeEvents = new List<byte[]>();
        for (int i = reader.ReadInt32(); i > 0; i--)
        {
            byte type = reader.ReadByte();
            runtimeEvents.Add([type, .. reader.ReadBytes(TerrainEvents.LengthOf(type) - 1)]);
        }
        return runtimeEvents;
    }

    static void WritePrototype(BytePackerWriter writer, Prototype prototype)
    {
        byte[] cubes = prototype.Cubes.ToBytes();

        writer.WriteInt32(prototype.Id);
        writer.WriteSingle(prototype.Scale);
        writer.WriteInt32(prototype.AuthorId);
        writer.WriteInt32(cubes.Length);
        writer.WriteBytes(cubes);
    }

    static Prototype ReadPrototype(BytePackerReader reader, int maxCubes)
    {
        int id = reader.ReadInt32();
        float scale = reader.ReadSingle();
        int authorId = reader.ReadInt32();
        byte[] cubes = reader.ReadBytes(reader.ReadInt32());

        return new Prototype(id, scale, authorId, CubeModel.FromBytes(cubes, maxCubes));
    }

    static void WriteObject(BytePackerWriter writer, WorldObject obj, bool runtime)
    {
        writer.WriteInt32(obj.Id);
        writer.WriteInt32(obj.ParentId);
        writer.WriteInt32(obj.ItemId);
        writer.WriteInt32((int)obj.Type);

        writer.WriteVector3(obj.Position[0], obj.Position[1], obj.Position[2]);
        writer.WriteQuaternion(obj.Rotation[0], obj.Rotation[1], obj.Rotation[2], obj.Rotation[3]);
        writer.WriteVector3(obj.Scale[0], obj.Scale[1], obj.Scale[2]);

        writer.WritePairs(obj.Data);
        if (!runtime) return;

        byte flags = 0;
        if (obj.Owner is not null) flags |= HasOwner;
        if (obj.PreviewOwner is not null) flags |= HasPreviewOwner;

        writer.WriteByte(flags);
        if (obj.Owner is int owner) writer.WriteInt32(owner);
        if (obj.PreviewOwner is int previewOwner) writer.WriteInt32(previewOwner);

        writer.WritePairs(obj.Runtime);
    }

    static WorldObject ReadObject(BytePackerReader reader, bool runtime)
    {
        var obj = new WorldObject
        {
            Id = reader.ReadInt32(),
            ParentId = reader.ReadInt32(),
            ItemId = reader.ReadInt32(),
            Type = (WorldObjectType)reader.ReadInt32(),
            Position = reader.ReadSingles(3),
            Rotation = reader.ReadSingles(4),
            Scale = reader.ReadSingles(3),
            Data = reader.ReadPairs(),
        };
        if (!runtime) return obj;

        byte flags = reader.ReadByte();
        if ((flags & HasOwner) != 0) obj.Owner = reader.ReadInt32();
        if ((flags & HasPreviewOwner) != 0) obj.PreviewOwner = reader.ReadInt32();

        obj.Runtime = reader.ReadPairs();
        return obj;
    }

    static void WriteLinks(BytePackerWriter writer, IReadOnlyList<Link> links, bool state)
    {
        writer.WriteInt32(links.Count);
        foreach (Link link in links)
        {
            writer.WriteInt32(link.Id);
            writer.WriteInt32(link.From);
            writer.WriteInt32(link.To);
            if (state) writer.WriteBool(false);
        }
    }

    static List<Link> ReadLinks(BytePackerReader reader)
    {
        var links = new List<Link>();
        for (int i = reader.ReadInt32(); i > 0; i--)
            links.Add(new Link(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()));
        return links;
    }
}
