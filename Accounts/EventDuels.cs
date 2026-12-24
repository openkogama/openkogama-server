using Microsoft.Data.Sqlite;

namespace OpenKogama.Accounts;

public sealed record Duel(long Voter, long First, long Second, long Dealt, long? Winner, bool Closed)
{
    public bool Has(long map) => First == map || Second == map;
    public bool Between(long one, long other) => Has(one) && Has(other);
    public long Other(long map) => First == map ? Second : First;
}

public sealed record Play(long Voter, long Map, long Seconds, long Seen);

public sealed record Trace(long At, long Voter, string Action, string Detail, string Source);

public sealed class EventDuels
{
    const long TraceLife = 30 * 24 * 60 * 60;

    readonly string _connection;

    public EventDuels(string path)
    {
        _connection = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        Execute("""
            CREATE TABLE IF NOT EXISTS event_duels (
                event_id TEXT NOT NULL,
                voter_id INTEGER NOT NULL,
                first_id INTEGER NOT NULL,
                second_id INTEGER NOT NULL,
                dealt INTEGER NOT NULL,
                winner_id INTEGER,
                closed INTEGER,
                PRIMARY KEY (event_id, voter_id, first_id, second_id)
            );
            CREATE TABLE IF NOT EXISTS event_plays (
                event_id TEXT NOT NULL,
                voter_id INTEGER NOT NULL,
                entry_id INTEGER NOT NULL,
                seconds INTEGER NOT NULL,
                seen INTEGER NOT NULL,
                PRIMARY KEY (event_id, voter_id, entry_id)
            );
            CREATE TABLE IF NOT EXISTS event_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                at INTEGER NOT NULL,
                event_id TEXT NOT NULL,
                voter_id INTEGER NOT NULL,
                action TEXT NOT NULL,
                detail TEXT NOT NULL,
                source TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS event_excluded (
                event_id TEXT NOT NULL,
                voter_id INTEGER NOT NULL,
                PRIMARY KEY (event_id, voter_id)
            );
            """);
    }

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public List<Duel> Duels(string contest) => Read(
        "SELECT voter_id, first_id, second_id, dealt, winner_id, closed FROM event_duels WHERE event_id = $event",
        row => new Duel(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), row.IsDBNull(4) ? null : row.GetInt64(4), !row.IsDBNull(5)),
        ("$event", contest));

    public List<Play> Plays(string contest) => Read(
        "SELECT voter_id, entry_id, seconds, seen FROM event_plays WHERE event_id = $event",
        row => new Play(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3)),
        ("$event", contest));

    public void Deal(string contest, long voter, long first, long second) => Execute(
        "INSERT INTO event_duels (event_id, voter_id, first_id, second_id, dealt) VALUES ($event, $voter, $first, $second, $now)",
        ("$event", contest), ("$voter", voter), ("$first", first), ("$second", second), ("$now", Now));

    public void Close(string contest, Duel duel, long? winner) => Execute("""
        UPDATE event_duels SET winner_id = $winner, closed = $now
        WHERE event_id = $event AND voter_id = $voter AND first_id = $first AND second_id = $second
        """, ("$event", contest), ("$voter", duel.Voter), ("$first", duel.First), ("$second", duel.Second),
        ("$winner", (object?)winner ?? DBNull.Value), ("$now", Now));

    public void Drop(string contest, Duel duel) => Execute(
        "DELETE FROM event_duels WHERE event_id = $event AND voter_id = $voter AND first_id = $first AND second_id = $second",
        ("$event", contest), ("$voter", duel.Voter), ("$first", duel.First), ("$second", duel.Second));

    public void Played(string contest, long voter, long map, int longestGap) => Execute("""
        INSERT INTO event_plays (event_id, voter_id, entry_id, seconds, seen) VALUES ($event, $voter, $map, 0, $now)
        ON CONFLICT (event_id, voter_id, entry_id) DO UPDATE SET
            seconds = seconds + CASE WHEN $now - seen BETWEEN 0 AND $gap THEN $now - seen ELSE 0 END, seen = $now
        """, ("$event", contest), ("$voter", voter), ("$map", map), ("$gap", longestGap), ("$now", Now));

    public void DeleteVoter(long voter) => Execute("""
        DELETE FROM event_duels WHERE voter_id = $voter;
        DELETE FROM event_plays WHERE voter_id = $voter;
        DELETE FROM event_log WHERE voter_id = $voter;
        DELETE FROM event_excluded WHERE voter_id = $voter;
        """, ("$voter", voter));

    public void Note(string contest, long voter, string action, string detail, string source) => Execute("""
        DELETE FROM event_log WHERE at < $old;
        INSERT INTO event_log (at, event_id, voter_id, action, detail, source) VALUES ($now, $event, $voter, $action, $detail, $source);
        """, ("$old", Now - TraceLife), ("$now", Now), ("$event", contest), ("$voter", voter), ("$action", action), ("$detail", detail), ("$source", source));

    public List<Trace> Traces(string contest) => Read(
        "SELECT at, voter_id, action, detail, source FROM event_log WHERE event_id = $event ORDER BY id",
        row => new Trace(row.GetInt64(0), row.GetInt64(1), row.GetString(2), row.GetString(3), row.GetString(4)),
        ("$event", contest));

    public HashSet<long> Excluded(string contest) =>
        [.. Read("SELECT voter_id FROM event_excluded WHERE event_id = $event", row => row.GetInt64(0), ("$event", contest))];

    public void Exclude(string contest, long voter, bool excluded) => Execute(
        excluded ? "INSERT OR IGNORE INTO event_excluded (event_id, voter_id) VALUES ($event, $voter)" : "DELETE FROM event_excluded WHERE event_id = $event AND voter_id = $voter",
        ("$event", contest), ("$voter", voter));

    List<T> Read<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, sql, parameters);
        using SqliteDataReader reader = command.ExecuteReader();
        List<T> rows = [];
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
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
