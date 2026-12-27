using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using OpenKogama.PublicList;

namespace OpenKogama.Accounts;

public sealed class Social
{
    public const int MaxBody = 40 * 1024;
    const int MaxFriends = 300;
    const int MaxRequests = 100;
    const int MaxCrew = 10;
    const int MaxCrews = 50;
    const int MaxCrewName = 30;
    const int MaxText = 1000;
    const int MaxLink = 2000;
    const int MaxTitle = 60;
    const int MaxAddress = 200;
    const int MaxReason = 300;
    const int MaxEmote = 24;
    const int MaxEmotes = 12;
    const int PictureSize = 96;
    const int MaxPicture = 24 * 1024;
    static ReadOnlySpan<byte> PngStart => [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
    const int Page = 50;
    const string Prefix = "/social/";
    const string ImportScheme = "openkogama://import?";
    const string ReportsTo = "contact@openkogama.org";
    static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(25);
    static readonly TimeSpan TicketAge = TimeSpan.FromHours(24);
    static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);
    static readonly TimeSpan TenSeconds = TimeSpan.FromSeconds(10);

    readonly AccountStore _accounts;
    readonly SocialStore _store;
    readonly ECDsa _key;
    readonly Func<string, int, TimeSpan, bool> _allow;
    readonly Func<string, CodeMail, Task> _send;
    readonly Moderation _moderation = new("pictures.json", Environment.GetEnvironmentVariable("OPENKOGAMA_MODERATION_KEY") is { Length: > 0 } key ? key : null);
    readonly Presence _presence = new();

    public Social(AccountStore accounts, SocialStore store, ECDsa key, Func<string, int, TimeSpan, bool> allow, Func<string, CodeMail, Task> send)
    {
        _accounts = accounts;
        _store = store;
        _key = key;
        _allow = allow;
        _send = send;
        _presence.Left = TouchFriends;
    }

    public static bool Handles(string path) => path.StartsWith(Prefix, StringComparison.Ordinal);

    public async Task<Reply> HandleAsync(string method, string path, JsonObject? body, string source)
    {
        if (method != "POST") return Error(404, "not found");
        string action = path[Prefix.Length..];
        if (action == "hint") return Hint(body, source);
        if (Text(body, "token") is not string token || _accounts.Session(token) is not Account account) return Error(401, "sign in again");
        if (!_allow("social " + account.Id, 900, TenMinutes)) return TooMany();
        return action switch
        {
            "wait" => await WaitAsync(account, body),
            "add" => Add(account, body),
            "accept" => Accept(account, body),
            "remove" => Remove(account, body),
            "block" => Block(account, body),
            "unblock" => Unblock(account, body),
            "hint/answer" => AnswerHint(account, body),
            "open" => Open(account, body),
            "messages" => Messages(account, body),
            "send" => Send(account, body),
            "react" => React(account, body),
            "seen" => Seen(account, body),
            "picture" => await SetPictureAsync(account, body),
            "picture/get" => Picture(body),
            "delete" => Delete(account, body),
            "report" => await ReportAsync(account, body),
            "crew" => NewCrew(account, body),
            "crew/add" => Invite(account, body),
            "crew/leave" => Leave(account, body),
            "crew/kick" => Kick(account, body),
            "crew/name" => Rename(account, body),
            "crew/place" => SetPlace(account, body),
            _ => Error(404, "not found"),
        };
    }

    public void Forget(long account)
    {
        foreach (long other in _store.Forget(account)) _presence.Touch(other);
    }

    async Task<Reply> WaitAsync(Account account, JsonObject? body)
    {
        string status = Text(body, "status") is Presence.Away or Presence.Invisible ? Text(body, "status")! : Presence.Online;
        if (_presence.Arrive(account.Id, status, ActivityOf(body))) TouchFriends(account.Id);
        try
        {
            if (Number(body, "version") is long known) await _presence.WaitAsync(account.Id, known, WaitLimit);
        }
        finally
        {
            _presence.Depart(account.Id);
        }
        return State(account);
    }

