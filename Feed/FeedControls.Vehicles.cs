using System.Numerics;
using OpenKogama.Kogama;

namespace OpenKogama.Feed;

sealed partial class FeedControls
{
    const long AbandonedMs = 30_000;
    const long WreckMs = 3_000;

    readonly Dictionary<int, long> _abandoned = [];

    void Alight()
    {
        if (Vehicle is not int vehicle) return;
        ask(OperationCode.DetachWorldObjectFromVehicle, [(ParameterKey.WorldObjectID, me.PlayAvatar)]);
        _abandoned[vehicle] = Environment.TickCount64 + AbandonedMs;
    }

    void Drift(int id, Vector3 at, float yaw, bool still)
    {
        if (!_abandoned.ContainsKey(id) || Taken(id)) return;
        Move(id, new FeedPose(at, Vector3.Zero, yaw, 0f, FeedState.None), still ? TransformPackage.Stop : TransformPackage.Interpolate);
    }

    void Wreck(int id)
    {
        if (Vehicle != id && !_abandoned.ContainsKey(id) || session.World.Find(id) is null) return;
        ask(OperationCode.UpdateWorldObjectRunTimeData,
        [
            (ParameterKey.WorldObjectID, id),
            (ParameterKey.WorldObjectRunTimeData, new Dictionary<object, object?> { ["health"] = 0f, ["isDead"] = true }),
        ]);
        if (Vehicle == id) Alight();
        _abandoned[id] = Environment.TickCount64 + WreckMs;
    }

    void Clear(long now)
    {
        foreach (int id in _abandoned.Keys.ToList())
        {
            if (Taken(id)) _abandoned.Remove(id);
            else if (now >= _abandoned[id] && _abandoned.Remove(id)) ask(OperationCode.UnregisterWorldObject, [(ParameterKey.WorldObjectID, id)]);
        }
    }

    bool Taken(int vehicle) => session.World.Find(vehicle) is null || session.Players.Any(player => session.World.Find(player.PlayAvatar)?.ParentId == vehicle);
}
