using System.Globalization;
using System.Text.RegularExpressions;
using OpenKogama.World;

namespace OpenKogama.Feed;

using Pairs = List<(string Key, PackedType Type, object Value)>;

static partial class FeedTexts
{
    const float LetterHeight = 1.625f;
    const float OldLetterSize = 16.25f;
    const float OldLargest = 500f;
    const float Largest = 10000f;
    const int LeftRows = 1 << 6;

    [GeneratedRegex(@"<\s*size\s*=\s*(?:[""']\s*)?([0-9]+(?:\.[0-9]+)?)\s*(?:[""']\s*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex BareSize();

    [GeneratedRegex("<[^<>]*>")]
    private static partial Regex Marks();

    public static string Sizes(WorldObject obj, string text, float size)
    {
        bool newer = FeedThings.Value(obj.Data, "version") is int version && version != 1;
        return BareSize().Replace(text, match =>
        {
            float told = float.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            float share = newer ? told / (LetterHeight * size) : MathF.Min(told, OldLargest) / OldLetterSize;
            return string.Create(CultureInfo.InvariantCulture, $"<size={MathF.Min(share * 100f, Largest):0.#}%>");
        });
    }

    static bool StartsRowsLeft(WorldObject obj, string text) =>
        !TextEras.IsVersion2(obj) || FeedThings.Value(obj.Data, "background") is not true && text.Contains('\n') && Marks().Replace(text, "").Split('\n').Any(Indented);

    static bool Indented(string row) => row.TrimStart('\r') is [' ', ' ', ..] && row.AsSpan().Trim().Length > 0;

    public static void Looks(FeedWriter writer, WorldObject obj, string text)
    {
        Pairs data = obj.Data;
        string[] flags = ["billboard", "textItalic", "textUnderscored", "textOutline", "background", "backgroundOutline"];
        int told = flags.Select((key, bit) => FeedThings.Value(data, key) is true ? 1 << bit : 0).Sum();
        writer.Write((byte)(StartsRowsLeft(obj, text) ? told | LeftRows : told));
        writer.Write(Alpha(FeedThings.Value(data, "textColor"), 1f));
        writer.Write(FeedThings.Number(data, "textThickness", 0f));
        Shade(writer, FeedThings.Value(data, "textOutlineColor"), 0x000000, 1f);
        writer.Write(FeedThings.Number(data, "textOutlineThickness", 0.1f));
        Shade(writer, FeedThings.Value(data, "backgroundColor"), 0x000000, 0.5f);
        writer.Write(FeedThings.Number(data, "backgroundWidth", 30f));
        writer.Write(FeedThings.Number(data, "backgroundRadius", 10f) / 10f);
        Shade(writer, FeedThings.Value(data, "backgroundOutlineColor"), 0xFFFFFF, 0.5f);
        writer.Write(FeedThings.Number(data, "backgroundOutlineThickness", 2f) / 10f);
    }

    static void Shade(FeedWriter writer, object? color, uint fallback, float alpha)
    {
        writer.Color(FeedThings.Rgb(color) ?? fallback);
        writer.Write(Alpha(color, alpha));
    }

    static byte Alpha(object? color, float fallback) =>
        (byte)MathF.Round(Math.Clamp(color is float[] { Length: >= 4 } channels ? channels[3] : fallback, 0f, 1f) * byte.MaxValue);
}