    static Activity? ActivityOf(JsonObject? body)
    {
        if (body?["activity"] is not JsonObject given) return null;
        string kind = Text(given, "kind") is "build" or "avatar" ? Text(given, "kind")! : "play";
        string? address = Text(given, "address") is { Length: > 0 and <= MaxAddress } text ? text : null;
        return new Activity(kind, address is null ? null : Line(Text(given, "title"), MaxTitle), address);
    }

    Reply State(Account account)
    {
        long version = _presence.Version(account.Id);
        Dictionary<long, ChatState> states = _store.States(account.Id);
        Dictionary<long, long> directs = _store.Directs(account.Id);
        return Ok(new JsonObject
        {
            ["version"] = version,
            ["id"] = account.Id,
            ["name"] = account.Name,
            ["picture"] = _store.Picture(account.Id),
            ["friends"] = List(_store.Friends(account.Id), friend =>
            {
                JsonObject entry = Described(friend);
                if (directs.TryGetValue(friend.Id, out long chat) && states.TryGetValue(chat, out ChatState? state)) Describe(entry, state);
                return entry;
            }),
            ["requests"] = List(_store.Requests(account.Id), request => new JsonObject { ["id"] = request.Id, ["name"] = request.Name, ["incoming"] = request.Incoming }),
            ["hints"] = List(_store.Hints(account.Id), hint => new JsonObject { ["id"] = hint.Id, ["name"] = hint.Name, ["server"] = hint.Server }),
            ["blocked"] = List(_store.Blocks(account.Id), person => new JsonObject { ["id"] = person.Id, ["name"] = person.Name }),
            ["crews"] = List(_store.Crews(account.Id), crew =>
            {
                var entry = new JsonObject
                {
                    ["name"] = crew.Name,
                    ["owner"] = crew.Owner,
                    ["place"] = crew.Place,
                    ["placeTitle"] = crew.PlaceTitle,
                    ["members"] = List(_store.Members(crew.Id), member => new JsonObject { ["id"] = member.Id, ["name"] = member.Name, ["picture"] = _store.Picture(member.Id) }),
                };
                Describe(entry, states[crew.Id]);
                return entry;
            }),
        });
    }

    JsonObject Described(Person friend)
    {
        (string status, Activity? activity) = _presence.Of(friend.Id);
        var entry = new JsonObject { ["id"] = friend.Id, ["name"] = friend.Name, ["status"] = status, ["picture"] = _store.Picture(friend.Id) };
        if (activity is not null)
            entry["activity"] = new JsonObject { ["kind"] = activity.Kind, ["title"] = activity.Title, ["address"] = activity.Address };
        return entry;
    }

    static void Describe(JsonObject entry, ChatState state)
    {
        entry["chat"] = state.Chat;
        entry["unread"] = state.Unread;
        entry["revision"] = state.Revision;
    }

    Reply Add(Account account, JsonObject? body)
    {
        if (!_allow("friend " + account.Id, 30, Hour)) return TooMany();
        if (Text(body, "name")?.Trim() is not { Length: > 0 } name) return Error(400, "missing name");
        if (_accounts.ByName(name) is not { Verified: true } other || _store.Blocked(account.Id, other.Id)) return Error(404, "nobody has that name");
        return Ask(account.Id, other.Id);
    }

    Reply Ask(long account, long other)
    {
        if (other == account) return Error(400, "that is you");
        if (_store.AreFriends(account, other)) return Error(409, "you are friends already");
        if (_store.Friends(account).Count >= MaxFriends) return Error(409, "your friend list is full");
        if (_store.Asked(other, account)) return Befriend(account, other);
        if (_store.Asked(account, other)) return Error(409, "you asked already, wait for an answer");
        if (_store.Requests(account).Count(request => !request.Incoming) >= MaxRequests) return Error(409, "too many requests wait for an answer");
        _store.Ask(account, other);
        Touch(account, other);
        return Ok(new JsonObject { ["asked"] = true });
    }

