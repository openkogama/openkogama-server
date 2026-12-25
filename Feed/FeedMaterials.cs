using OpenKogama.Game;
using OpenKogama.Physics;

namespace OpenKogama.Feed;

static class FeedMaterials
{
    [Flags]
    enum Look : byte
    {
        Solid = 0,
        Clear = 1,
        Liquid = 2,
        Glowing = 4,
        Breakable = 8,
        Worn = 16,
    }

    static readonly (string Key, uint Color, Look Look)[] Looks =
    [
        ("red.light", 0xB3342A, Look.Solid),
        ("red", 0x86251E, Look.Solid),
        ("red.dark", 0x5A0F08, Look.Solid),
        ("brown.light", 0xD9A86F, Look.Solid),
        ("purple.light", 0xA289AF, Look.Solid),
        ("blue.light", 0x3F95E2, Look.Solid),
        ("blue", 0x295797, Look.Solid),
        ("blue.dark", 0x002C64, Look.Solid),
        ("brown", 0xA04F04, Look.Solid),
        ("purple", 0x735E89, Look.Solid),
        ("green.light", 0x6D8315, Look.Solid),
        ("green", 0x4D5B08, Look.Solid),
        ("green.dark", 0x283802, Look.Solid),
        ("brown.dark", 0x652A05, Look.Solid),
        ("purple.dark", 0x42345A, Look.Solid),
        ("orange.light", 0xDA7C0C, Look.Solid),
        ("orange", 0xC05E00, Look.Solid),
        ("orange.dark", 0x9F3D00, Look.Solid),
        ("sand.light", 0xFDCE65, Look.Solid),
        ("sand", 0xB69043, Look.Solid),
        ("gray.light", 0xA8A8A5, Look.Solid),
        ("gray", 0x838283, Look.Solid),
        ("gray.dark", 0x585757, Look.Solid),
        ("black", 0x222222, Look.Solid),
        ("sand.dark", 0x746442, Look.Solid),
        ("ice", 0x7CC5ED, Look.Clear),
        ("lava", 0x332019, Look.Liquid | Look.Glowing),
        ("bounce", 0x60211A, Look.Solid),
        ("acid", 0xABDF00, Look.Liquid),
        ("climb", 0x838386, Look.Solid),
        ("brick", 0x784325, Look.Solid),
        ("wood", 0x705129, Look.Solid),
        ("paving", 0x4A565B, Look.Solid),
        ("concrete", 0x737171, Look.Solid),
        ("camouflage", 0x877A48, Look.Solid),
        ("paving.cracked", 0x31544A, Look.Solid),
        ("earth.cracked", 0x6C551A, Look.Solid),
        ("blocks.red", 0x631817, Look.Solid),
        ("blocks.yellow", 0xAA7D15, Look.Solid),
        ("arrow", 0x6B6C6B, Look.Solid),
        ("metal", 0x4D4743, Look.Solid),
        ("metal.rusty", 0x534D49, Look.Solid),
        ("mushroom", 0xE79898, Look.Solid),
        ("ice.black", 0x2C3953, Look.Solid),
        ("pink", 0xFC35A0, Look.Solid),
        ("grid.red", 0x400A06, Look.Glowing),
        ("grid.green", 0x212B1D, Look.Glowing),
        ("circuit", 0x123A54, Look.Solid),
        ("castle", 0x615757, Look.Solid),
        ("dots", 0x7AA769, Look.Solid),
        ("hazard", 0x757576, Look.Solid),
        ("slime", 0x43731D, Look.Liquid),
        ("wrapping", 0x830425, Look.Solid),
        ("wood.dark", 0x311C02, Look.Solid),
        ("bounce.super", 0x944304, Look.Solid),
        ("cloud", 0xCDE7EC, Look.Solid),
        ("crumbly.soft", 0x4F5818, Look.Solid),
        ("crumbly", 0xAF8A41, Look.Solid),
        ("crumbly.hard", 0x7F7D7E, Look.Solid),
        ("ice.cracked", 0xADDCF3, Look.Clear),
        ("cement.striped", 0x9A9893, Look.Solid),
        ("machinery", 0x5B5F63, Look.Solid),
        ("metal.embossed", 0x8A8C8E, Look.Solid),
        ("scrolling", 0x2F6FB0, Look.Solid),
        ("kill", 0xC81E1E, Look.Solid),
        ("heal", 0x3CC86E, Look.Solid),
        ("slow", 0x7A56B4, Look.Solid),
        ("speed", 0xE8B020, Look.Solid),
        ("crumble", 0x94785C, Look.Solid),
    ];

