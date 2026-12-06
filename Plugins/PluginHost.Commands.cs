using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using OpenKogama.Api;

namespace OpenKogama.Plugins;

public static partial class PluginHost
{
    internal sealed record Command(string Name, string Description, Action<ICommandSender, string[]> Handler, bool PlayersOnly = false);

    static readonly ICommandSender TheConsole = new ConsoleUser();
    static readonly ConcurrentQueue<string> Typed = new();

    static readonly Command[] Fixed =
    [
        new("reload", "loads the plugins again", (sender, _) => ReloadFor(sender)),
        new("plugins", "lists the plugins", (sender, _) => sender.Message(PluginList())),
        new("rules", "shows the rules of this server", (sender, _) => ShowRules(sender)),
    ];

    static readonly Command[] Defaults =
    [
        new("help", "lists the commands, or tells what one does", Help),
        new("list", "lists the players online", (sender, _) => ListPlayers(sender)),
        new("say", "says something to every player", Say),
    ];

    public static void ListenToConsole()
    {
        var reader = new Thread(() =>
        {
            try
            {
                while (Console.ReadLine() is string line)
                    if (!string.IsNullOrWhiteSpace(line)) Typed.Enqueue(line);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException)
            {
            }
        })
        {
            IsBackground = true,
            Name = "console commands",
        };
        reader.Start();
    }

    static void RunTyped()
    {
        while (Typed.TryDequeue(out string? line))
            if (!RunCommand(TheConsole, line))
                Console.WriteLine($"unknown command {CommandName(line.Trim().Split(' ')[0])}, type help for the list");
    }

    static bool RunCommand(ICommandSender sender, string line)
    {
        string text = CommandName(line);
        if (text.Length == 0) return false;

        var message = new CommandMessage(sender, text);
        if (!Server.OnCommand(message)) return true;
        string[] parts = message.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;

        string name = CommandName(parts[0]);
        if (Find(name, sender) is not Command command) return false;
        try
        {
            command.Handler(sender, parts[1..]);
        }
        catch (Exception error)
        {
            Console.WriteLine($"command {command.Name} failed: {error}");
        }
        return true;
    }

    static string CommandName(string text) => text.Trim().TrimStart('/', '!').TrimStart();

    static Command? Find(string name, ICommandSender sender)
    {
        Command? added = Server.FindCommand(name);
        Command? forSender = added is { PlayersOnly: true } && sender is not IPlayer ? null : added;
        return Lookup(Fixed, name) ?? forSender ?? Lookup(Defaults, name) ?? added;
    }

    static Command? Lookup(Command[] commands, string name) =>
        commands.FirstOrDefault(command => command.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    static void ReloadFor(ICommandSender sender)
    {
        if (!sender.IsAdmin)
        {
            sender.Message("Only the server's admins can reload plugins");
            return;
        }
        int count = Reload();
        sender.Message($"{count} plugins reloaded");
        if (sender != TheConsole) Console.WriteLine($"{sender.Name} reloaded {count} plugins");
    }

    static void ShowRules(ICommandSender sender)
    {
        if (Rules.Count == 0) sender.Message("This server has not set any rules");
        foreach (string rule in Rules) sender.Message(rule);
    }

    static void Help(ICommandSender sender, string[] arguments)
    {
        string prefix = sender is IPlayer ? "!" : "";
        if (arguments.Length > 0)
        {
            string name = CommandName(arguments[0]);
            Command? command = Find(name, sender);
            sender.Message(command switch
            {
                null => $"There is no command {prefix}{name}",
                { Description.Length: 0 } => $"{prefix}{command.Name} has no description",
                _ => $"{prefix}{command.Name}: {command.Description}",
            });
            return;
        }

        IEnumerable<string> names = Fixed.Concat(Server.AllCommands()).Concat(Defaults)
            .Select(command => command.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(name => prefix + name);
        sender.Message($"Commands: {string.Join(", ", names)}");
        sender.Message($"{prefix}help <command> tells what one does");
    }

    static void ListPlayers(ICommandSender sender)
    {
        IReadOnlyList<IPlayer> players = Server.Players;
        sender.Message(players.Count == 0
            ? "Nobody is online"
            : $"Players online ({players.Count}): {string.Join(", ", players.Select(player => player.Name).Order(StringComparer.OrdinalIgnoreCase))}");
    }

    static void Say(ICommandSender sender, string[] arguments)
    {
        if (!sender.IsAdmin)
        {
            sender.Message("Only the server's admins can use say");
            return;
        }
        if (arguments.Length == 0)
        {
            sender.Message("say <text>");
            return;
        }
        string text = $"[{sender.Name}] {string.Join(' ', arguments)}";
        Server.Broadcast(text);
        Console.WriteLine(text);
    }

    sealed class ConsoleUser : ICommandSender
    {
        public string Name => "Server";
        public bool IsAdmin => true;
        public void Message(string text, string? color = null) => Console.WriteLine(Markup().Replace(text, ""));
    }

    [GeneratedRegex(@"</?(color|b|i|size|material|quad)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Markup();
}