    Reply Accept(Account account, JsonObject? body)
    {
        if (Number(body, "id") is not long other || !_store.Asked(other, account.Id)) return Error(404, "that request is gone");
        if (_store.Friends(account.Id).Count >= MaxFriends) return Error(409, "your friend list is full");
        return Befriend(account.Id, other);
    }

    Reply Befriend(long account, long other)
    {
        _store.Accept(other, account);
        _store.DropHint(account, other);
        _store.DropHint(other, account);
        Touch(account, other);
        return Ok(new JsonObject { ["friends"] = true });
    }

    Reply Remove(Account account, JsonObject? body)
    {
        if (Number(body, "id") is not long other || !_store.Part(account.Id, other)) return Error(404, "not found");
        Touch(account.Id, other);
        return Ok([]);
    }

    Reply Block(Account account, JsonObject? body)
    {
        if (Number(body, "id") is not long other || other == account.Id || _store.Person(other) is null) return Error(404, "not found");
        _store.Block(account.Id, other);
        Touch(account.Id, other);
        return Ok([]);
    }

    Reply Unblock(Account account, JsonObject? body)
    {
        if (Number(body, "id") is not long other) return Error(404, "not found");
        _store.Unblock(account.Id, other);
        Touch(account.Id);
        return Ok([]);
    }

    Reply Hint(JsonObject? body, string source)
    {
        if (!_allow("hint " + source, 120, Hour)) return TooMany();
        if (Tickets.Seen(_key, Text(body, "from"), TicketAge) is not Ticket from || Tickets.Seen(_key, Text(body, "to"), TicketAge) is not Ticket to
            || from.Audience != to.Audience || from.Account == to.Account)
            return Error(400, "bad request");
        if (_allow("hint for " + from.Account, 20, Hour) && _store.Person(from.Account) is not null && _store.Person(to.Account) is not null
            && !_store.AreFriends(from.Account, to.Account) && !_store.Asked(from.Account, to.Account)
            && !_store.Blocked(from.Account, to.Account) && !_store.Muted(from.Account, from.Audience))
        {
            _store.Hint(from.Account, to.Account, from.Audience);
            Touch(from.Account);
        }
        return Ok([]);
    }

    Reply AnswerHint(Account account, JsonObject? body)
    {
        if (Text(body, "mute") is { Length: > 0 and <= MaxAddress } server)
        {
            _store.Mute(account.Id, server);
            Touch(account.Id);
            return Ok([]);
        }
        if (Number(body, "id") is not long other || !_store.DropHint(account.Id, other)) return Error(404, "not found");
        Touch(account.Id);
        if (!Flag(body, "accept")) return Ok([]);
        if (!_allow("friend " + account.Id, 30, Hour)) return TooMany();
        return _store.Blocked(account.Id, other) ? Error(404, "nobody has that name") : Ask(account.Id, other);
    }

    Reply Open(Account account, JsonObject? body)
    {
        if (Number(body, "id") is not long other || !_store.AreFriends(account.Id, other)) return Error(403, "you can only write to friends");
        long chat = _store.Direct(account.Id, other);
        Touch(account.Id, other);
        return Ok(new JsonObject { ["chat"] = chat });
    }

