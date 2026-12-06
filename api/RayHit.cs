using System.Numerics;

namespace OpenKogama.Api;

public readonly record struct RayHit(Vector3 Point, Vector3 Normal, float Distance, int ObjectId, Material Material);
