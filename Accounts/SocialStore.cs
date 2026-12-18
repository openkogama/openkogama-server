using Microsoft.Data.Sqlite;

namespace OpenKogama.Accounts;

public sealed record Person(long Id, string Name);

public sealed record FriendRequest(long Id, string Name, bool Incoming);

public sealed record FriendHint(long Id, string Name, string Server);

public sealed record Chat(long Id, bool Crew, string? Name, long Owner, string? Place, string? PlaceTitle);

public sealed record ChatState(long Chat, long Unread, long Revision);

public sealed record Message(long Id, long Chat, long Sender, string? Name, string Kind, string Text, string? Link, long Sent, bool Removed);

public sealed record Reaction(long Message, long Account, string? Name, string Emote);

public sealed class SocialStore
{
    const string MessageColumns = "m.id, m.chat, m.sender, a.name, m.kind, m.text, m.link, m.sent, m.removed";
    const string ChatColumns = "c.id, c.pair, c.name, c.owner, c.place, c.place_title";

    readonly string _connection;

    public SocialStore(string path)
    {
        _connection = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        Execute("""
            CREATE TABLE IF NOT EXISTS friends (
                sender INTEGER NOT NULL,
                receiver INTEGER NOT NULL,
                accepted INTEGER NOT NULL DEFAULT 0,
                created INTEGER NOT NULL,
                PRIMARY KEY (sender, receiver)
            );
            CREATE INDEX IF NOT EXISTS friends_receiver ON friends (receiver);
            CREATE TABLE IF NOT EXISTS blocks (
                account INTEGER NOT NULL,
                blocked INTEGER NOT NULL,
                PRIMARY KEY (account, blocked)
            );
            CREATE TABLE IF NOT EXISTS friend_hints (
                account INTEGER NOT NULL,
                target INTEGER NOT NULL,
                server TEXT NOT NULL,
                created INTEGER NOT NULL,
                PRIMARY KEY (account, target)
            );
            CREATE TABLE IF NOT EXISTS muted_servers (
                account INTEGER NOT NULL,
                server TEXT NOT NULL,
                PRIMARY KEY (account, server)
            );
            CREATE TABLE IF NOT EXISTS chats (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                pair TEXT UNIQUE,
                name TEXT,
                owner INTEGER NOT NULL DEFAULT 0,
                place TEXT,
                place_title TEXT,
                revision INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS chat_members (
                chat INTEGER NOT NULL,
                account INTEGER NOT NULL,
                seen INTEGER NOT NULL DEFAULT 0,
                joined INTEGER NOT NULL,
                PRIMARY KEY (chat, account)
            );
            CREATE INDEX IF NOT EXISTS chat_members_account ON chat_members (account);
            CREATE TABLE IF NOT EXISTS messages (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                chat INTEGER NOT NULL,
                sender INTEGER NOT NULL,
                kind TEXT NOT NULL,
                text TEXT NOT NULL,
                link TEXT,
                sent INTEGER NOT NULL,
                removed INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS messages_chat ON messages (chat, id);
            CREATE TABLE IF NOT EXISTS reactions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                message INTEGER NOT NULL,
                account INTEGER NOT NULL,
                emote TEXT NOT NULL,
                UNIQUE (message, account, emote)
            );
            CREATE INDEX IF NOT EXISTS reactions_account ON reactions (account);
            CREATE TABLE IF NOT EXISTS pictures (
                account INTEGER PRIMARY KEY,
                hash TEXT NOT NULL,
                png BLOB NOT NULL
            );
            CREATE INDEX IF NOT EXISTS pictures_hash ON pictures (hash);
            CREATE TABLE IF NOT EXISTS message_reports (
                message INTEGER NOT NULL,
                account INTEGER NOT NULL,
                text TEXT NOT NULL,
                reason TEXT NOT NULL,
                created INTEGER NOT NULL,
                PRIMARY KEY (message, account)
            );
            """);
    }

