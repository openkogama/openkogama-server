namespace OpenKogama.Feed;

enum FeedMessage : byte
{
    Packed = 0x00,
    Welcome = 0x01,
    Materials = 0x02,
    Model = 0x03,
    Things = 0x04,
    Gone = 0x05,
    Move = 0x06,
    Edit = 0x07,
    Traits = 0x08,
    Joined = 0x09,
    Left = 0x0A,
    Pose = 0x0B,
    Chat = 0x0C,
    Ready = 0x0D,
    Body = 0x0E,
    Vitals = 0x0F,
    Place = 0x10,
    Script = 0x11,
    Pong = 0x12,
    Notice = 0x13,
    Sky = 0x14,
    Shove = 0x15,
    Effect = 0x16,
    Sound = 0x17,
    Bye = 0x18,
    Held = 0x19,
    Firing = 0x1A,
    Powers = 0x1B,
    Score = 0x1C,
    Round = 0x1D,
    Died = 0x1E,
    Wounds = 0x1F,
    Ray = 0x20,
    Catalogue = 0x21,
    Wires = 0x22,
    Settings = 0x23,
    Done = 0x24,
}

enum FeedAction : byte
{
    Hello = 0x01,
    Pose = 0x02,
    Chat = 0x03,
    Script = 0x04,
    Ping = 0x05,
    Touch = 0x06,
    Use = 0x07,
    Respawn = 0x08,
    Edit = 0x09,
    Hurt = 0x0A,
    Take = 0x0B,
    Finish = 0x0C,
    Fire = 0x0D,
    Drop = 0x0E,
    Team = 0x0F,
    Wreck = 0x10,
    Drift = 0x11,
    Put = 0x12,
    Move = 0x13,
    Remove = 0x14,
    Copy = 0x15,
    Wire = 0x16,
    Look = 0x17,
    Set = 0x18,
    Restore = 0x19,
    Wear = 0x1A,
    Mood = 0x1B,
    Publish = 0x1C,
}

enum FeedTrait : byte
{
    Ghost = 1,
    Light = 2,
    Text = 3,
    Spawn = 4,
    Water = 5,
    Zone = 6,
    Hidden = 7,
    Slide = 8,
    Spin = 9,
    Pickup = 10,
    Vehicle = 11,
    Use = 12,
    Toughness = 13,
    Kind = 14,
    Seat = 15,
    Sound = 16,
    Barred = 17,
    Foe = 18,
    Wind = 19,
    Shell = 20,
    Ports = 21,
    Part = 22,
    Faded = 23,
    Count = 24,
    Fire = 25,
    Smoke = 26,
    Looks = 27,
}

enum FeedZone : byte
{
    Touch = 1,
    Kill = 2,
    Finish = 3,
    Checkpoint = 4,
}

enum FeedPlace : byte
{
    Spawn = 0,
    Teleport = 1,
    Respawn = 2,
}

[Flags]
enum FeedState : byte
{
    None = 0,
    Ground = 1,
    Jumping = 2,
    Swimming = 4,
    Climbing = 8,
    Dead = 16,
    Seated = 32,
}