    Reply Messages(Account account, JsonObject? body)
    {
        if (ChatOf(account, body) is not Chat chat) return NoChat();
        List<Message> messages = _store.Messages(chat.Id, account.Id, Number(body, "before") ?? long.MaxValue, Page + 1);
        bool more = messages.Count > Page;
        if (more) messages.RemoveAt(Page);
        messages.Reverse();
        ILookup<long, Reaction> reactions = (messages.Count > 0 ? _store.Reactions(chat.Id, account.Id, messages[0].Id, messages[^1].Id) : [])
            .ToLookup(reaction => reaction.Message);
        return Ok(new JsonObject
        {
            ["more"] = more,
            ["seen"] = _store.Seen(chat.Id, account.Id),
            ["messages"] = List(messages, message => new JsonObject
            {
                ["id"] = message.Id,
                ["sender"] = message.Sender,
                ["name"] = message.Name,
                ["kind"] = message.Kind,
                ["text"] = message.Text,
                ["link"] = message.Link,
                ["sent"] = message.Sent,
                ["removed"] = message.Removed,
                ["reactions"] = List(reactions[message.Id].GroupBy(reaction => reaction.Emote), group => new JsonObject
                {
                    ["emote"] = group.Key,
                    ["mine"] = group.Any(reaction => reaction.Account == account.Id),
                    ["names"] = new JsonArray([.. group.Select(reaction => (JsonNode?)reaction.Name)]),
                }),
            }),
        });
    }

    Reply Send(Account account, JsonObject? body)
    {
        if (ChatOf(account, body) is not Chat chat) return NoChat();
        if (!MayWrite(account, chat)) return Error(403, "you can only write to friends");
        string kind = Text(body, "kind") ?? "text";
        string? text = kind == "text" ? Lines(Text(body, "text")) : Line(Text(body, "text"), MaxTitle);
        string? link = Text(body, "link");
        bool valid = kind switch
        {
            "text" => text is { Length: <= MaxText },
            "join" => link is { Length: > 0 and <= MaxAddress },
            "share" => text is not null && link is { Length: <= MaxLink } && link.StartsWith(ImportScheme, StringComparison.Ordinal),
            _ => false,
        };
        if (!valid) return Error(400, text?.Length > MaxText ? "that message is too long" : "bad message");
        if (!_allow("message " + account.Id, 10, TenSeconds)) return Error(429, "slow down a bit");
        long id = _store.Send(chat.Id, account.Id, kind, text ?? "", kind == "text" ? null : link);
        TouchChat(chat.Id);
        return Ok(new JsonObject { ["id"] = id });
    }

    bool MayWrite(Account account, Chat chat) => chat.Crew || _store.Members(chat.Id).Any(member => _store.AreFriends(account.Id, member.Id));

    Reply React(Account account, JsonObject? body)
    {
        if (Number(body, "message") is not long id || _store.Message(id) is not { Removed: false } message
            || _store.Find(message.Chat, account.Id) is not Chat chat)
            return Error(404, "not found");
        if (!MayWrite(account, chat)) return Error(403, "you can only write to friends");
        if (Text(body, "emote") is not { Length: > 0 and <= MaxEmote } emote || !emote.All(letter => char.IsAsciiLetterLower(letter) || char.IsAsciiDigit(letter) || letter == '_'))
            return Error(400, "bad request");
        if (!_allow("react " + account.Id, 20, TenSeconds)) return Error(429, "slow down a bit");
        bool on = Flag(body, "on");
        if (on && _store.Emotes(id) is { Count: >= MaxEmotes } emotes && !emotes.Contains(emote)) return Error(409, "that message has enough reactions");
        if (_store.React(message, account.Id, emote, on)) TouchChat(chat.Id);
        return Ok([]);
    }

    async Task<Reply> SetPictureAsync(Account account, JsonObject? body)
    {
        if (!_allow("picture " + account.Id, 20, Hour)) return TooMany();
        if (Text(body, "png") is not string text)
        {
            if (_store.DropPicture(account.Id)) TouchKnown(account.Id);
            return Ok([]);
        }
        var png = new byte[MaxPicture];
        if (!Convert.TryFromBase64String(text, png, out int length) || !IsPicture(png.AsSpan(0, length))) return Error(400, "that picture does not work");
        png = png[..length];
        string hash = Moderation.Hash(png);
        if (await _moderation.AllowsAsync(hash, png, $"picture of {account.Name}") is not bool allowed) return Error(503, "pictures cannot be checked right now, try again later");
        if (!allowed) return Error(400, "that picture is not allowed");
        _store.SetPicture(account.Id, hash, png);
        TouchKnown(account.Id);
        return Ok(new JsonObject { ["picture"] = hash });
    }

