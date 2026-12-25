using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedControls
{
    const float EyeHeight = 1.5f;
    const float EyeReach = 3f;
    const long EarlyMs = 60;
    const long PulseMs = 100;
    // the older clients look at the network every 83 to 100 ms: what goes on and off between two looks never was
    const long LookMs = 84;
    const float Quick = 0.3f;
    const byte BlastBreaks = 3;
    const byte SwingBreaks = 15;
    const string Hurts = "hit";

    long _readyAt;
    long _firingUntil;
    bool _firing;

    void Fire(Vector3 from, Vector3 direction, int seen, float charged)
    {
        long now = Environment.TickCount64;
        if (_dead || self.Arm is not { } arm || self.Pose is not { } pose || direction.LengthSquared() < 1e-6f) return;
        if (now < _readyAt - EarlyMs || arm.Runs && self.Rounds <= 0) return;
        charged = Math.Clamp(charged, 0f, 1f);
        if (arm.Charge > 0f && !arm.Early && charged < 1f) return;
        _readyAt = Math.Max(_readyAt, now - EarlyMs) + (long)((arm.Weapon.Interval + (arm.Early ? 0f : arm.Charge)) * 1000f);
        direction = Vector3.Normalize(direction);
        Vector3 eye = pose.Feet + session.SeatOf(me.PlayAvatar) + Vector3.UnitY * EyeHeight;
        if (Vector3.Distance(from, eye) < EyeReach) eye = from;
        int late = Math.Clamp(me.Peer.ServerTime - seen, 0, Session.MaxLateMs);

        Aim(eye, direction);
        bool again = _firing && arm.Way != FeedWay.Stream;
        if (again) Change(new() { ["isFiring"] = false });
        if (again || !_firing) Change(new() { ["isFiring"] = true });
        _firing = true;
        _firingUntil = now + (arm.Way == FeedWay.Stream || arm.Early ? (long)(arm.Weapon.Interval * 1000f) + PulseMs : arm.Weapon.Interval < Quick ? LookMs : PulseMs);

        switch (arm.Way)
        {
            case FeedWay.Shot:
                session.Fire(arm.Weapon, me, eye, direction, late, hit => Landed(arm.Weapon, hit, direction));
                break;

            case FeedWay.Swing:
                foreach (BodyTarget body in session.Swing(arm.Weapon, me, eye, direction, late))
                    show(view => view.Effect(Hurts, Weapons.Center(body.Feet, body.Scale), -direction, arm.Weapon.Damage));
                Break(SwingBreaks, eye + direction * arm.Weapon.Range / 2f);
                break;

            case FeedWay.Push:
                foreach (BodyTarget body in session.Push(arm.Weapon, arm.Power(charged), me, eye, direction, late))
                    show(view => view.Effect(Hurts, Weapons.Center(body.Feet, body.Scale), -direction, 0f));
                break;

            case FeedWay.Stream when session.Stream(arm.Weapon, me, eye, direction, late) is { Body: not null } hit:
                Landed(arm.Weapon, hit, direction);
                break;

            case FeedWay.Cube when session.Stream(arm.Weapon, me, eye, direction, late) is { Body: null } wall:
                byte[]? put = null;
                show(view => put = view.Placed(wall.Point, wall.Normal, self.Material));
                if (put is not null) ask(OperationCode.RuntimeEvent, [(ParameterKey.Data, put)]);
                break;
        }
        if (arm.Runs) self.Rounds--;
    }

    void Landed(WeaponSpec weapon, ProjectileHit hit, Vector3 direction)
    {
        if (hit.Body is not null) show(view => view.Effect(Hurts, hit.Point, -direction, weapon.Damage));
        if (weapon.BlastRadius > 0f && !hit.Expired) Break(BlastBreaks, hit.Point);
        if (hit.ObjectId is int id && session.World.Find(id) is { Type: WorldObjectType.ShootableButton })
            ask(OperationCode.LogicActivateRequest, [(ParameterKey.WorldObjectID, id), (ParameterKey.IsFiring, true)]);
    }

    void Break(byte type, Vector3 at)
    {
        byte[]? blast = null;
        show(view => blast = view.BlastAt(type, at));
        if (blast is not null) ask(OperationCode.RuntimeEvent, [(ParameterKey.Data, blast)]);
    }

    void Aim(Vector3 eye, Vector3 direction) =>
        ask(OperationCode.UpdateLineOfFire,
        [
            (ParameterKey.WorldObjectID, me.ActiveSpawnRole),
            (ParameterKey.CamOriginX, eye.X), (ParameterKey.CamOriginY, eye.Y), (ParameterKey.CamOriginZ, eye.Z),
            (ParameterKey.CamDirX, direction.X), (ParameterKey.CamDirY, direction.Y), (ParameterKey.CamDirZ, direction.Z),
        ]);

    void Cease(long now)
    {
        if (!_firing || now < _firingUntil) return;
        _firing = false;
        Change(new() { ["isFiring"] = false });
        if (self.Arm is { Runs: true } && self.Rounds <= 0) Disarm();
    }

    void Disarm()
    {
        if (self.Arm is null) return;
        self.Hold((int)AvatarItemType.Hand, 0);
        Change(new() { ["currentItem"] = new Dictionary<object, object?> { ["type"] = (int)AvatarItemType.Hand, ["variantId"] = 0 } });
        show(view => view.Held(me.Actor, (int)AvatarItemType.Hand, 0));
    }
}
