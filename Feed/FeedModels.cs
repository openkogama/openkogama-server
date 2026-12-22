using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Physics;
using OpenKogama.World;

namespace OpenKogama.Feed;

static class FeedModels
{
    const byte Plain = 1;
    const byte OneMaterial = 2;
    const byte Shape = Plain | OneMaterial;
    const int LongestRun = 64;
    const int Corners = 8;
    const int Sides = 6;
    const int Quarters = 5;
    const int AxisBits = 16;

    static readonly byte[] CornerOrder = [4, 5, 3, 2, 7, 6, 0, 1];
    static readonly Face[] SideOrder = [Face.Back, Face.Front, Face.Left, Face.Right, Face.Bottom, Face.Top];
    static readonly byte[] CornerOut = [.. Enumerable.Range(0, byte.MaxValue + 1).Select(CornerToFeed)];
    static readonly byte[] CornerIn = [.. Enumerable.Range(0, byte.MaxValue + 1).Select(CornerFromFeed)];

    public static byte[] Model(Prototype prototype)
    {
        List<(short X, short Y, short Z, byte[] Cube)> cubes = prototype.Cubes.Cubes();
        long[] order = [.. cubes.Select(cube => Order(cube.X, cube.Y, -cube.Z))];
        byte[][] shapes = [.. cubes.Select(cube => cube.Cube)];
        Array.Sort(order, shapes);

        using var writer = new FeedWriter(FeedMessage.Model);
        writer.Write(prototype.Id);
        writer.Write(prototype.Scale);
        int counted = writer.Length;
        writer.Write(0);
        int records = 0;
        for (int i = 0; i < order.Length; records++)
        {
            int run = 1;
            while (run < LongestRun && i + run < order.Length && order[i + run] == order[i] + run && Same(shapes[i], shapes[i + run])) run++;
            (short x, short y, short z) = Position(order[i]);
            Put(writer, x, y, z, shapes[i], run);
            i += run;
        }
        writer.Seek(counted, SeekOrigin.Begin);
        writer.Write(records);
        return writer.ToArray();
    }

    public static IEnumerable<byte[]> Edits(int model, IEnumerable<(CubeAction Action, short X, short Y, short Z, byte[]? Cube)> changes)
    {
        foreach (var part in changes.Where(change => change.Cube is not null || change.Action == CubeAction.Deleted).SelectMany(Single).Chunk(ushort.MaxValue))
        {
            using var writer = new FeedWriter(FeedMessage.Edit);
            writer.Write(model);
            writer.Write((ushort)part.Length);
            foreach ((short x, short y, short z, byte[]? cube) in part)
            {
                writer.Write(cube is not null);
                if (cube is not null)
                {
                    Put(writer, x, y, (short)-z, cube, 1);
                    continue;
                }
                writer.Write(x);
                writer.Write(y);
                writer.Write((short)-z);
            }
            yield return writer.ToArray();
        }
    }

    public static (int Model, byte[] Changes) Read(FeedReader reader) => (reader.Int(), Changes(reader));

    public static byte[] Changes(FeedReader reader)
    {
        var changes = new List<byte>();
        Span<byte> corners = stackalloc byte[Corners];
        Span<byte> materials = stackalloc byte[Sides];
        for (int left = reader.Count(); left > 0; left--)
        {
            bool put = reader.Byte() != 0;
            short x = reader.Short(), y = reader.Short(), z = (short)-reader.Short();
            if (!put)
            {
                CubeModel.AppendDeleted(changes, x, y, z);
                continue;
            }
            byte head = reader.Byte();
            CubeShape.IdentityCorners.CopyTo(corners);
            if ((head & Plain) == 0)
            {
                ReadOnlySpan<byte> bent = reader.Take(Corners);
                for (int i = 0; i < Corners; i++) corners[CornerOrder[i]] = CornerIn[bent[i]];
                reader.Byte();
            }
            ReadOnlySpan<byte> sides = reader.Take((head & OneMaterial) != 0 ? 1 : Sides);
            for (int i = 0; i < Sides; i++) materials[(int)SideOrder[i]] = sides[sides.Length == 1 ? 0 : i];
            CubeModel.AppendAdded(changes, x, y, z, corners, materials);
        }
        return [.. changes];
    }

    public static byte[] One(byte[] cube) => [(byte)(cube[0] & Shape), .. cube[1..]];

    static IEnumerable<(short X, short Y, short Z, byte[]? Cube)> Single((CubeAction Action, short X, short Y, short Z, byte[]? Cube) change) =>
        Enumerable.Range(0, change.Cube is null ? 1 : CubeModel.Row(change.Cube)).Select(step => ((short)(change.X + step), change.Y, change.Z, change.Cube));

    static void Put(FeedWriter writer, short x, short y, short z, byte[] cube, int run)
    {
        writer.Write(x);
        writer.Write(y);
        writer.Write(z);
        writer.Write((byte)(cube[0] & Shape | run - 1 << 2));
        if ((cube[0] & Plain) == 0)
        {
            ReadOnlySpan<byte> corners = CubeShape.ByteCorners(cube);
            foreach (byte corner in CornerOrder) writer.Write(CornerOut[corners[corner]]);
            writer.Write((byte)0);
        }
        if ((cube[0] & OneMaterial) != 0)
        {
            writer.Write(cube[^1]);
            return;
        }
        foreach (Face side in SideOrder) writer.Write(CubeShape.Material(cube, side));
    }

    public static bool Same(byte[] a, byte[] b) =>
        ReferenceEquals(a, b) || (a[0] & Shape) == (b[0] & Shape) && a.AsSpan(1).SequenceEqual(b.AsSpan(1));

    static long Order(int x, int y, int z) =>
        (long)(z - short.MinValue) << 2 * AxisBits | (long)(y - short.MinValue) << AxisBits | (long)(x - short.MinValue);

    static (short X, short Y, short Z) Position(long order) =>
        ((short)((order & ushort.MaxValue) + short.MinValue), (short)((order >> AxisBits & ushort.MaxValue) + short.MinValue), (short)((order >> 2 * AxisBits) + short.MinValue));

    static byte CornerToFeed(int corner) =>
        (byte)(Math.Min(corner / (Quarters * Quarters), Quarters - 1) + corner / Quarters % Quarters * Quarters + (Quarters - 1 - corner % Quarters) * Quarters * Quarters);

    static byte CornerFromFeed(int corner) =>
        (byte)(corner % Quarters * Quarters * Quarters + corner / Quarters % Quarters * Quarters + (Quarters - 1 - Math.Min(corner / (Quarters * Quarters), Quarters - 1)));
}
