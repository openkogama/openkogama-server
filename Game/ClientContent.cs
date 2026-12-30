using OpenKogama.Kogama.Protocols;
using OpenKogama.Photon;

namespace OpenKogama.Game;

public static class ClientContent
{
    const int InstantDeath = 6;

    public static StreamingAssetCatalog Streaming(PhotonPeer peer, Player? player) =>
        player?.Regama == true ? StreamingAssets.Regama : Streaming(peer, player?.Build);

    static StreamingAssetCatalog Streaming(PhotonPeer peer, string? build) =>
        peer.Translator is not LegacyTranslator && build is not null && BundleSets.For(build) is string set
            ? StreamingAssets.ForSet(set)
            : StreamingAssets.For(Rule(peer)?.Streaming ?? "2015");

    static readonly (Version Since, int[] Ids)[] AddedMaterials = [(new(1, 30), [59]), (new(2, 30, 4), [60, 61, 62]), (new(2, 30, 11, 1125), [63, 64, 65, 66, 67, 68])];

    public static IEnumerable<Material> Materials(PhotonPeer peer, string? build)
    {
        ProtocolTable.ContentRule? rule = Rule(peer);
        IEnumerable<Material> materials = rule?.Materials is int count ? Game.Materials.For("2015").Take(count) : Game.Materials.For("2015");
        if (peer.Translator is not LegacyTranslator && Version.TryParse(build, out Version? client))
        {
            var added = AddedMaterials.Where(entry => client >= entry.Since).SelectMany(entry => entry.Ids).ToHashSet();
            materials = materials.Concat(Game.Materials.For("2025").Where(material => added.Contains(material.Id)));
        }
        return rule?.MaterialPaths is { } paths
            ? materials.Select(material => paths.TryGetValue(material.Id, out string? path) ? material.WithPath(path) : material)
            : materials;
    }

    // Releases of Regama without a texture get the closest one they have.
    static readonly Dictionary<int, string> OlderStones = new() { [71] = "Cube/Materials/Pavement00", [72] = "Cube/Materials/Pavement02" };

    public static IEnumerable<Material> Regama(bool recent, bool stones) =>
        Game.Materials.For("2015").Concat(Game.Materials.For("regama").Select(material =>
            !recent && material.Modifier == InstantDeath ? material.AsLava()
            : !stones && OlderStones.TryGetValue(material.Id, out string? older) ? material.WithPath(older)
            : material));

    static ProtocolTable.ContentRule? Rule(PhotonPeer peer) => (peer.Translator as LegacyTranslator)?.Content;
}
