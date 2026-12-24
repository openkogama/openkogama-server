using System.Numerics;
using OpenKogama.World;

namespace OpenKogama.Feed;

enum FeedMotion : byte
{
    Driven = 1,
    Flown = 2,
    Rolled = 3,
}

sealed record FeedDrive(FeedMotion Motion)
{
    const float Mass = 330f;
    const float ImpulseStep = 0.02f;
    const float AirFriction = 0.43f * 0.43f;
    const float AirTop = 40f;
    const float LeapSpeed = 7.746f;
    const byte Deluxe = 1;

    static readonly FeedDrive Hovering = new(FeedMotion.Driven)
    {
        Hull = 0.4f, Seat = new Vector3(0f, -0.05f, 0f),
        Radius = 1.3f, Half = 1f, Middle = 0.3f, Pull = 15000f / Mass, PullBack = 15000f / Mass, Turn = 3.4f, Follow = 1.25f,
        Along = 2f / Mass, Across = 20f / Mass, Rub = 10f, Weight = 1.3f, Light = 0.2f, Hop = 4f, Held = 0.6f, Regain = 0.6f,
    };

    static readonly FeedDrive Small = new(FeedMotion.Flown)
    {
        Hull = 0.7f, Seat = new Vector3(0f, -0.95f, 0f),
        Radius = 0.45f, Half = 0.95f, Pull = 12f, PullBack = 8f, Gather = 10f, Thin = AirFriction, Rub = AirFriction / ImpulseStep,
        Weight = 0.3f, Light = 0.3f, Held = 6f, Regain = 2f, Lift = 900f * ImpulseStep, LiftTop = AirTop, Breaks = true,
    };

    static readonly FeedDrive Large = Small with { Weight = 0.5f, Light = 0.5f, Lift = 1750f * ImpulseStep };

    static readonly FeedDrive Rolling = new(FeedMotion.Rolled)
    {
        Hull = 0.3f, Seat = new Vector3(0f, -0.65f, 0f),
        Radius = 1.5f, Half = 1.5f, Middle = 0.5f, Pull = 38.8f, PullBack = 10f, Gather = 48f, Turn = 1.4f, Follow = 1.05f, Thin = 1f,
        Weight = 1.5f, Hop = LeapSpeed, Held = 3f / LeapSpeed, Bounce = 0.6f,
    };

    public float Hull { get; init; }
    public Vector3 Seat { get; init; }
    public float Radius { get; init; }
    public float Half { get; init; }
    public float Middle { get; init; }
    public float Pull { get; init; }
    public float PullBack { get; init; }
    public float Gather { get; init; }
    public float Turn { get; init; }
    public float Follow { get; init; }
    public float Thin { get; init; }
    public float Along { get; init; }
    public float Across { get; init; }
    public float Rub { get; init; }
    public float Weight { get; init; }
    public float Light { get; init; }
    public float Hop { get; init; }
    public float Held { get; init; }
    public float Regain { get; init; }
    public float Lift { get; init; }
    public float LiftTop { get; init; }
    public float Bounce { get; init; }
    public bool Breaks { get; init; }

    public static FeedDrive Of(WorldObject obj) => obj.Type switch
    {
        WorldObjectType.JetPack => FeedThings.Number(obj.Data, "jetPackType", 0f) == Deluxe ? Large : Small,
        WorldObjectType.HamsterWheel => Rolling,
        _ => Hovering,
    };

    public void Write(FeedWriter writer)
    {
        writer.Point(Seat);
        writer.Write((byte)Motion);
        foreach (float number in new[]
                 {
                     Radius, Half, Middle, Pull, PullBack, Gather, Turn, Follow, Thin, Along, Across, Rub,
                     Weight, Light, Hop, Held, Regain, Lift, LiftTop, Bounce,
                 })
            writer.Write(number);
        writer.Write(Breaks);
    }
}