    Reply Picture(JsonObject? body) => Text(body, "hash") is string hash && _store.Picture(hash) is byte[] png
        ? Ok(new JsonObject { ["png"] = Convert.ToBase64String(png) })
        : Error(404, "not found");

    static bool IsPicture(ReadOnlySpan<byte> png)
    {
        if (png.Length < 33 || !png.StartsWith(PngStart) || !png.Slice(12, 4).SequenceEqual("IHDR"u8)
            || BinaryPrimitives.ReadInt32BigEndian(png[16..]) != PictureSize || BinaryPrimitives.ReadInt32BigEndian(png[20..]) != PictureSize)
            return false;
        int at = PngStart.Length;
        while (at + 12 <= png.Length)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(png[at..]);
            if (size > png.Length - at - 12) return false;
            bool last = png.Slice(at + 4, 4).SequenceEqual("IEND"u8);
            at += (int)size + 12;
            if (last) return at == png.Length;
        }
        return false;
    }

    Reply Seen(Account account, JsonObject? body)
    {
        if (ChatOf(account, body) is not Chat chat || Number(body, "message") is not long message) return NoChat();
        _store.See(chat.Id, account.Id, message);
        Touch(account.Id);
        return Ok([]);
    }

    Reply Delete(Account account, JsonObject? body)
    {
        if (Number(body, "message") is not long id || _store.Message(id) is not { Removed: false } message || message.Sender != account.Id) return Error(404, "not found");
        _store.Remove(message);
        TouchChat(message.Chat);
        return Ok([]);
    }

    async Task<Reply> ReportAsync(Account account, JsonObject? body)
    {
        if (Number(body, "message") is not long id || _store.Message(id) is not { Removed: false } message || message.Sender == account.Id
            || _store.Find(message.Chat, account.Id) is null)
            return Error(404, "not found");
        if (!_allow("report " + account.Id, 10, Hour)) return TooMany();
        string reason = Line(Text(body, "reason"), MaxReason) ?? "";
        if (_store.Report(message, account.Id, reason))
        {
            Console.WriteLine($"accounts: message {message.Id} reported by {account.Id}");
            await _send(ReportsTo, CodeMail.Notice($"Reported message {message.Id}", "A message was reported",
                $"{message.Name ?? "A deleted account"} (account {message.Sender}) wrote: {message.Text} {message.Link}",
                $"Reported by {account.Name} (account {account.Id}). Reason: {(reason.Length > 0 ? reason : "none given")}"));
        }
        return Ok([]);
    }

    Reply NewCrew(Account account, JsonObject? body)
    {
        if (!_allow("crew " + account.Id, 10, Hour)) return TooMany();
        if (Line(Text(body, "name"), MaxCrewName) is not string name) return Error(400, "give the crew a name");
        if (_store.Crews(account.Id).Count >= MaxCrews) return Error(409, "you are in too many crews");
        long chat = _store.AddCrew(account.Id, name);
        Touch(account.Id);
        return Ok(new JsonObject { ["chat"] = chat });
    }

    Reply Invite(Account account, JsonObject? body)
    {
        if (CrewOf(account, body) is not Chat crew) return NoChat();
        if (Number(body, "id") is not long other || !_store.AreFriends(account.Id, other)) return Error(403, "you can only add friends");
        List<Person> members = _store.Members(crew.Id);
        if (members.Any(member => member.Id == other)) return Ok([]);
        if (members.Count >= MaxCrew) return Error(409, $"a crew has at most {MaxCrew} players");
        if (_store.Crews(other).Count >= MaxCrews) return Error(409, "that player is in too many crews");
        if (members.Any(member => _store.Blocked(member.Id, other))) return Error(409, "that player cannot join this crew");
        _store.Join(crew.Id, other);
        TouchChat(crew.Id);
        return Ok([]);
    }

    Reply Leave(Account account, JsonObject? body)
    {
        if (CrewOf(account, body) is not Chat crew) return NoChat();
        _store.Leave(crew.Id, account.Id);
        Touch(account.Id);
        TouchChat(crew.Id);
        return Ok([]);
    }

    Reply Kick(Account account, JsonObject? body)
    {
        if (CrewOf(account, body) is not Chat crew || Number(body, "id") is not long other || other == account.Id) return NoChat();
        if (crew.Owner != account.Id) return Error(403, "only the crew's owner can do that");
        _store.Leave(crew.Id, other);
        Touch(other);
        TouchChat(crew.Id);
        return Ok([]);
    }

    Reply Rename(Account account, JsonObject? body)
    {
        if (CrewOf(account, body) is not Chat crew) return NoChat();
        if (crew.Owner != account.Id) return Error(403, "only the crew's owner can do that");
        if (Line(Text(body, "name"), MaxCrewName) is not string name) return Error(400, "give the crew a name");
        _store.Rename(crew.Id, name);
        TouchChat(crew.Id);
        return Ok([]);
    }

    Reply SetPlace(Account account, JsonObject? body)
    {
        if (CrewOf(account, body) is not Chat crew) return NoChat();
        string? address = Text(body, "address") is { Length: > 0 and <= MaxAddress } given ? given : null;
        _store.SetPlace(crew.Id, address, address is null ? null : Line(Text(body, "title"), MaxTitle));
        TouchChat(crew.Id);
        return Ok([]);
    }

    Chat? ChatOf(Account account, JsonObject? body) => Number(body, "chat") is long id ? _store.Find(id, account.Id) : null;

    Chat? CrewOf(Account account, JsonObject? body) => ChatOf(account, body) is { Crew: true } crew ? crew : null;

    void Touch(params ReadOnlySpan<long> accounts)
    {
        foreach (long account in accounts) _presence.Touch(account);
    }

    void TouchFriends(long account)
    {
        foreach (Person friend in _store.Friends(account)) _presence.Touch(friend.Id);
    }

    void TouchKnown(long account)
    {
        Touch(account);
        TouchFriends(account);
        foreach (Chat crew in _store.Crews(account)) TouchChat(crew.Id);
    }

    void TouchChat(long chat)
    {
        foreach (Person member in _store.Members(chat)) _presence.Touch(member.Id);
    }

    static JsonArray List<T>(IEnumerable<T> items, Func<T, JsonObject> describe)
    {
        var list = new JsonArray();
        foreach (T item in items) list.Add((JsonNode)describe(item));
        return list;
    }

    static string? Line(string? text, int limit)
    {
        if (text is null) return null;
        string line = string.Concat(text.EnumerateRunes().Where(rune => !System.Text.Rune.IsControl(rune)).Take(limit)).Trim();
        return line.Length > 0 ? line : null;
    }

    static string? Lines(string? text)
    {
        string lines = string.Concat((text ?? "").ReplaceLineEndings("\n").Where(letter => letter == '\n' || !char.IsControl(letter))).Trim();
        return lines.Length > 0 ? lines : null;
    }

    static string? Text(JsonObject? body, string name) =>
        body?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    static long? Number(JsonObject? body, string name) =>
        body?[name] is JsonValue value && value.TryGetValue(out long number) ? number : null;

    static bool Flag(JsonObject? body, string name) =>
        body?[name] is JsonValue value && value.TryGetValue(out bool flag) && flag;

    static Reply Ok(JsonObject body) => new(200, body);
    static Reply Error(int status, string message) => new(status, new JsonObject { ["error"] = message });
    static Reply TooMany() => Error(429, "too many tries, wait a bit");
    static Reply NoChat() => Error(404, "that chat is gone");
}