    // only bodies are made of these; who does not know them sees the last one instead
    static readonly (string Key, uint Color, string Instead)[] Skins =
    [
        ("skin.pale", 0xCDA896, "sand.light"),
        ("skin.light", 0xBE9582, "brown.light"),
        ("skin.olive", 0xAF8B72, "brown.light"),
        ("skin.tan", 0x9D7561, "brown.light"),
        ("skin.brown", 0x815F51, "brown"),
        ("skin.deep", 0x684C42, "brown.dark"),
        ("skin.dark", 0x4E3932, "brown.dark"),
        ("hair.black", 0x231E1C, "black"),
        ("hair.dark", 0x3C2D26, "wood.dark"),
        ("hair.brown", 0x5C4434, "brown.dark"),
        ("hair.light", 0x7D6048, "wood"),
        ("hair.blond", 0xAC8C62, "sand"),
        ("hair.fair", 0xC4A87C, "sand.light"),
        ("hair.ginger", 0x8E5030, "orange.dark"),
        ("hair.gray", 0x8C8882, "gray"),
        ("hair.white", 0xC6C2BA, "gray.light"),
        ("lips", 0xA86258, "brown"),
        ("lips.dark", 0x683832, "brown.dark"),
        ("cloth.navy", 0x2E3D59, "ice.black"),
        ("cloth.brown", 0x543824, "wood.dark"),
        ("cloth.tan", 0x966A3E, "wood"),
        ("hair.red", 0x8C2820, "red"),
        ("hair.pink", 0xC45484, "pink"),
    ];

    static readonly Lazy<byte[]> Table = new(Write);
    static readonly byte[] Known =
    [
        .. Enumerable.Range(0, Looks.Length).Select(id => (byte)id),
        .. Skins.Select(skin => (byte)Array.FindIndex(Looks, look => look.Key == skin.Instead)),
    ];

    public static byte Black { get; } = (byte)Array.FindIndex(Looks, look => look.Key == "black");

    public static bool Has(byte[] materials) => Array.TrueForAll(materials, material => material < Looks.Length);

    public static bool Wears(byte[] materials) => Array.TrueForAll(materials, material => material < Known.Length);

    // what everybody knows it as
    public static byte Common(byte material) => material < Known.Length ? Known[material] : material;

    public static byte[] Message => Table.Value;

    public static List<(string Name, object Value)> Choices { get; } = [.. Looks.Select((look, id) => (look.Key, (object)(byte)id))];

    static byte[] Write()
    {
        using var writer = new FeedWriter(FeedMessage.Materials);
        (string Key, uint Color, Look Look)[] all = [.. Looks, .. Skins.Select(skin => (skin.Key, skin.Color, Look.Worn))];
        writer.Write((byte)all.Length);
        for (int id = 0; id < all.Length; id++)
        {
            (string key, uint color, Look look) = all[id];
            MaterialPhysics physics = MaterialPhysics.For((byte)id);
            float toughness = AntiCheat.Tough((byte)id);
            (byte effect, float amount) = EffectOf(physics.Package);
            writer.Write((byte)id);
            writer.Text(key);
            writer.Color(color);
            writer.Write((byte)(toughness > 0f ? look | Look.Breakable : look));
            writer.Write(physics.Friction);
            writer.Write(physics.Bounciness);
            writer.Write(physics.Softness);
            writer.Write(physics.StaticFriction);
            writer.Write(toughness);
            writer.Write(effect);
            writer.Write(amount);
        }
        return writer.ToArray();
    }

    static (byte Effect, float Amount) EffectOf(ModifierPackageType package) => package switch
    {
        ModifierPackageType.Fire => (1, 10f),
        ModifierPackageType.Poison => (2, 25f),
        ModifierPackageType.Lethal or ModifierPackageType.InstantDeath => (3, 500f),
        ModifierPackageType.HealingMat => (4, 2f),
        ModifierPackageType.SlowMat => (5, 0.5f),
        ModifierPackageType.SpeedMat => (6, 3f),
        ModifierPackageType.WallJump => (7, 0f),
        ModifierPackageType.CrumbleMat => (8, 20f),
        ModifierPackageType.Sticky => (9, 0.03f),
        _ => (0, 0f),
    };
}
