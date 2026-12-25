using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class TriggerBox(Session session, bool entering) : IOperationHandler
{
    static readonly HashSet<WorldObjectType> Collectibles =
    [
        WorldObjectType.CollectibleItem, WorldObjectType.GamePoint, WorldObjectType.GamePointChest,
        WorldObjectType.PickupItemSpawner, WorldObjectType.PickupCubeGun, WorldObjectType.CollectTheItemCollectableInstance,
        WorldObjectType.PickupMeleeWeapon, WorldObjectType.PickupCostume, WorldObjectType.PickupCustomGun,
    ];

    static readonly HashSet<WorldObjectType> Pickups =
    [
        WorldObjectType.PickupItemSpawner, WorldObjectType.PickupCubeGun,
        WorldObjectType.PickupMeleeWeapon, WorldObjectType.PickupCostume, WorldObjectType.PickupCustomGun,
    ];

    public byte Code => (byte)(entering ? OperationCode.TriggerBoxEnter : OperationCode.TriggerBoxExit);

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        var ids = (int[])request[(byte)ParameterKey.WorldObjectID]!;
        int objectId = ids[0];
        int actor = peer.Id;

        WorldObject? obj = session.World.Find(objectId);
        Player? player = session.For(peer);
        if (obj is null || player is null) return;
        if (entering && Pickups.Contains(obj.Type) && !Plugins.PluginHost.PickingUp(session, player, obj, (int?)Pickup.ItemOf(obj))) return;
        if (entering && Collectibles.Contains(obj.Type)) Plugins.PluginHost.Collected(session, player, obj);

        switch (obj.Type)
        {
            case WorldObjectType.TriggerBox or WorldObjectType.PressurePlate or WorldObjectType.TriggerCube:
                bool moved = session.Triggers.Holds(objectId, actor) != entering;
                bool changed = entering ? session.Triggers.Enter(objectId, actor) : session.Triggers.Exit(objectId, actor);
                if (changed)
                {
                    Send(session, objectId, actor, entering);
                    session.Logic.Evaluate();
                }
                if (moved) Plugins.PluginHost.Triggered(session, player, obj, entering);
                break;

            case WorldObjectType.ShootableButton or WorldObjectType.UseLever:
                if (!session.Triggers.Switch(objectId, entering, Logic.StartsOn(obj))) break;
                Send(session, objectId, actor, entering);
                if (entering && obj.Type == WorldObjectType.ShootableButton) session.Logic.ReleaseLater(obj);
                session.Logic.Evaluate();
                Plugins.PluginHost.Triggered(session, player, obj, entering);
                break;

            case WorldObjectType.Teleporter:
                player.ReportsTeleporters = true;
                Plugins.PluginHost.Triggered(session, player, obj, entering);
                break;

            case WorldObjectType.GodzillaTrigger when ids.Length > 1:
                if (entering) Colossus.Enter(session, obj, ids[1]);
                else Colossus.Exit(session, obj, ids[1]);
                break;

            case WorldObjectType.CollectTheItemCollectableInstance when entering && ids.Length > 1:
                CollectTheItem.Pickup(session, obj, ids[1]);
                break;

            case WorldObjectType.CollectTheItemDropOff when entering && ids.Length > 1:
                CollectTheItem.DropOff(session, obj, ids[1]);
                break;

            case WorldObjectType.CollectTheItemDropOff:
                CollectTheItem.LeaveDropOff(session, obj);
                break;

            case WorldObjectType.CollectTheItemCollectableInstance:
                break;

            case WorldObjectType.CollectibleItem:
                if (entering) session.Round.Collect(player, obj);
                break;

            case WorldObjectType.GamePoint or WorldObjectType.GamePointChest:
                if (entering) session.GamePasses.Collect(player, obj);
                break;

            case WorldObjectType.PickupItemSpawner or WorldObjectType.PickupCubeGun
                or WorldObjectType.PickupMeleeWeapon or WorldObjectType.PickupCostume or WorldObjectType.PickupCustomGun:
                if (entering) Pickup.Take(session, player, obj, ids.Length > 1 ? ids[1] : player.PlayAvatar);
                break;

            default:
                Console.WriteLine($"peer {peer.Id}: trigger on {obj.Type} {objectId} not handled");
                break;
        }
    }

    public static void Send(Session session, int objectId, int actor, bool pressed) => session.Logic.Signal(objectId, actor, pressed);
}