    public Person? Person(long id) => People("SELECT id, name FROM accounts WHERE id = $id", ("$id", id)).FirstOrDefault();

    public string? Picture(long account) => Read("SELECT hash FROM pictures WHERE account = $me", reader => reader.GetString(0), ("$me", account)).FirstOrDefault();

    public byte[]? Picture(string hash) =>
        Read("SELECT png FROM pictures WHERE hash = $hash LIMIT 1", reader => reader.GetFieldValue<byte[]>(0), ("$hash", hash)).FirstOrDefault();

    public void SetPicture(long account, string hash, byte[] png) => Execute("""
        INSERT INTO pictures (account, hash, png) VALUES ($me, $hash, $png) ON CONFLICT (account) DO UPDATE SET hash = $hash, png = $png
        """, ("$me", account), ("$hash", hash), ("$png", png));

    public bool DropPicture(long account) => Changed("DELETE FROM pictures WHERE account = $me", ("$me", account)) > 0;

    public List<Person> Friends(long account) => People("""
        SELECT a.id, a.name FROM friends f JOIN accounts a ON a.id = CASE WHEN f.sender = $me THEN f.receiver ELSE f.sender END
        WHERE (f.sender = $me OR f.receiver = $me) AND f.accepted = 1 ORDER BY a.name COLLATE NOCASE
        """, ("$me", account));

    public bool AreFriends(long one, long other) => Scalar("""
        SELECT COUNT(*) FROM friends WHERE accepted = 1 AND ((sender = $a AND receiver = $b) OR (sender = $b AND receiver = $a))
        """, ("$a", one), ("$b", other)) > 0;

