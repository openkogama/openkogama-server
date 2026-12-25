using System.Numerics;
using System.Text;

namespace OpenKogama.Feed;

sealed class FeedWriter : BinaryWriter
{
    const int LongestText = 65_000;

    public FeedWriter() : base(new MemoryStream())
    {
    }

    public FeedWriter(FeedMessage message) : this() => Write((byte)message);

    public int Length => (int)BaseStream.Length;

    public void Text(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        int length = Math.Min(bytes.Length, LongestText);
        while (length < bytes.Length && (bytes[length] & 0xC0) == 0x80) length--;
        Write((ushort)length);
        Write(bytes, 0, length);
    }

    public void Point(Vector3 point)
    {
        Write(point.X);
        Write(point.Y);
        Write(-point.Z);
    }

    public void Turn(Quaternion turn)
    {
        Write(-turn.X);
        Write(-turn.Y);
        Write(turn.Z);
        Write(turn.W);
    }

    public void Size(Vector3 size)
    {
        Write(size.X);
        Write(size.Y);
        Write(size.Z);
    }

    public void Color(uint rgb)
    {
        Write((byte)(rgb >> 16));
        Write((byte)(rgb >> 8));
        Write((byte)rgb);
    }

    public byte[] ToArray() => ((MemoryStream)BaseStream).ToArray();
}
