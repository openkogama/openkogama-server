namespace OpenKogama.Api;

public sealed class CommandMessage(ICommandSender sender, string text)
{
    public ICommandSender Sender { get; } = sender;
    public string Text { get; set; } = text;
    public bool Cancel { get; set; }
}
