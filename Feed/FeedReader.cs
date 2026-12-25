using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OpenKogama.Feed;

sealed class FeedReader(byte[] data)
{
    int _offset;

    public bool Done => _offset >= data.Length;

    public byte Byte() => data[_offset++];

    public short Short() => BinaryPrimitives.ReadInt16LittleEndian(Take(sizeof(short)));

    public int Count() => BinaryPrimitives.ReadUInt16LittleEndian(Take(sizeof(ushort)));

    public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

    public float Single() => BinaryPrimitives.ReadSingleLittleEndian(Take(sizeof(float))) is var value && float.IsFinite(value) ? value : throw new InvalidDataException("not a number");

    public Vector3 Point() => new(Single(), Single(), -Single());

    public Quaternion Turn() => new Quaternion(-Single(), -Single(), Single(), Single()) is var turn && turn.LengthSquared() > 0.0001f ? Quaternion.Normalize(turn) : Quaternion.Identity;

    public string Text() => Encoding.UTF8.GetString(Take(Count()));

    public ReadOnlySpan<byte> Take(int length)
    {
        ReadOnlySpan<byte> taken = data.AsSpan(_offset, length);
        _offset += length;
        return taken;
    }
}
