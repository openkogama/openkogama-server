using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;

namespace OpenKogama.Handlers.Operations;

public sealed class RequestMaterials(Session session) : IOperationHandler
{
    public byte Code => (byte)OperationCode.RequestMaterials;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        if (session.For(peer) is Player player && request.Parameters.TryGetValue((byte)ParameterKey.ProfileID, out object? profile))
        {
            int claimed = Convert.ToInt32(profile);
            if (claimed != player.ProfileId && Access.MayClaim(claimed, peer.EndPoint.Address, player.Token))
            {
                player.ProfileId = claimed;
                player.DressedBodies.Clear();
            }
            else if (claimed != player.ProfileId)
                Console.WriteLine($"peer {peer.Id}: asked for profile {claimed} without a session for it, keeps profile {player.ProfileId}");
            session.LoadAvatar(player);
        }

        PhotonDictionary list = PhotonDictionary.Untyped();

        foreach (Material material in session.For(peer) is { } regama && peer.Translator is RegamaTranslator ? ClientContent.Regama(regama.RecentRegama, regama.DrawsStones) : ClientContent.Materials(peer, session.For(peer)?.Build))
        {
            PhotonDictionary entry = PhotonDictionary.Untyped();
            entry.Add((byte)DBQueryKey.MaterialName, material.Name);
            entry.Add((byte)DBQueryKey.MaterialDescription, material.Description);
            entry.Add((byte)DBQueryKey.MaterialPath, material.Path);
            entry.Add((byte)DBQueryKey.MaterialSound, material.Sound);
            entry.Add((byte)DBQueryKey.AvatarModifierPackageType, material.Modifier);
            entry.Add((byte)DBQueryKey.MaterialAnimatorTypeName, material.Animation);
            entry.Add((byte)DBQueryKey.MaterialUnlockPrice, material.PriceGold);
            entry.Add((byte)DBQueryKey.MaterialUnlockPriceSilver, material.PriceSilver);
            entry.Add((byte)DBQueryKey.MaterialUnlocked, true);
            entry.Add((byte)DBQueryKey.MaterialPhysicalProperties, material.Physical);
            list.Add(peer.Translator is RegamaTranslator ? RegamaTranslator.ToClient((byte)material.Id) : (byte)material.Id, entry);
        }

        OperationResponse response = new(request)
        {
            Parameters = { [(byte)ParameterKey.MaterialList] = list },
        };

        peer.Send(response);
        Console.WriteLine($"peer {peer.Id}: sent {list.Entries.Count} materials");
    }
}
