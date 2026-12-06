namespace OpenKogama.Api;

public interface ICommandSender
{
    string Name { get; }
    bool IsAdmin { get; }
    void Message(string text, string? color = null);
}
