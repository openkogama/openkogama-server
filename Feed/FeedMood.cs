namespace OpenKogama.Feed;

sealed record FeedMood
{
    const float NoonHours = 15.2f;
    const float LongestDay = 1440f;
    const float FarthestHaze = 10000f;

    public uint Top { get; init; } = 0x4D8AD6;
    public uint Horizon { get; init; } = 0xB8D9F2;
    public float HazeFrom { get; init; } = 90f;
    public float HazeTo { get; init; } = 700f;
    public float Hours { get; init; } = NoonHours;
    public float Sun { get; init; } = 0.75f;
    public float Shade { get; init; } = 1.1f;
    public float Inside { get; init; } = 0.7f;
    public uint Light { get; init; } = 0xFFFFFF;
    public float Clouds { get; init; } = 0.32f;
    public float Colours { get; init; } = 1f;
    public float Contrast { get; init; } = -0.2f;
    public float Seen { get; init; } = 0.3f;
    public float Haze { get; init; } = 0.75f;
    public float Day { get; init; }

    public static FeedMood Read(FeedReader reader) => new()
    {
        Top = Rgb(reader),
        Horizon = Rgb(reader),
        HazeFrom = Within(reader, 0f, FarthestHaze),
        HazeTo = Within(reader, 0f, FarthestHaze),
        Hours = Within(reader, 0f, 24f),
        Sun = Within(reader, 0f, 3f),
        Shade = Within(reader, 0f, 3f),
        Inside = Within(reader, 0f, 1f),
        Light = Rgb(reader),
        Clouds = Within(reader, 0f, 1f),
        Colours = Within(reader, 0f, 2f),
        Contrast = Within(reader, -0.5f, 1f),
        Seen = Within(reader, 0f, 1f),
        Haze = Within(reader, 0f, 1f),
        Day = Within(reader, 0f, LongestDay),
    };

    public static FeedMood? Kept(byte[]? data) => data is null ? null : Read(new FeedReader(data));

    public byte[] ToArray()
    {
        using var writer = new FeedWriter();
        WriteSky(writer);
        WriteLight(writer);
        return writer.ToArray();
    }

    public void WriteSky(FeedWriter writer)
    {
        writer.Color(Top);
        writer.Color(Horizon);
        writer.Write(HazeFrom);
        writer.Write(HazeTo);
        writer.Write(MathF.Round(Hours, 2));
    }

    public void WriteLight(FeedWriter writer)
    {
        writer.Write(Sun);
        writer.Write(Shade);
        writer.Write(Inside);
        writer.Color(Light);
        writer.Write(Clouds);
        writer.Write(Colours);
        writer.Write(Contrast);
        writer.Write(Seen);
        writer.Write(Haze);
        writer.Write(Day);
    }

    public FeedMood After(long milliseconds) => Day <= 0f ? this : this with { Hours = (float)((Hours + 24.0 * milliseconds / (Day * 60_000.0)) % 24.0) };

    static uint Rgb(FeedReader reader) => (uint)(reader.Byte() << 16 | reader.Byte() << 8 | reader.Byte());

    static float Within(FeedReader reader, float least, float most) => Math.Clamp(reader.Single(), least, most);
}
