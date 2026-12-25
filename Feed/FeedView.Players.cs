using System.Numerics;
using System.Text.RegularExpressions;
using OpenKogama.Content;
using OpenKogama.Game;
using OpenKogama.Handlers;
using OpenKogama.Handlers.Legacy;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView
{
    const string Announcer = "announce";
    const float NoticeSeconds = 8f;
    const float BriefSeconds = 2f;
    const int ModalNotification = 6;
    const byte NotificationText = 1;
    const byte NotificationLength = 2;
    const int BriefLength = 2;
    const int AdminMessage = 3;
    const int TeamMessage = 8;
    const int NearbyMessage = 9;
    const int LongestGapMs = 1000;
    const float ChargeSlack = 0.25f;
    const float TakesCube = 0.5f;
    const byte NpcFlag = 1;
    const byte NamelessFlag = 2;
    const int EndlessRounds = -1;
    const byte GunMaterial = 24;
    const string Shrunken = "_Shrunken";
    const string Enlarged = "_Enlarged";

    // one press of these is one shot, however long it lasts
    static readonly HashSet<int> OncePerPress =
    [
        (int)AvatarItemType.Sword, (int)AvatarItemType.Shotgun, (int)AvatarItemType.SixShooter, (int)AvatarItemType.DoubleSixShooter,
        (int)FeedArm.Star, (int)FeedArm.Stars,
    ];

    enum ChatLine : byte { Say, All, Team, System }

    sealed class Other(string name, int team, bool npc)
    {
        public string Name => name;
        public bool Npc => npc;
        public int Team { get; set; } = team;
        public int Avatar { get; set; } = -1;
        public float Size { get; set; } = 1f;
        public Vector3 Feet { get; set; }
        public Vector3 Velocity { get; set; }
        public float Yaw { get; set; }
        public float Pitch { get; set; }
        public string Animation { get; set; } = FeedPose.Idle;
        public Api.Overhead Overhead { get; set; } = Api.Overhead.All;
        public Vector3 Aim { get; set; } = Vector3.UnitZ;
        public int Held { get; set; } = (int)AvatarItemType.Hand;
        public bool Firing { get; set; }
        public long Charging { get; set; }
        public bool Dead { get; set; }
        public float Health { get; set; } = 100f;
        public float FullHealth { get; set; } = 100f;
        public bool Seated { get; set; }
        public int Stamp { get; set; }
        public long ShownAt { get; set; } = Environment.TickCount64;
    }

    [GeneratedRegex("^<color=#([0-9A-Fa-f]{6})>(.*)</color>$", RegexOptions.Singleline)]
    private static partial Regex Colored();

    readonly Dictionary<int, Other> _others = [];

    void Meet()
    {
        Join(me.Actor, me.Username, (int)me.Team, false);
        foreach (Player player in session.Players.Where(player => player != me && player.InWorld))
            Join(player.Actor, player.Username, (int)player.Team, false);
        foreach (Npc npc in session.Npcs)
            Join(npc.Actor, npc.Name, npc.TeamId, true);
    }

    void Join(int actor, string name, int team, bool npc)
    {
        var other = _others[actor] = new Other(name, team, npc);
        Joined(actor, other);
        if (AvatarOf(actor) is int avatar) Dress(actor, other, avatar);
    }

    void Joined(int actor, Other other)
    {
        other.Overhead = OverheadOf(actor);
        byte flags = (byte)((other.Npc ? NpcFlag : 0) | (other.Overhead.HasFlag(Api.Overhead.Name) ? 0 : NamelessFlag));
        using var writer = new FeedWriter(FeedMessage.Joined);
        writer.Write(actor);
        writer.Text(other.Name);
        writer.Write(SideOf(other.Team));
        writer.Write(flags);
        send(writer.ToArray());
    }

    int? AvatarOf(int actor) =>
        session.Players.FirstOrDefault(player => player.Actor == actor)?.ActiveSpawnRole ?? session.NpcByActor(actor)?.AvatarId;

    void Dress(int actor, Other other, int avatarId)
    {
        if (session.World.Find(avatarId) is not { } avatar) return;
        other.Avatar = avatarId;
        other.Size = SizeOf(actor, avatar);
        if (actor != me.Actor)
        {
            other.Feet = session.NpcByActor(actor) is { } npc ? FeedThings.ToVector(npc.Position) : FeedThings.ToVector(avatar.Position);
            other.Yaw = FeedPose.YawOf(new Quaternion(avatar.Rotation[0], avatar.Rotation[1], avatar.Rotation[2], avatar.Rotation[3]));
            Read(other, avatar.Runtime.ToDictionary(pair => (object)pair.Key, pair => (object?)PackedData.ToPhoton(pair.Value)));
        }
        Body(actor, other, avatarId);
        if (actor != me.Actor) Pose(actor, other, 0);
        Hold(actor, other, avatar.Runtime.ToDictionary(pair => (object)pair.Key, pair => (object?)PackedData.ToPhoton(pair.Value)));
    }

    public void Redress(int actor)
    {
        if (_others.TryGetValue(actor, out Other? other) && AvatarOf(actor) is int avatar) Body(actor, other, avatar);
    }

    void Body(int actor, Other other, int avatarId)
    {
        using var writer = new FeedWriter(FeedMessage.Body);
        writer.Write(actor);
        writer.Write(other.Size);
        Player? dressed = session.Players.FirstOrDefault(player => player.Actor == actor);
        if (dressed?.GuiseOf(avatarId) is { } guise)
        {
            if (actor == me.Actor) writer.Write((byte)0);
            else guise.Write(writer);
            foreach ((int id, byte[] model) in actor == me.Actor ? [] : guise.Models)
                if (_models.Add(id)) send(model);
            writer.Write(avatarId);
            send(writer.ToArray());
            return;
        }

        List<(int Bone, WorldObject Part)> parts = [.. session.World.Subtree(avatarId)
            .Where(FeedThings.IsModel)
            .Select(part => (Bone: session.World.Find(part.ParentId) is { } body ? FeedBodies.PartOf(body, part.Id) : null, Part: part))
            .Where(part => part.Bone is not null)
            .Select(part => (part.Bone!.Value, part.Part))];
        if (dressed is not { Skinned: true } && parts.TrueForAll(part => session.World.FindPrototype(part.Part.PrototypeId ?? 0) is { } worn && Avatar.IsPlain(worn.Cubes))) parts.Clear();
        foreach ((_, WorldObject part) in parts) Model(part.PrototypeId ?? 0);

        writer.Write((byte)parts.Count);
        foreach ((int bone, WorldObject part) in parts)
        {
            float cube = part.PrototypeId is int id && session.World.FindPrototype(id) is { } prototype ? prototype.Scale : 1f;
            (Vector3 position, Quaternion turn, Vector3 scale) = FeedBodies.Attached(bone, new Vector3(cube));
            writer.Write((byte)bone);
            writer.Write(part.PrototypeId ?? 0);
            writer.Point(position);
            writer.Turn(turn);
            writer.Size(scale);
        }
        writer.Write(avatarId);
        send(writer.ToArray());
    }

    float SizeOf(int actor, WorldObject avatar)
    {
        if (session.NpcByActor(actor) is { } npc) return npc.ColossusScale ?? npc.Size;
        if (FeedThings.Value(avatar.Runtime, "modifiers") is not List<(string Key, PackedType Type, object Value)> modifiers) return 1f;
        return modifiers.Exists(modifier => modifier.Key == Shrunken) ? 0.25f : modifiers.Exists(modifier => modifier.Key == Enlarged) ? 2f : 1f;
    }

    (int Actor, Other Other)? Owner(int avatarId)
    {
        foreach ((int actor, Other other) in _others)
            if (other.Avatar == avatarId) return (actor, other);
        return null;
    }

    void Moved(int actor, Other other, EventData data)
    {
        if (Point(data) is not Vector3 feet) return;
        float yaw = Turn(data) is Quaternion turn ? FeedPose.YawOf(turn) : other.Yaw;
        if (actor == me.Actor)
        {
            Place(feet, yaw, FeedPlace.Teleport);
            return;
        }

        int stamp = Convert.ToInt32(data[(byte)ParameterKey.Timestamp]);
        int gap = data[(byte)ParameterKey.TransformPackageType] is (byte)TransformPackage.Teleport ? 0 : Math.Clamp(stamp - other.Stamp, 0, LongestGapMs);
        other.Velocity = gap > 0 ? (feet - other.Feet) * 1000f / gap : Vector3.Zero;
        (other.Feet, other.Yaw, other.Stamp) = (feet, yaw, stamp);
        Pose(actor, other, gap);
    }

    void Pose(int actor, Other other, int gap)
    {
        FeedPose pose = session.Players.FirstOrDefault(player => player.Actor == actor)?.Feed?.Pose
            ?? new FeedPose(other.Feet, other.Velocity, other.Yaw, other.Pitch, FeedPose.StateOf(other.Animation));
        FeedState state = pose.State | (other.Dead ? FeedState.Dead : 0) | (other.Seated ? FeedState.Seated : 0);
        using var writer = new FeedWriter(FeedMessage.Pose);
        writer.Write(actor);
        writer.Point(pose.Feet);
        writer.Point(pose.Velocity);
        writer.Write(pose.Yaw);
        writer.Write(pose.Pitch);
        writer.Write((byte)state);
        writer.Write((ushort)gap);
        send(writer.ToArray());
    }

    void Sit(int actor, bool seated)
    {
        if (!_others.TryGetValue(actor, out Other? other) || other.Seated == seated) return;
        other.Seated = seated;
        if (actor != me.Actor) Pose(actor, other, 0);
    }

    void Changed(int actor, Other other, int avatarId, Dictionary<object, object?> runtime)
    {
        Hold(actor, other, runtime);
        if (actor == me.Actor) return;
        if (Read(other, runtime)) Pose(actor, other, 0);
        if (runtime.ContainsKey("health") || runtime.ContainsKey("maxHealth")) Wounds(actor, other, runtime);
        if (runtime.GetValueOrDefault("isFiring") is bool firing) Trigger(actor, other, firing);
        if (runtime.ContainsKey("modifiers") && session.World.Find(avatarId) is { } avatar && SizeOf(actor, avatar) != other.Size) Dress(actor, other, avatarId);
    }

    void Hold(int actor, Other other, Dictionary<object, object?> runtime)
    {
        if (runtime.GetValueOrDefault("currentItem") is not Dictionary<object, object?> item || item.GetValueOrDefault("type") is not { } type) return;
        int held = Convert.ToInt32(type);
        if (held == other.Held && actor != me.Actor) return;
        other.Held = held;
        other.Charging = 0;
        byte material = item.GetValueOrDefault("itemData") is Dictionary<object, object?> data && data.GetValueOrDefault("material") is { } own ? Convert.ToByte(own) : GunMaterial;
        if (actor == me.Actor) self.Hold(held, material);
        Held(actor, held, material);
    }

    public void Held(int actor, int item, byte material)
    {
        FeedArm? arm = FeedArm.Of(item);
        using var writer = new FeedWriter(FeedMessage.Held);
        writer.Write(actor);
        writer.Text(FeedThings.HeldKey(item));
        writer.Write((byte)(arm?.Way ?? FeedWay.None));
        writer.Write(arm?.Weapon.Interval ?? 0f);
        writer.Write(arm?.Weapon.Speed ?? 0f);
        writer.Write(arm?.Weapon.Range ?? 0f);
        writer.Write((byte)(arm?.Weapon.Pellets ?? 0));
        writer.Write(arm?.Weapon.Spread ?? 0f);
        writer.Write(arm?.Weapon.BlastRadius ?? 0f);
        writer.Write(arm is { Runs: true } ? arm.Weapon.MaxAmmo : EndlessRounds);
        writer.Write(material);
        writer.Write(arm?.Charge ?? 0f);
        writer.Write(arm?.Early ?? false);
        writer.Write(arm?.Recoil ?? 0f);
        writer.Write(arm?.RecoilReach ?? 0f);
        send(writer.ToArray());
    }

    void Trigger(int actor, Other other, bool pulled)
    {
        Player? who = session.Players.FirstOrDefault(player => player.Actor == actor);
        bool older = who is { Feed: null };
        FeedArm? arm = FeedArm.Of(other.Held);
        if (older && arm is { Charge: > 0f } or { Way: FeedWay.Cube })
        {
            long now = Environment.TickCount64;
            if (pulled)
            {
                if (other.Charging == 0) other.Charging = now;
                return;
            }
            float held = (now - other.Charging) / 1000f;
            pulled = other.Charging != 0 && (arm.Way == FeedWay.Cube ? held < TakesCube - arm.Weapon.Interval : arm.Early || held >= arm.Charge - ChargeSlack);
            other.Charging = 0;
        }
        else if (who is null || arm is null or { Way: FeedWay.Stream } || older && !OncePerPress.Contains(other.Held))
        {
            if (pulled || other.Firing) Firing(actor, other, pulled);
            return;
        }
        if (!pulled) return;
        Firing(actor, other, true);
        Firing(actor, other, false);
    }

    void Firing(int actor, Other other, bool firing)
    {
        other.Firing = firing;
        using var writer = new FeedWriter(FeedMessage.Firing);
        writer.Write(actor);
        writer.Write(other.Firing);
        writer.Point(other.Aim);
        send(writer.ToArray());
    }

    static bool Read(Other other, Dictionary<object, object?> runtime)
    {
        (string, bool, bool, float) before = (other.Animation, other.Dead, other.Seated, other.Pitch);
        object? animation = runtime.GetValueOrDefault("animation");
        if ((animation is Dictionary<object, object?> table ? table.GetValueOrDefault("state") : animation) is string state) other.Animation = state;
        if (runtime.GetValueOrDefault("avatarModeTypes") is int mode) other.Dead = mode != Avatar.Playing;
        if (runtime.GetValueOrDefault("seat") is int seat) other.Seated = seat >= 0;
        if (runtime.GetValueOrDefault("headRotationPitch") is float pitch) other.Pitch = FeedPose.PitchOf(pitch);
        return before != (other.Animation, other.Dead, other.Seated, other.Pitch);
    }

    void Arrived(EventData data)
    {
        int actor = Convert.ToInt32(data[(byte)ParameterKey.ActorNr]);
        string name = data[(byte)ParameterKey.Username] as string ?? "";
        if (data[(byte)ParameterKey.RegionCode] is Announcer)
        {
            Notice(name.Trim(), NoticeSeconds);
            return;
        }
        Join(actor, name, Convert.ToInt32(data[(byte)ParameterKey.TeamID]), session.NpcByActor(actor) is not null);
    }

    void Left(int actor)
    {
        if (!_others.Remove(actor)) return;
        using var writer = new FeedWriter(FeedMessage.Left);
        writer.Write(actor);
        send(writer.ToArray());
    }

    void Teamed(int actor, int team)
    {
        if (!_others.TryGetValue(actor, out Other? other)) return;
        other.Team = team;
        Joined(actor, other);
        if (actor == me.Actor) Place(FeedPlace.Spawn);
    }

    void Role(int actor, int avatar)
    {
        if (_others.TryGetValue(actor, out Other? other) && other.Avatar != avatar) Dress(actor, other, avatar);
    }

    void Line(int type, Dictionary<object, object?> data)
    {
        ChatLine? line = type switch
        {
            AdminMessage => ChatLine.System,
            TeamMessage => ChatLine.Team,
            NearbyMessage => ChatLine.Say,
            SendChatMsg.ChatMessage => ChatLine.All,
            _ => null,
        };
        object? Entry(byte key) => data.FirstOrDefault(entry => Convert.ToInt32(entry.Key) == key).Value;
        if (line is null || Entry(SendChatMsg.Text) is not string text) return;

        int actor = line == ChatLine.System ? 0 : Convert.ToInt32(Entry(SendChatMsg.Sender));
        uint color = 0xFFFFFF;
        if (Colored().Match(text) is { Success: true } colored)
        {
            color = Convert.ToUInt32(colored.Groups[1].Value, 16);
            text = colored.Groups[2].Value;
        }
        using var writer = new FeedWriter(FeedMessage.Chat);
        writer.Write(actor);
        writer.Write((byte)line);
        writer.Text(_others.TryGetValue(actor, out Other? other) ? other.Name : "");
        writer.Text(text);
        writer.Color(color);
        send(writer.ToArray());
    }

    void Notified(int type, Dictionary<object, object?> data)
    {
        if (type == ModalNotification && data.GetValueOrDefault(NotificationText) is string text)
            Notice(text, data.GetValueOrDefault(NotificationLength) is BriefLength ? BriefSeconds : NoticeSeconds);
    }

    void Notice(string text, float seconds)
    {
        using var writer = new FeedWriter(FeedMessage.Notice);
        writer.Text(text);
        writer.Write(seconds);
        send(writer.ToArray());
    }

    public IEnumerable<(int Actor, Interaction Hit)> Hits(EventData data)
    {
        if ((EventCode)data.Code != EventCode.WorldObjectRPCEvent) return [];
        int target = Number(data, ParameterKey.WorldObjectID);
        if (target != me.PlayAvatar && session.World.Find(me.PlayAvatar)?.ParentId != target) return [];
        int actor = Number(data, ParameterKey.ActorNr);
        return Interaction.Parse(data[(byte)ParameterKey.WorldObjectRPCData], me.Build).Select(hit => (actor, hit));
    }

    public void Script(ScriptMessages.Message message)
    {
        if (message.Name == Overheads.Channel)
        {
            foreach ((int actor, Other other) in _others)
                if (OverheadOf(actor) != other.Overhead) Joined(actor, other);
            return;
        }
        byte[] data = System.Text.Encoding.UTF8.GetBytes(message.Data);
        using var writer = new FeedWriter(FeedMessage.Script);
        writer.Text(message.Name);
        writer.Write(data.Length);
        writer.Write(data);
        send(writer.ToArray());
    }

    Api.Overhead OverheadOf(int actor) =>
        session.Players.FirstOrDefault(player => player.Actor == actor)?.Overhead ?? session.NpcByActor(actor)?.Overhead ?? Api.Overhead.All;

    public void Powers(float speed, float jump, float size, bool unarmed, bool afoot, bool safe, bool slips)
    {
        using (var writer = new FeedWriter(FeedMessage.Powers))
        {
            writer.Write(speed);
            writer.Write(jump);
            writer.Write(size);
            writer.Write((byte)((unarmed ? 1 : 0) | (afoot ? 2 : 0) | (safe ? 4 : 0) | (slips ? 8 : 0)));
            send(writer.ToArray());
        }
        if (_others.TryGetValue(me.Actor, out Other? own) && own.Size != size) Dress(me.Actor, own, own.Avatar);
    }

    public void Vitals()
    {
        using var writer = new FeedWriter(FeedMessage.Vitals);
        writer.Write(self.Health);
        writer.Write(self.FullHealth);
        writer.Write(Physics.WaterState.DefaultMaxOxygen);
        writer.Write(Physics.WaterState.DefaultMaxOxygen);
        send(writer.ToArray());
    }

    public void Shove(Vector3 change)
    {
        using var writer = new FeedWriter(FeedMessage.Shove);
        writer.Point(change);
        send(writer.ToArray());
    }

    public void Place(FeedPlace why)
    {
        (Vector3 feet, float yaw) = self.Checkpoint is int checkpoint && why == FeedPlace.Respawn && session.World.Find(checkpoint) is not null
            ? Standing(checkpoint) : Spawn();
        Place(feet, yaw, why);
    }

    public void Place(Vector3 feet, float yaw, FeedPlace why)
    {
        self.Expect(feet);
        using var writer = new FeedWriter(FeedMessage.Place);
        writer.Point(feet);
        writer.Write(yaw);
        writer.Write((byte)why);
        send(writer.ToArray());
    }

    static Vector3? Point(EventData data) =>
        data[(byte)ParameterKey.PosX] is { } x && data[(byte)ParameterKey.PosY] is { } y && data[(byte)ParameterKey.PosZ] is { } z
            ? new Vector3(Convert.ToSingle(x), Convert.ToSingle(y), Convert.ToSingle(z))
            : null;

    static Quaternion? Turn(EventData data)
    {
        if (data[(byte)ParameterKey.RotX] is { } x && data[(byte)ParameterKey.RotY] is { } y && data[(byte)ParameterKey.RotZ] is { } z && data[(byte)ParameterKey.RotW] is { } w)
            return new Quaternion(Convert.ToSingle(x), Convert.ToSingle(y), Convert.ToSingle(z), Convert.ToSingle(w));
        if (data[(byte)ParameterKey.ByteRotation] is not byte[] { Length: 3 } packed) return null;
        (float qx, float qy, float qz, float qw) = QuaternionCompression.ToQuaternion(packed);
        return new Quaternion(qx, qy, qz, qw);
    }

    static Dictionary<object, object?> Table(EventData data, ParameterKey key) => PhotonValues.Table(data[(byte)key]);

    static int Number(EventData data, ParameterKey key) => Convert.ToInt32(data[(byte)key]);
}
