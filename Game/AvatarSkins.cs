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
        GameWorld world = session.World;
        int body = session.BodyOf(player.PlayAvatar);
        if (Avatar.Children(world, body) is not { } children) return false;

        int avatar = Stores.Profiles.ActiveAvatar(player.ProfileId);
        List<AvatarPart> parts = skin is null
            ? Own(avatar)
            : AntiCheat.AvatarParts([.. skin.Parts.Select(part => new AvatarPart { Bone = part.Bone, Scale = part.Scale, Cubes = part.Cubes })]);
        List<WornAccessory> worn = AntiCheat.WornAccessories(skin is null
            ? Stores.Profiles.Accessories(avatar)
            : [.. (skin.Accessories ?? []).Select(item => new WornAccessory(item.Item, item.Slot, item.Offset, item.Scale))]);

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

        Console.WriteLine(skin is null ? $"peer {player.Peer.Id}: back in their own avatar" : $"peer {player.Peer.Id}: wears a plugin skin");
        return true;
    }

    public static List<AvatarPart> Own(int avatar)
    {
        List<AvatarPart> saved = Stores.Profiles.AvatarParts(avatar) ?? [];
        return [.. Avatar.Parts.Select(part => saved.Find(own => own.Bone == part.Bone && CubeModel.FromBytes(own.CubeData).Count > 0) ?? part)];
    }
}
