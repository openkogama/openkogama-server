using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedControls
{
    const WorldObjectType Checkpoint = (WorldObjectType)55;
    const WorldObjectType TimeFlag = (WorldObjectType)180;
    const byte Driver = 0;
    const byte Spawner = 1;
    const byte Seated = 4;
    const byte FirstSeat = 0;
    const string Health = "health";

    int? _arrived;

    int? Vehicle => session.World.Find(me.PlayAvatar) is { } avatar && session.World.Find(avatar.ParentId) is { } parent && Vehicles.Types.Contains(parent.Type) ? parent.Id : null;

    bool Barred(WorldObject obj) =>
        obj.Data.Find(pair => pair.Key == "team").Value is int team && session.Teams.Active.Count > 1 && Enum.IsDefined((Team)team) && team != (int)me.Team
        || FeedThings.Number(obj.Data, "levelAmount", 0f) > me.Level
        || FeedThings.PriceOf(obj) > 0f || FeedThings.Number(obj.Data, "RequiredRank", 0f) > 0f;

    void Touch(int id, bool inside)
    {
        if (session.World.Find(id) is not { } obj) return;
        if (!inside && _arrived == id) _arrived = null;
        else if (inside && (_dead || Barred(obj))) return;
        switch (obj.Type)
        {
            case WorldObjectType.PressurePlate or WorldObjectType.TriggerCube or WorldObjectType.TriggerBox or WorldObjectType.CollectTheItemDropOff:
                Trigger(id, inside);
                break;

            case WorldObjectType.Teleporter:
                Trigger(id, inside);
                if (inside && _arrived != id && !session.Logic.Unpowered().Contains(id)) Through(obj);
                break;

            case Checkpoint when inside && self.Checkpoint != id:
                self.Checkpoint = id;
                Heal();
                break;
        }
    }

    void Trigger(int id, bool inside) =>
        ask(inside ? OperationCode.TriggerBoxEnter : OperationCode.TriggerBoxExit, [(ParameterKey.WorldObjectID, new[] { id, me.PlayAvatar })]);

    void Through(WorldObject pad)
    {
        if (session.World.FindAll(WorldObjectType.Teleporter).Find(other => other.ParentId == pad.ParentId && other.Id != pad.Id) is not { } exit) return;
        _arrived = exit.Id;
        Vector3 feet = session.World.WorldMatrix(exit.Id).Translation;
        float yaw = self.Pose?.Yaw ?? 0f;
        show(view => view.Place(feet, yaw, FeedPlace.Teleport));
    }

    void Heal()
    {
        if (_dead || self.Health >= self.FullHealth) return;
        self.Health = self.FullHealth;
        Change(new() { ["health"] = self.Health });
        show(view => view.Vitals());
    }

    void Take(int id)
    {
        if (_dead || session.World.Find(id) is not { } obj || FeedThings.PickupOf(obj) is not string pickup || Barred(obj) || !session.PickupReady(id)) return;
        if (pickup == Health) Heal();
        Drink(obj);
        if (!FeedThings.IsCoin(obj)) Trigger(id, true);
        if (FeedThings.TakenOnce(obj)) show(view => view.Picked(id, false));
    }

    void Finish(int id)
    {
        if (_dead || session.World.Find(id) is not { } flag || Barred(flag)) return;
        if (flag.Type == WorldObjectType.Flag) ask(OperationCode.ReportCaptureFlag, []);
        else if (flag.Type == TimeFlag) ask(OperationCode.ReportReachedTimeAttackFlag, []);
    }

    void Use(int id)
    {
        if (_dead) return;
        if (id == 0)
        {
            Become(0);
            return;
        }
        if (session.World.Find(id) is not { } obj) return;
        if (Vehicle == id)
        {
            Alight();
            return;
        }
        if (Vehicles.Types.Contains(obj.Type) && session.World.Find(obj.ParentId) is { } holder && FeedThings.IsStand(holder)) obj = holder;
        if (Barred(obj)) return;
        switch (obj.Type)
        {
            case WorldObjectType.ShootableButton:
                ask(OperationCode.LogicActivateRequest, [(ParameterKey.WorldObjectID, id), (ParameterKey.IsFiring, true)]);
                break;

            case WorldObjectType.UseLever:
                ask(OperationCode.LogicActivateRequest, [(ParameterKey.WorldObjectID, id), (ParameterKey.IsFiring, !session.Triggers.IsOn(id, Logic.StartsOn(obj)))]);
                break;

            case WorldObjectType.Door when Doors.Usable(obj):
                ask(OperationCode.LogicActivateRequest, [(ParameterKey.WorldObjectID, id), (ParameterKey.IsFiring, !session.Doors.IsOpen(obj))]);
                break;

            case WorldObjectType.AvatarSpawnRoleCreator:
                Become(id);
                break;

            case WorldObjectType.WorldObjectSpawnerVehicle when Vehicle is null && session.PickupReady(obj.Id):
                Board(OperationCode.SpawnVehicleWithDriver, Spawner, obj.Id);
                break;

            case WorldObjectType type when Vehicle is null && Vehicles.Types.Contains(type) && !Taken(obj.Id):
                Board(OperationCode.AttachWorldObjectToSeat, Seated, obj.Id);
                break;
        }
    }

    void Become(int creator)
    {
        if (Vehicle is not null) Alight();
        if (creator != 0) ask(OperationCode.CreateSpawnRole, [(ParameterKey.WorldObjectID, creator)]);
        else if (me.ActiveSpawnRole != me.AvatarId) ask(OperationCode.SetActiveSpawnRole, [(ParameterKey.Id, me.AvatarId)]);
        show(view => view.Place(FeedPlace.Spawn));
    }

    void Board(OperationCode code, byte key, int id) =>
        ask(code, [(ParameterKey.WorldObjectIDs, new Dictionary<object, object?> { [Driver] = me.PlayAvatar, [key] = id }), (ParameterKey.SeatID, FirstSeat)]);

    void Edit(FeedReader message)
    {
        (int model, byte[] changes) = FeedModels.Read(message);
        var cells = CubeModel.Changes(changes);
        if (cells.Exists(cell => cell.Cube is { } cube && !FeedMaterials.Has(CubeModel.Materials(cube)))) return;
        if (me.Mode == GameMode.Edit)
        {
            ask(OperationCode.UpdatePrototype, [(ParameterKey.WorldInventoryID, model), (ParameterKey.WorldInventoryData, changes)]);
            show(view => view.Correct(model, cells));
            return;
        }
        if (session.World.FindFirst(WorldObjectType.CubeModelTerrainFineGrained)?.PrototypeId != model) return;
        foreach (var cell in cells.Where(cell => cell.Action == CubeAction.Deleted))
            ask(OperationCode.RuntimeEvent, [(ParameterKey.Data, TerrainEvents.At(TerrainEvents.CubeRemove, cell.X, cell.Y, cell.Z))]);
    }
}
