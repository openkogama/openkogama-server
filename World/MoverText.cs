using System.Globalization;
using OpenKogama.Photon;

namespace OpenKogama.World;

// The game keeps the directions of movers as text and reads it with the number format of the player's computer, so "0.5 0 3"
// breaks it where the decimal sign is a comma. "5E-1 0 3" is the same everywhere.
public static class MoverText
{
    static readonly HashSet<string> Keys = ["Velocity", "Rotation", "AngularDirection"];

    public static string Portable(string key, string text)
    {
        if (!Keys.Contains(key) || text.IndexOfAny(['.', ',']) < 0) return text;
        string[] parts = text.Split(' ');
        if (parts.Length != 3) return text;
        for (int i = 0; i < parts.Length; i++)
        {
            if (!float.TryParse(parts[i].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float number) || !float.IsFinite(number)) return text;
            parts[i] = Portable(number);
        }
        return string.Join(' ', parts);
    }

    static string Portable(float number)
    {
        string text = number.ToString(CultureInfo.InvariantCulture);
        int e = text.IndexOf('E');
        int exponent = e < 0 ? 0 : int.Parse(text[(e + 1)..], CultureInfo.InvariantCulture);
        string digits = e < 0 ? text : text[..e];
        int point = digits.IndexOf('.');
        if (point >= 0)
        {
            exponent -= digits.Length - point - 1;
            digits = long.Parse(digits.Remove(point, 1), CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        }
        return exponent == 0 ? digits : $"{digits}E{exponent}";
    }

    public static void Edited(object? data)
    {
        Dictionary<object, object?>? entries = data switch
        {
            PhotonDictionary dictionary => dictionary.Entries,
            Dictionary<object, object?> table => table,
            _ => null,
        };
        foreach ((object key, object? value) in entries?.ToArray() ?? [])
        {
            if (value is string text) entries![key] = Portable(key.ToString()!, text);
            else Edited(value);
        }
    }

    public static byte[] Item(byte[] data)
    {
        if (data.AsSpan().IndexOf("Velocity"u8) < 0 && data.AsSpan().IndexOf("AngularDirection"u8) < 0) return data;
        try
        {
            return WorldSerializer.Write(WorldSerializer.Read(data, runtime: false), runtime: false);
        }
        catch (Exception error) when (error is FormatException or EndOfStreamException or ArgumentException or InvalidDataException or NotSupportedException)
        {
            return data;
        }
    }
}
