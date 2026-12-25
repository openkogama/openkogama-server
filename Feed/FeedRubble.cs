using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Physics;
using OpenKogama.World;

namespace OpenKogama.Feed;

using Change = (CubeAction Action, short X, short Y, short Z, byte[]? Cube);
using Cell = (short X, short Y, short Z);

sealed class FeedRubble(Prototype coarse, Prototype fine)
{
    const float HalfDiagonal = 0.8660254f;
    const float Diagonal = 1.7320508f;
    const float Outside = 0.0001f;

    enum Damage { None, Edge, All }

    static readonly Dictionary<byte, (float Radius, float Center, bool Fades)> Blasts = new()
    {
        [3] = (3f, 100f, true),
        [4] = (0.5f, 25.1f, true),
        [6] = (1f, 25.1f, true),
        [7] = (0.6f, 50.1f, true),
        [8] = (0.7f, 75.1f, true),
        [9] = (1.2f, 50.1f, true),
        [10] = (1.4f, 75.1f, true),
        [15] = (0.3f, 100f, true),
        [16] = (1.5f, 100f, false),
    };

    readonly int _ratio = Math.Max(1, (int)(coarse.Scale / fine.Scale));
    readonly HashSet<Cell> _broken = [];
    readonly Dictionary<Cell, byte[]?> _pieces = [];
    readonly List<Change> _coarse = [];
    readonly List<Change> _fine = [];

    public int Coarse => coarse.Id;
    public int Fine => fine.Id;

    public static float? RadiusOf(byte type) => Blasts.TryGetValue(type, out var blast) ? blast.Radius : null;

    public (List<Change> Coarse, List<Change> Fine) Apply(byte[] runtimeEvent)
    {
        _coarse.Clear();
        _fine.Clear();
        if (TerrainEvents.Valid(runtimeEvent))
        {
            Cell cell = TerrainEvents.Cube(runtimeEvent);
            byte type = runtimeEvent[0];
            if (type == TerrainEvents.CubeAdd) Put(cell, [3, runtimeEvent[1]]);
            else if (type is TerrainEvents.CubeRemove or TerrainEvents.AddedCubeRemove) Remove(cell);
            else if (Blasts.TryGetValue(type, out var blast)) Blast(cell, blast.Radius, blast.Center, blast.Fades);
        }
        return ([.. _coarse], [.. _fine]);
    }

    public byte[] Blast(byte type, Vector3 at)
    {
        Vector3 cell = at / fine.Scale + new Vector3((_ratio - 1) / 2f);
        return TerrainEvents.At(type, (short)MathF.Round(cell.X), (short)MathF.Round(cell.Y), (short)MathF.Round(cell.Z));
    }

    public bool Breaks(byte[] runtimeEvent)
    {
        if (!TerrainEvents.Valid(runtimeEvent) || !Blasts.TryGetValue(runtimeEvent[0], out var blast)) return false;
        Cell at = TerrainEvents.Cube(runtimeEvent);
        return Blocks(at, blast.Radius, blast.Center, blast.Fades).Count + Pieces(at, blast.Radius, blast.Center, blast.Fades).Count > 0;
    }

    public byte[] Put(Vector3 at, Vector3 normal, byte material)
    {
        byte[] place = Blast(TerrainEvents.CubeAdd, at + normal * fine.Scale / 2f);
        return [TerrainEvents.CubeAdd, material, .. place.AsSpan(1)];
    }

    public Vector3 Center(Cell cell) => (new Vector3(cell.X, cell.Y, cell.Z) - new Vector3((_ratio - 1) / 2f)) * fine.Scale;

    byte[]? Piece(Cell cell) => _pieces.TryGetValue(cell, out byte[]? piece) ? piece : fine.Cubes.Get(cell.X, cell.Y, cell.Z);

    byte[]? Block(Cell cell) => _broken.Contains(cell) ? null : coarse.Cubes.Get(cell.X, cell.Y, cell.Z);

    Cell BlockOf(Cell cell) => ((short)Math.Floor(cell.X / (float)_ratio), (short)Math.Floor(cell.Y / (float)_ratio), (short)Math.Floor(cell.Z / (float)_ratio));

    void Put(Cell cell, byte[] cube)
    {
        _pieces[cell] = cube;
        _fine.Add((CubeAction.Added, cell.X, cell.Y, cell.Z, cube));
    }

    void Remove(Cell cell)
    {
        if (Piece(cell) is null)
        {
            if (Block(BlockOf(cell)) is null) return;
            Break(BlockOf(cell), pieces: true);
        }
        Take(cell);
    }

    void Take(Cell cell)
    {
        if (Piece(cell) is null) return;
        _pieces[cell] = null;
        _fine.Add((CubeAction.Deleted, cell.X, cell.Y, cell.Z, null));
    }

