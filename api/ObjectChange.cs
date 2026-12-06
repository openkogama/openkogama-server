using System.Numerics;

namespace OpenKogama.Api;

public sealed class ObjectChange(IPlayer player, IWorld world, ObjectChangeKind kind, IWorldObject target)
{
    public IPlayer Player { get; } = player;
    public IWorld World { get; } = world;
    public ObjectChangeKind Kind { get; } = kind;
    public IWorldObject Object { get; } = target;
    public Vector3? Position { get; init; }
    public Quaternion? Rotation { get; init; }
    public Vector3? Scale { get; init; }
    public float? CubeSize { get; init; }
    public int? Group { get; init; }
    public IReadOnlyDictionary<string, object?>? Data { get; init; }
    public bool Cancel { get; set; }
}