    public List<FriendRequest> Requests(long account) => Read("""
        SELECT a.id, a.name, f.receiver = $me FROM friends f JOIN accounts a ON a.id = CASE WHEN f.sender = $me THEN f.receiver ELSE f.sender END
        WHERE (f.sender = $me OR f.receiver = $me) AND f.accepted = 0 ORDER BY f.created DESC
        """, reader => new FriendRequest(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2) != 0), ("$me", account));

    public bool Asked(long sender, long receiver) =>
        Scalar("SELECT COUNT(*) FROM friends WHERE sender = $a AND receiver = $b AND accepted = 0", ("$a", sender), ("$b", receiver)) > 0;

    public void Ask(long sender, long receiver) => Execute("""
        INSERT INTO friends (sender, receiver, created) VALUES ($a, $b, $now) ON CONFLICT DO NOTHING
        """, ("$a", sender), ("$b", receiver), ("$now", Now()));

    public bool Accept(long sender, long receiver) => Changed("""
        UPDATE friends SET accepted = 1 WHERE sender = $a AND receiver = $b AND accepted = 0
        """, ("$a", sender), ("$b", receiver)) > 0;

    public bool Part(long one, long other) => Changed("""
        DELETE FROM friends WHERE (sender = $a AND receiver = $b) OR (sender = $b AND receiver = $a)
        """, ("$a", one), ("$b", other)) > 0;

    public bool Blocked(long one, long other) => Scalar("""
        SELECT COUNT(*) FROM blocks WHERE (account = $a AND blocked = $b) OR (account = $b AND blocked = $a)
        """, ("$a", one), ("$b", other)) > 0;

    public List<Person> Blocks(long account) => People("""
        SELECT a.id, a.name FROM blocks b JOIN accounts a ON a.id = b.blocked WHERE b.account = $me ORDER BY a.name COLLATE NOCASE
        """, ("$me", account));

    public void Block(long account, long other) => Transaction("""
        INSERT INTO blocks (account, blocked) VALUES ($a, $b) ON CONFLICT DO NOTHING;
        DELETE FROM friends WHERE (sender = $a AND receiver = $b) OR (sender = $b AND receiver = $a);
        DELETE FROM friend_hints WHERE (account = $a AND target = $b) OR (account = $b AND target = $a);
        """, ("$a", account), ("$b", other));

    public void Unblock(long account, long other) =>
        Execute("DELETE FROM blocks WHERE account = $a AND blocked = $b", ("$a", account), ("$b", other));

    public List<FriendHint> Hints(long account) => Read("""
        SELECT a.id, a.name, h.server FROM friend_hints h JOIN accounts a ON a.id = h.target WHERE h.account = $me ORDER BY h.created
        """, reader => new FriendHint(reader.GetInt64(0), reader.GetString(1), reader.GetString(2)), ("$me", account));

    public void Hint(long account, long target, string server) => Execute("""
        INSERT INTO friend_hints (account, target, server, created) VALUES ($a, $b, $server, $now) ON CONFLICT DO NOTHING
        """, ("$a", account), ("$b", target), ("$server", server), ("$now", Now()));

    public bool DropHint(long account, long target) =>
        Changed("DELETE FROM friend_hints WHERE account = $a AND target = $b", ("$a", account), ("$b", target)) > 0;

    public bool Muted(long account, string server) =>
        Scalar("SELECT COUNT(*) FROM muted_servers WHERE account = $a AND server = $server", ("$a", account), ("$server", server)) > 0;

    public void Mute(long account, string server) => Transaction("""
        INSERT INTO muted_servers (account, server) VALUES ($a, $server) ON CONFLICT DO NOTHING;
        DELETE FROM friend_hints WHERE account = $a AND server = $server;
        """, ("$a", account), ("$server", server));

    public long Direct(long one, long other)
    {
        string pair = $"{Math.Min(one, other)}:{Math.Max(one, other)}";
        Transaction("""
            INSERT INTO chats (pair) VALUES ($pair) ON CONFLICT DO NOTHING;
            INSERT INTO chat_members (chat, account, joined) SELECT id, $a, $now FROM chats WHERE pair = $pair ON CONFLICT DO NOTHING;
            INSERT INTO chat_members (chat, account, joined) SELECT id, $b, $now FROM chats WHERE pair = $pair ON CONFLICT DO NOTHING;
            """, ("$pair", pair), ("$a", one), ("$b", other), ("$now", Now()));
        return Scalar("SELECT id FROM chats WHERE pair = $pair", ("$pair", pair));
    }

    public long AddCrew(long owner, string name)
    {
        long id = Scalar("INSERT INTO chats (name, owner) VALUES ($name, $owner) RETURNING id", ("$name", name), ("$owner", owner));
        Join(id, owner);
        return id;
    }

    public void Join(long chat, long account) => Execute("""
        INSERT INTO chat_members (chat, account, seen, joined)
        VALUES ($chat, $account, (SELECT COALESCE(MAX(id), 0) FROM messages WHERE chat = $chat), $now) ON CONFLICT DO NOTHING
        """, ("$chat", chat), ("$account", account), ("$now", Now()));

    public void Leave(long chat, long account) => Transaction("""
        DELETE FROM chat_members WHERE chat = $chat AND account = $account;
        UPDATE chats SET owner = COALESCE((SELECT account FROM chat_members WHERE chat = $chat ORDER BY joined, account LIMIT 1), 0)
            WHERE id = $chat AND owner = $account;
        DELETE FROM reactions WHERE message IN (SELECT id FROM messages WHERE chat = $chat)
            AND NOT EXISTS (SELECT 1 FROM chat_members WHERE chat = $chat);
        DELETE FROM messages WHERE chat = $chat AND NOT EXISTS (SELECT 1 FROM chat_members WHERE chat = $chat);
        DELETE FROM chats WHERE id = $chat AND NOT EXISTS (SELECT 1 FROM chat_members WHERE chat = $chat);
        """, ("$chat", chat), ("$account", account));

    public void Rename(long chat, string name) => Execute("UPDATE chats SET name = $name WHERE id = $chat", ("$chat", chat), ("$name", name));

    public void SetPlace(long chat, string? address, string? title) => Execute("UPDATE chats SET place = $place, place_title = $title WHERE id = $chat",
        ("$chat", chat), ("$place", Value(address)), ("$title", Value(title)));

    public Chat? Find(long chat, long member) => Chats("WHERE c.id = $chat AND m.account = $me", ("$chat", chat), ("$me", member)).FirstOrDefault();

    public List<Chat> Crews(long member) => Chats("WHERE m.account = $me AND c.pair IS NULL ORDER BY c.name COLLATE NOCASE, c.id", ("$me", member));

    public List<Person> Members(long chat) => People("""
        SELECT a.id, a.name FROM chat_members m JOIN accounts a ON a.id = m.account WHERE m.chat = $chat ORDER BY a.name COLLATE NOCASE
        """, ("$chat", chat));

    public Dictionary<long, ChatState> States(long account) => Read("""
        SELECT c.chat,
            (SELECT COUNT(*) FROM messages m WHERE m.chat = c.chat AND m.id > c.seen AND m.sender <> $me AND m.removed = 0
                AND m.sender NOT IN (SELECT blocked FROM blocks WHERE account = $me)),
            h.revision
        FROM chat_members c JOIN chats h ON h.id = c.chat WHERE c.account = $me
        """, reader => new ChatState(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)), ("$me", account)).ToDictionary(state => state.Chat);

    public long Seen(long chat, long account) =>
        Read("SELECT seen FROM chat_members WHERE chat = $chat AND account = $me", reader => reader.GetInt64(0), ("$chat", chat), ("$me", account)).FirstOrDefault();

    public Dictionary<long, long> Directs(long account) => Read("""
        SELECT o.account, c.id FROM chat_members m JOIN chats c ON c.id = m.chat AND c.pair IS NOT NULL
        JOIN chat_members o ON o.chat = c.id AND o.account <> $me WHERE m.account = $me
        """, reader => (Other: reader.GetInt64(0), Chat: reader.GetInt64(1)), ("$me", account)).ToDictionary(entry => entry.Other, entry => entry.Chat);

    public long Send(long chat, long sender, string kind, string text, string? link)
    {
        long id = Scalar("""
            INSERT INTO messages (chat, sender, kind, text, link, sent) VALUES ($chat, $sender, $kind, $text, $link, $now) RETURNING id
            """, ("$chat", chat), ("$sender", sender), ("$kind", kind), ("$text", text), ("$link", Value(link)), ("$now", Now()));
        Execute("UPDATE chats SET revision = revision + 1 WHERE id = $chat", ("$chat", chat));
        See(chat, sender, id);
        return id;
    }

    public List<Message> Messages(long chat, long reader, long before, int take) => MessagesOf($"""
        WHERE m.chat = $chat AND m.id < $before AND m.sender NOT IN (SELECT blocked FROM blocks WHERE account = $me)
        ORDER BY m.id DESC LIMIT $take
        """, ("$chat", chat), ("$me", reader), ("$before", before), ("$take", take));

    public Message? Message(long id) => MessagesOf("WHERE m.id = $id", ("$id", id)).FirstOrDefault();

    public void Remove(Message message) => Transaction("""
        UPDATE messages SET removed = 1, text = '', link = NULL WHERE id = $id;
        DELETE FROM reactions WHERE message = $id;
        UPDATE chats SET revision = revision + 1 WHERE id = $chat;
        """, ("$id", message.Id), ("$chat", message.Chat));

    public List<Reaction> Reactions(long chat, long reader, long first, long last) => Read("""
        SELECT r.message, r.account, a.name, r.emote FROM reactions r JOIN messages m ON m.id = r.message LEFT JOIN accounts a ON a.id = r.account
        WHERE m.chat = $chat AND m.id BETWEEN $first AND $last AND r.account NOT IN (SELECT blocked FROM blocks WHERE account = $me) ORDER BY r.id
        """, row => new Reaction(row.GetInt64(0), row.GetInt64(1), Optional(row, 2), row.GetString(3)),
        ("$chat", chat), ("$me", reader), ("$first", first), ("$last", last));

    public List<string> Emotes(long message) =>
        Read("SELECT DISTINCT emote FROM reactions WHERE message = $message", row => row.GetString(0), ("$message", message));

    public bool React(Message message, long account, string emote, bool on)
    {
        string sql = on
            ? "INSERT INTO reactions (message, account, emote) VALUES ($message, $account, $emote) ON CONFLICT DO NOTHING"
            : "DELETE FROM reactions WHERE message = $message AND account = $account AND emote = $emote";
        if (Changed(sql, ("$message", message.Id), ("$account", account), ("$emote", emote)) == 0) return false;
        Execute("UPDATE chats SET revision = revision + 1 WHERE id = $chat", ("$chat", message.Chat));
        return true;
    }

    public void See(long chat, long account, long message) => Execute("""
        UPDATE chat_members SET seen = MAX(seen, MIN($message, (SELECT COALESCE(MAX(id), 0) FROM messages WHERE chat = $chat)))
        WHERE chat = $chat AND account = $account
        """, ("$chat", chat), ("$account", account), ("$message", message));

    public bool Report(Message message, long account, string reason) => Changed("""
        INSERT INTO message_reports (message, account, text, reason, created) VALUES ($message, $account, $text, $reason, $now) ON CONFLICT DO NOTHING
        """, ("$message", message.Id), ("$account", account), ("$text", message.Text), ("$reason", reason), ("$now", Now())) > 0;

    public List<long> Forget(long account)
    {
        List<long> touched = Read("""
            SELECT DISTINCT o.account FROM chat_members m JOIN chat_members o ON o.chat = m.chat AND o.account <> $me WHERE m.account = $me
            UNION SELECT CASE WHEN sender = $me THEN receiver ELSE sender END FROM friends WHERE sender = $me OR receiver = $me
            """, reader => reader.GetInt64(0), ("$me", account));
        foreach (long chat in Read("SELECT chat FROM chat_members WHERE account = $me", reader => reader.GetInt64(0), ("$me", account)))
            Leave(chat, account);
        Transaction("""
            DELETE FROM friends WHERE sender = $me OR receiver = $me;
            DELETE FROM blocks WHERE account = $me OR blocked = $me;
            DELETE FROM friend_hints WHERE account = $me OR target = $me;
            DELETE FROM muted_servers WHERE account = $me;
            DELETE FROM reactions WHERE account = $me;
            DELETE FROM pictures WHERE account = $me;
            """, ("$me", account));
        return touched;
    }

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    static object Value(string? text) => (object?)text ?? DBNull.Value;

    static string? Optional(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

    List<Person> People(string sql, params (string Name, object Value)[] parameters) =>
        Read(sql, reader => new Person(reader.GetInt64(0), reader.GetString(1)), parameters);

    List<Chat> Chats(string where, params (string Name, object Value)[] parameters) => Read(
        $"SELECT {ChatColumns} FROM chats c JOIN chat_members m ON m.chat = c.id {where}",
        reader => new Chat(reader.GetInt64(0), reader.IsDBNull(1), Optional(reader, 2), reader.GetInt64(3), Optional(reader, 4), Optional(reader, 5)), parameters);

    List<Message> MessagesOf(string where, params (string Name, object Value)[] parameters) => Read(
        $"SELECT {MessageColumns} FROM messages m LEFT JOIN accounts a ON a.id = m.sender {where}",
        reader => new Message(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), Optional(reader, 3), reader.GetString(4), reader.GetString(5),
            Optional(reader, 6), reader.GetInt64(7), reader.GetInt64(8) != 0), parameters);

    List<T> Read<T>(string sql, Func<SqliteDataReader, T> row, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, sql, parameters);
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(row(reader));
        return rows;
    }

    long Scalar(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, sql, parameters);
        return (long)command.ExecuteScalar()!;
    }

    int Changed(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    void Execute(string sql, params (string Name, object Value)[] parameters) => Changed(sql, parameters);

    void Transaction(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = Command(connection, sql, parameters);
        command.Transaction = transaction;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        return connection;
    }

    static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters) command.Parameters.AddWithValue(name, value);
        return command;
    }
}
