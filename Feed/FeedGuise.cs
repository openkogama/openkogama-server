using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Physics;
using OpenKogama.World;

namespace OpenKogama.Feed;

public sealed class FeedGuise
{
    const int MostParts = 16;
    const int MostCubes = 4096;
    const float Reach = 1.6f;
    const float SmallestCube = 0.02f;
    const float BiggestCube = 0.25f;
    const float SameTurn = 0.9999f;
    const string Eyes = "Head";
    static readonly Vector3 Half = new(0.5f);
    static readonly Vector3[] Sides = [Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitZ, Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitX];
    static int _lastModel;

    sealed record Part(int Bone, Vector3 At, Quaternion Turn, Prototype Model);

    readonly List<Part> _parts;
    readonly Lazy<List<AvatarPart>> _classic;

    FeedGuise(List<Part> parts)
    {
        _parts = parts;
        _classic = new(() => [.. Avatar.Parts.Select(Classic)]);
        Models = [.. parts.Select(part => (part.Model.Id, FeedModels.Model(part.Model)))];
    }

    internal List<(int Id, byte[] Message)> Models { get; }

    public List<AvatarPart> Parts => _classic.Value;

    internal static bool Read(FeedReader message, out FeedGuise? guise)
    {
        guise = null;
        int count = message.Byte();
        if (count > MostParts) return false;
        var parts = new List<Part>();
        int cubes = 0;
        for (; count > 0; count--)
        {
            int bone = message.Byte();
            Vector3 at = message.Point();
            Quaternion turn = message.Turn();
            float size = message.Single();
            var model = new CubeModel();
            model.Apply(FeedModels.Changes(message));
            cubes += model.Count;
            if (model.Count == 0) continue;
            if (!FeedBodies.Has(bone) || size is < SmallestCube or > BiggestCube || cubes > MostCubes) return false;
            if (!model.Cubes().TrueForAll(cube => FeedMaterials.Wears(CubeModel.Materials(cube.Cube)) && Place(at, turn, size, cube.X, cube.Y, cube.Z).Length() <= Reach)) return false;
            parts.Add(new Part(bone, at, turn, new Prototype(Interlocked.Decrement(ref _lastModel), size, 1, model)));
        }
        if (parts.Count > 0) guise = new FeedGuise(parts);
        return true;
    }

    internal void Write(FeedWriter writer)
    {
        writer.Write((byte)_parts.Count);
        foreach (Part part in _parts)
        {
            writer.Write((byte)part.Bone);
            writer.Write(part.Model.Id);
            writer.Point(part.At);
            writer.Turn(part.Turn);
            writer.Size(new Vector3(part.Model.Scale));
        }
    }

    AvatarPart Classic(AvatarPart stock)
    {
        (int bone, Quaternion lies) = FeedBodies.Lying(stock.Bone);
        List<Part> own = [.. _parts.Where(part => part.Bone == bone)];
        if (own.Count == 0) return stock;
        List<Part> alike = [.. own.Where(part => MathF.Abs(Quaternion.Dot(part.Turn, lies)) > SameTurn)];
        CubeModel cubes = alike.Count > 0 ? Fitted(alike, lies) : Painted(own, lies, CubeModel.FromBytes(stock.CubeData), stock.Bone == Eyes);
        return new AvatarPart { Bone = stock.Bone, Scale = stock.Scale, Cubes = Convert.ToBase64String(cubes.ToBytes()) };
    }

    static CubeModel Fitted(List<Part> parts, Quaternion lies)
    {
        var changes = new List<byte>();
        float grid = parts[0].Model.Scale;
        Span<byte> materials = stackalloc byte[Sides.Length];
        foreach (Part part in parts.AsEnumerable().Reverse())
        {
            Vector3 apart = Vector3.Transform(part.At - parts[0].At, Quaternion.Conjugate(lies));
            foreach ((short x, short y, short z, byte[] cube) in part.Model.Cubes.Cubes())
            {
                Vector3 cell = (apart + new Vector3(x, y, z) * part.Model.Scale) / grid;
                for (int side = 0; side < Sides.Length; side++) materials[side] = FeedMaterials.Common(CubeShape.Material(cube, (Face)side));
                CubeModel.AppendAdded(changes, (short)MathF.Round(cell.X), (short)MathF.Round(cell.Y), (short)MathF.Round(cell.Z),
                    part.Model.Scale == grid ? CubeShape.ByteCorners(cube) : CubeShape.IdentityCorners, materials);
            }
        }
        var fitted = new CubeModel();
        fitted.Apply([.. changes]);
        return fitted;
    }

    static CubeModel Painted(List<Part> parts, Quaternion lies, CubeModel stock, bool eyes)
    {
        (Vector3 At, byte Material)[] seen =
        [
            .. parts.SelectMany(part => part.Model.Cubes.Cubes().Select(cube =>
                (Vector3.Transform(Place(part.At, part.Turn, part.Model.Scale, cube.X, cube.Y, cube.Z), Quaternion.Conjugate(lies)), Most(cube.Cube)))),
        ];
        Vector3 low = seen.Aggregate(new Vector3(float.MaxValue), (least, cube) => Vector3.Min(least, cube.At));
        Vector3 high = seen.Aggregate(new Vector3(float.MinValue), (most, cube) => Vector3.Max(most, cube.At));
        var ((minX, minY, minZ), (maxX, maxY, maxZ)) = stock.Bounds()!.Value;
        Vector3 from = new Vector3(minX, minY, minZ) - Half, size = new Vector3(maxX, maxY, maxZ) + Half - from;

        var changes = new List<byte>();
        Span<byte> materials = stackalloc byte[Sides.Length];
        foreach ((short x, short y, short z, byte[] cube) in stock.Cubes())
        {
            for (int side = 0; side < Sides.Length; side++)
            {
                materials[side] = CubeShape.Material(cube, (Face)side);
                if (eyes && materials[side] == FeedMaterials.Black) continue;
                Vector3 want = low + (new Vector3(x, y, z) + Sides[side] * Half - from) / size * (high - low);
                materials[side] = seen.MinBy(cube => Vector3.DistanceSquared(cube.At, want)).Material;
            }
            CubeModel.AppendAdded(changes, x, y, z, CubeShape.ByteCorners(cube), materials);
        }
        var painted = new CubeModel();
        painted.Apply([.. changes]);
        return painted;
    }

    static byte Most(byte[] cube) => FeedMaterials.Common(CubeModel.Materials(cube).GroupBy(material => material).MaxBy(group => group.Count())!.Key);

    static Vector3 Place(Vector3 at, Quaternion turn, float size, int x, int y, int z) => at + Vector3.Transform(new Vector3(x, y, z) * size, turn);
}
