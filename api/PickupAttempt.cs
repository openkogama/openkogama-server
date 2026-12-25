namespace OpenKogama.Api;

public sealed class PickupAttempt(IPlayer player, IWorldObject pickup, AvatarItem item)
{
    public IPlayer Player { get; } = player;
    public IWorldObject Pickup { get; } = pickup;
    public AvatarItem Item { get; } = item;
    public bool Cancel { get; set; }
}
