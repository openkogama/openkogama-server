using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.Storage;
using OpenKogama.World;

namespace OpenKogama.Game;

public static class AvatarSkins
{
    public static bool Wear(Session session, Player player, Api.AvatarSkin? skin)
    {
        if (skin is not null && !AvatarFiles.Valid(skin)) return false;
        int avatar = Stores.Profiles.ActiveAvatar(player.ProfileId);
        bool worn = skin is null
            ? Reshape(session, player, player.PlayAvatar, Own(player, avatar), player.Guise is null ? Stores.Profiles.Accessories(avatar) : [])
            : Reshape(session, player, player.PlayAvatar, AntiCheat.AvatarParts([.. skin.Parts.Select(part => new AvatarPart { Bone = part.Bone, Scale = part.Scale, Cubes = part.Cubes })]),
                [.. (skin.Accessories ?? []).Select(item => new WornAccessory(item.Item, item.Slot, item.Offset, item.Scale))]);
        if (!worn) return false;
        player.Skinned = skin is not null;
        foreach (Player viewer in session.Players) viewer.Feed?.Redress(player.Actor);
        Console.WriteLine(skin is null ? $"peer {player.Peer.Id}: back in their own avatar" : $"peer {player.Peer.Id}: wears a plugin skin");
        return true;
    }

    public static void Wear(Session session, Player player, Feed.FeedGuise? guise)
    {
        player.Guise = guise;
        if (player.Skinned) return;
        int avatar = Stores.Profiles.ActiveAvatar(player.ProfileId);
        foreach (int role in new[] { player.AvatarId, player.BuildAvatarId })
            if (role >= 0) Reshape(session, player, role, Own(player, avatar), guise is null ? Stores.Profiles.Accessories(avatar) : []);
        foreach (Player viewer in session.Players) viewer.Feed?.Redress(player.Actor);
    }

    static bool Reshape(Session session, Player player, int role, List<AvatarPart> parts, List<WornAccessory> accessories)
    {
        GameWorld world = session.World;
        int body = session.BodyOf(role);
        if (Avatar.Children(world, body) is not { } children) return false;
        List<WornAccessory> worn = AntiCheat.WornAccessories(accessories);

        HashSet<int> mine = [.. children.Select(child => (int)child.Value)];
        HashSet<int> used = [.. world.ToSnapshot().Objects.Where(obj => !mine.Contains(obj.Id)).Select(obj => obj.PrototypeId).OfType<int>()];

        var reshapes = new List<(int Part, Prototype Prototype, byte[] Changes)>();
        foreach (AvatarPart part in parts)
        {
            if (children.Find(child => child.Key == part.Bone).Value is not int partId) continue;
            if (world.Find(partId)?.PrototypeId is not int prototypeId || world.FindPrototype(prototypeId) is not { } prototype) return false;
            if (session.AvatarPrototypes.Contains(prototypeId) || used.Contains(prototypeId) || prototype.Scale != part.Scale) return false;
            reshapes.Add((partId, prototype, prototype.Cubes.ChangesTo(CubeModel.FromBytes(part.CubeData))));
        }

        Player[] viewers = [.. session.Players.Where(other => other.InWorld && (other == player || other.Saw(player.Actor)))];
        Player[] builders = [.. viewers.Where(other => other != player && other.Mode == GameMode.Edit)];
        foreach ((int partId, _, _) in reshapes)
        {
            var unowned = new EventData((byte)EventCode.TransferOwnership)
            {
                Parameters =
                {
                    [(byte)ParameterKey.WorldObjectID] = partId,
                    [(byte)ParameterKey.OwnerActorNr] = 0,
                    [(byte)ParameterKey.FinalizeTransform] = false,
                },
            };
            foreach (Player builder in builders)
                builder.Peer.Send(unowned);
        }

        foreach ((_, Prototype prototype, byte[] changes) in reshapes)
        {
            if (changes.Length == 0) continue;
            prototype.Cubes.Apply(changes);
            var update = new EventData((byte)EventCode.UpdatePrototype)
            {
                Parameters =
                {
                    [(byte)ParameterKey.WorldInventoryID] = prototype.Id,
                    [(byte)ParameterKey.WorldInventoryData] = changes,
                },
            };
            foreach (Player viewer in viewers)
                viewer.Peer.Send(update);
        }

        Accessories.Change(session, body, entries =>
        {
            entries.Clear();
            foreach (WornAccessory item in worn)
                if (StreamingAssets.Find(item.Item) is { } asset)
                    entries.Add(Accessories.Entry(asset, item.Slot, item.Offset, item.Scale));
        });
        return true;
    }

    public static List<AvatarPart> Own(Player player, int avatar)
    {
        if (player.Guise is { } guise) return guise.Parts;
        List<AvatarPart> saved = Stores.Profiles.AvatarParts(avatar) ?? [];
        return [.. Avatar.Parts.Select(part => saved.Find(own => own.Bone == part.Bone && CubeModel.FromBytes(own.CubeData).Count > 0) ?? part)];
    }
}
