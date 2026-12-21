namespace OpenKogama.Api;

public sealed class ChatMessage
{
    public ChatMessage(IPlayer player, string text) : this(player, text, ChatChannel.Everyone) { }

    public ChatMessage(IPlayer player, string text, ChatChannel channel)
    {
        Player = player;
        Text = text;
        Channel = channel;
    }

    public IPlayer Player { get; }
    public string Text { get; set; }
    public ChatChannel Channel { get; }
    public bool Cancel { get; set; }
}
