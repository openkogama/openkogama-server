using OpenKogama.Photon;

namespace OpenKogama.World;

public static class TintBox
{
    public const int RegamaType = 160;

    const string Color = "color", Tints = "tintRgb", Alpha = "alpha", Outline = "showOutline";
    static readonly float[] White = [1f, 1f, 1f, 1f];

    public static void Complete(WorldObject obj)
    {
        if (obj.Type != WorldObjectType.ModelTransparency) return;
        foreach ((object key, object? value) in Filled(obj.Data, []))
            if (!obj.Data.Exists(pair => pair.Key == (string)key))
                PackedData.Merge(obj.Data, new() { [key] = value });
    }

    public static void Edited(WorldObject? target, object? data)
    {
        if (target?.Type != WorldObjectType.ModelTransparency) return;
        Dictionary<object, object?>? entries = data switch
        {
            PhotonDictionary dictionary => dictionary.Entries,
            Dictionary<object, object?> table => table,
            _ => null,
        };
        if (entries is null) return;
        foreach ((object key, object? value) in Filled(target.Data, entries)) entries[key] = value;
    }

    static Dictionary<object, object?> Filled(List<(string Key, PackedType Type, object Value)> before, Dictionary<object, object?> changes)
    {
        object? Old(string key) => before.Find(pair => pair.Key == key).Value;

        float[]? oldColor = Old(Color) is float[] { Length: >= 4 } known ? known : null;
        float[]? newColor = changes.GetValueOrDefault(Color) is float[] { Length: >= 4 } chosen ? chosen : null;
        float alpha = newColor?[3] ?? changes.GetValueOrDefault(Alpha) as float? ?? oldColor?[3] ?? Old(Alpha) as float? ?? 1f;
        float[] color = newColor ?? oldColor ?? White;

        return new()
        {
            [Color] = new[] { color[0], color[1], color[2], alpha },
            [Tints] = changes.GetValueOrDefault(Tints) as bool? ?? Old(Tints) as bool? ?? (newColor ?? oldColor) is not null,
            [Alpha] = alpha,
            [Outline] = changes.GetValueOrDefault(Outline) as bool? ?? Old(Outline) as bool? ?? true,
        };
    }
}