    void Break(Cell block, bool pieces)
    {
        if (Block(block) is not { } cube) return;
        _broken.Add(block);
        _coarse.Add((CubeAction.Deleted, block.X, block.Y, block.Z, null));
        if (!pieces) return;
        byte[] piece = Whole(cube);
        foreach ((int x, int y, int z) in Inside(cube))
            Put(((short)(block.X * _ratio + x), (short)(block.Y * _ratio + y), (short)(block.Z * _ratio + z)), piece);
    }

    static byte[] Whole(byte[] cube) => (cube[0] & 2) != 0 ? [3, cube[^1]] : [1, .. cube[^6..]];

    IEnumerable<(int X, int Y, int Z)> Inside(byte[] cube)
    {
        List<(Vector3 Normal, Vector3 Point)> planes = Planes(cube);
        bool Holds(int x, int y, int z)
        {
            Vector3 point = new Vector3(x, y, z) / _ratio - new Vector3(0.5f);
            return planes.All(plane => Vector3.Dot(plane.Normal, point - plane.Point) < Outside);
        }
        for (int x = 0; x < _ratio; x++)
            for (int y = 0; y < _ratio; y++)
                for (int z = 0; z < _ratio; z++)
                    if (Enumerable.Range(0, 8).All(i => Holds(x + (i & 1), y + (i >> 1 & 1), z + (i >> 2))))
                        yield return (x, y, z);
    }

    static List<(Vector3 Normal, Vector3 Point)> Planes(byte[] cube)
    {
        Span<Vector3> corners = stackalloc Vector3[8];
        Span<Vector3> face = stackalloc Vector3[4];
        CubeShape.Corners(cube, corners);
        var planes = new List<(Vector3, Vector3)>();
        foreach (FaceFlags flag in CubeShape.AllFaces)
        {
            if ((CubeShape.UnIndentedSides(cube) & (byte)flag) != 0) continue;
            CubeShape.FaceVertices(corners, CubeShape.ToFace(flag), face);
            foreach ((int a, int b, int c) in (ReadOnlySpan<(int, int, int)>)[(0, 3, 2), (2, 1, 0)])
                if (UnityMath.PlaneNormal(face[a], face[b], face[c]) is var normal && normal != Vector3.Zero) planes.Add((normal, face[a]));
        }
        return planes;
    }

    void Blast(Cell at, float radius, float center, bool fades)
    {
        foreach ((Cell cell, Damage damage) in Blocks(at, radius, center, fades)) Break(cell, damage == Damage.Edge);
        foreach ((Cell cell, _) in Pieces(at, radius, center, fades)) Take(cell);
    }

    List<(Cell Cell, Damage Damage)> Blocks(Cell at, float radius, float center, bool fades) =>
        Hurt(BlockOf(at), (new Vector3(at.X, at.Y, at.Z) - new Vector3((_ratio - 1) / 2f)) / _ratio, radius / coarse.Scale, center, fades, Block);

    List<(Cell Cell, Damage Damage)> Pieces(Cell at, float radius, float center, bool fades) =>
        Hurt(at, new Vector3(at.X, at.Y, at.Z), radius / fine.Scale, center, fades, Piece);

    static List<(Cell Cell, Damage Damage)> Hurt(Cell middle, Vector3 at, float radius, float center, bool fades, Func<Cell, byte[]?> cubes)
    {
        var hurt = new List<(Cell, Damage)>();
        int reach = (int)(radius + HalfDiagonal);
        for (int x = middle.X - reach; x <= middle.X + reach; x++)
            for (int y = middle.Y - reach; y <= middle.Y + reach; y++)
                for (int z = middle.Z - reach; z <= middle.Z + reach; z++)
                {
                    Cell cell = ((short)x, (short)y, (short)z);
                    if (cubes(cell) is not { } cube || AntiCheat.Tough(CubeModel.Materials(cube)[0]) is not (> 0f and float toughness)) continue;
                    float distance = Vector3.Distance(new Vector3(x, y, z), at);
                    Damage damage = fades ? Faded(distance, radius, center, toughness) : Even(distance, radius, center, toughness);
                    if (damage != Damage.None) hurt.Add((cell, damage));
                }
        return hurt;
    }

    static Damage Even(float distance, float radius, float center, float toughness)
    {
        float inner = radius - HalfDiagonal < HalfDiagonal ? 0f : radius - HalfDiagonal;
        return toughness >= center || distance >= radius + HalfDiagonal ? Damage.None : distance < inner ? Damage.All : Damage.Edge;
    }

    static Damage Faded(float distance, float radius, float center, float toughness)
    {
        float edge = radius + Diagonal;
        int rings = (int)MathF.Ceiling(edge / Diagonal);
        for (int ring = rings - 1; ring >= 0; ring--)
        {
            if (distance >= MathF.Min(Diagonal * (ring + 1), edge)) continue;
            if (ring < rings - 1 && toughness < center - center / rings * (ring + 1)) return Damage.All;
            if (toughness < center - center / rings * ring) return Damage.Edge;
        }
        return Damage.None;
    }
}
