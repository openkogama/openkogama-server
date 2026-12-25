using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView(Session session, Player me, FeedSelf self, Action<byte[]> send)
{
    GameStateType _round = session.Round.State;

    public void Open(Snapshot world, HashSet<int> unpowered)
    {
        _unpowered = unpowered;
        Welcome();
        send(FeedMaterials.Message);
        if (Building) Catalogue();
        Add(world);
        if (Building) Wires(true);
        Broke(world.RuntimeEvents);
        Sky();
        Meet();
        Vitals();
        Tell();
    }

    public void Translate(EventData data)
    {
        switch ((EventCode)data.Code)
        {
            case EventCode.Join:
                Arrived(data);
                break;

            case EventCode.Leave:
                Left(Number(data, ParameterKey.ActorNr));
                break;

            case EventCode.SetTeam:
                Teamed(Number(data, ParameterKey.ActorNr), Number(data, ParameterKey.TeamID));
                break;

            case EventCode.AddTeam or EventCode.RemoveTeam:
                foreach ((int actor, Other other) in _others) Joined(actor, other);
                break;

            case EventCode.SetActiveSpawnRole:
                Role(Number(data, ParameterKey.ActorNr), Number(data, ParameterKey.Id));
                break;

            case EventCode.UpdateWorldObject when Owner(Number(data, ParameterKey.WorldObjectID)) is (int actor, Other other):
                Moved(actor, other, data);
                break;

            case EventCode.UpdateWorldObjectRunTimeData when Owner(Number(data, ParameterKey.WorldObjectID)) is (int actor, Other other):
                Changed(actor, other, Number(data, ParameterKey.WorldObjectID), Table(data, ParameterKey.WorldObjectRunTimeData));
                break;

            case EventCode.UpdateWorldObjectRunTimeData when Table(data, ParameterKey.WorldObjectRunTimeData).GetValueOrDefault("isDead") is true:
                Wrecked(Number(data, ParameterKey.WorldObjectID));
                break;

            case EventCode.UpdateWorldObject:
                Glide(Number(data, ParameterKey.WorldObjectID), data);
                break;

            case EventCode.TransferOwnership when data[(byte)ParameterKey.FinalizeTransform] is true || Building && Number(data, ParameterKey.OwnerActorNr) == 0:
                Settled(Number(data, ParameterKey.WorldObjectID));
                break;

            case EventCode.GetGameBatch when data[(byte)ParameterKey.Data] is byte[] batch && data[(byte)ParameterKey.QueryType] is (byte)QueryType.AddToGameWorld:
                Snapshot added = WorldSerializer.Read(batch, events: true);
                if (added.Objects.Count > 0 && Number(data, ParameterKey.ActorNr) == me.Actor) Fresh ??= added.Objects[0].Id;
                Add(added);
                if (Building) Wires(false);
                break;

            case EventCode.CloneWorldObjectTree when data[(byte)ParameterKey.WorldObjectIDs] is int[] { Length: 2 } cloned:
                Add(session.World.SubtreeSnapshot(cloned[1]));
                if (Building) Wires(false);
                break;

            case EventCode.UnregisterWorldObject:
                Gone(Number(data, ParameterKey.WorldObjectID));
                break;

            case EventCode.UpdateWorldObjectData or EventCode.UpdateWorldObjectDataPartial or EventCode.RemoveWorldObjectDataPartial:
                Changed(Number(data, ParameterKey.WorldObjectID), data);
                break;

            case EventCode.UpdatePrototype when data[(byte)ParameterKey.WorldInventoryData] is byte[] changes:
                Edited(Number(data, ParameterKey.WorldInventoryID), changes);
                break;

            case EventCode.UpdatePrototypeScale:
                Scaled(Number(data, ParameterKey.WorldInventoryID));
                break;

            case EventCode.WoUniquePrototype:
                Refresh(Number(data, ParameterKey.WorldObjectID));
                break;

            case EventCode.TransferWorldObjectsToGroup when data[(byte)ParameterKey.WorldObjectIDs] is int[] grouped:
                foreach (int id in grouped) Refresh(id);
                break;

            case EventCode.Ungroup:
                Ungrouped(Number(data, ParameterKey.WorldObjectID));
                break;

            case EventCode.AddObjectLink or EventCode.RemoveObjectLink:
                Linked();
                if (Building) Wires(false);
                break;

            case EventCode.AddLink or EventCode.RemoveLink when Building:
                Wires(false);
                break;

            case EventCode.SpawnVehicleWithDriver:
                Seated(data, SpawnedVehicle);
                Vacated(data);
                break;

            case EventCode.AttachWorldObjectToSeat:
                Seated(data, SeatedVehicle);
                break;

            case EventCode.DetachWorldObjectFromVehicle:
                Unseated(Number(data, ParameterKey.WorldObjectID));
                break;

            case EventCode.CountingCubeUpdateEvent:
                Refresh(Number(data, ParameterKey.WorldObjectID));
                break;

            case EventCode.PickupItemStateChange:
                Picked(Number(data, ParameterKey.WorldObjectID), Number(data, ParameterKey.PickupItemState) == (int)PickupItemState.Listening);
                break;

            case EventCode.CollectiblePickedUp when Number(data, ParameterKey.ActorNr) == me.Actor:
                Picked(Number(data, ParameterKey.WorldObjectID), false);
                break;

            case EventCode.RuntimeEvent when data[(byte)ParameterKey.Data] is byte[] { Length: > 0 } broken:
                Blown(broken);
                break;

            case EventCode.ResetTerrain:
                Mended();
                break;

            case EventCode.GameStateChange:
                Round((GameStateType)Number(data, ParameterKey.GameStateType));
                break;

            case EventCode.UpdateGameStat:
                Scored(Number(data, ParameterKey.ActorNr), Number(data, ParameterKey.TeamID), data[(byte)ParameterKey.StatCounterType]);
                break;

            case EventCode.PostGameMsg when Number(data, ParameterKey.GameMsgType) == FeedControls.AvatarKilled:
                Died(Table(data, ParameterKey.GameMsgData));
                break;

            case EventCode.UpdateLineOfFire when Owner(Number(data, ParameterKey.WorldObjectID)) is (int aimer, Other aiming) && aimer != me.Actor:
                aiming.Aim = new Vector3(Convert.ToSingle(data[(byte)ParameterKey.CamDirX]), Convert.ToSingle(data[(byte)ParameterKey.CamDirY]), Convert.ToSingle(data[(byte)ParameterKey.CamDirZ]));
                if (aiming.Firing) Firing(aimer, aiming, true);
                break;

            case EventCode.PostGameMsg:
                Line(Number(data, ParameterKey.GameMsgType), Table(data, ParameterKey.GameMsgData));
                break;

            case EventCode.NotificationEvent:
                Notified(Number(data, ParameterKey.NotificationType), Table(data, ParameterKey.NotificationData));
                break;
        }
    }

    void Round(GameStateType state)
    {
        if (state == GameStateType.Round && _round != GameStateType.Round) Restarted();
        _round = state;
        Told();
    }

    void Welcome()
    {
        (Vector3 feet, float yaw) = Spawn();
        self.Expect(feet);
        using var writer = new FeedWriter(FeedMessage.Welcome);
        writer.Write((ushort)FeedServer.Protocol);
        writer.Write(me.Actor);
        writer.Write(me.Mode == GameMode.Edit);
        writer.Text(session.Name);
        writer.Write(session.World.FindFirst(WorldObjectType.GravityCube) is { } gravity
            ? FeedThings.Number(gravity.Data, "gravity", Physics.CollisionWorld.DefaultGravity) : Physics.CollisionWorld.DefaultGravity);
        writer.Point(feet);
        writer.Write(yaw);
        writer.Write(session.Floor);
        writer.Write(session.World.FindFirst(WorldObjectType.CameraSettings) is { } camera ? FeedThings.Number(camera.Data, "distanceToAvatar", 0f) : 0f);
        send(writer.ToArray());
    }

    (Vector3 Feet, float Yaw) Spawn()
    {
        foreach ((int creator, int role) in me.ClassAvatars)
            if (role == me.ActiveSpawnRole && session.World.Find(creator) is not null) return Standing(creator);

        WorldObject[] points = [.. FeedThings.SpawnTypes.SelectMany(session.World.FindAll)];
        WorldObject[] classes = [.. session.World.FindAll(WorldObjectType.AvatarSpawnRoleCreator)];
        WorldObject[] own = [.. points.Where(spawn => FeedThings.TeamOf(spawn) == me.Team)];
        if (own.Length == 0) own = [.. classes.Where(spawn => FeedThings.TeamOf(spawn) == me.Team && FeedThings.Number(spawn.Data, "RequiredRank", 0f) <= 0f)];
        if (own.Length == 0) own = points.Length > 0 ? points : classes;
        return own.Length > 0 ? Standing(own[Random.Shared.Next(own.Length)].Id) : (FeedThings.ToVector(session.World.Spawn), 0f);
    }

    (Vector3 Feet, float Yaw) Standing(int id)
    {
        Matrix4x4 place = session.World.WorldMatrix(id);
        Vector3 forward = Vector3.TransformNormal(Vector3.UnitZ, place);
        return (place.Translation, -MathF.Atan2(forward.X, forward.Z));
    }
}
