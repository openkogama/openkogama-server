using Microsoft.Data.Sqlite;

namespace OpenKogama.Storage;

public sealed class SqliteWorldStore(Database database) : IWorldStore
{
    public List<WorldInfo> List()
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, owner, saved_at, published_at, played_at, platformer FROM worlds ORDER BY played_at IS NULL, played_at DESC, id";
        using SqliteDataReader reader = command.ExecuteReader();

        var worlds = new List<WorldInfo>();
        while (reader.Read())
            worlds.Add(new WorldInfo(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetInt32(6) != 0));
        return worlds;
    }

    public int Create(string name, int owner, byte[] data)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO worlds (name, owner, saved_at, played_at, data) VALUES ($name, $owner, $savedAt, $savedAt, $data)
            RETURNING id
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$savedAt", DateTime.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$data", data);
        int id = (int)(long)command.ExecuteScalar()!;
        Revision.Bump();
        return id;
    }

    public StoredWorld? World(int id)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT name, owner, data FROM worlds WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using SqliteDataReader reader = command.ExecuteReader();

        if (!reader.Read()) return null;
        return new StoredWorld(id, reader.GetString(0), reader.GetInt32(1), (byte[])reader[2]);
    }

    public void SaveWorld(StoredWorld world)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO worlds (id, name, owner, saved_at, data)
            VALUES ($id, $name, $owner, $savedAt, $data)
            ON CONFLICT (id) DO UPDATE SET
                saved_at = excluded.saved_at, data = excluded.data
            """;
        command.Parameters.AddWithValue("$id", world.Id);
        command.Parameters.AddWithValue("$name", world.Name);
        command.Parameters.AddWithValue("$owner", world.Owner);
        command.Parameters.AddWithValue("$savedAt", DateTime.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$data", world.Data);
        command.ExecuteNonQuery();
    }

    public void SaveWorld(int id, string name, int owner, World.BytePackerWriter data)
    {
        using SqliteConnection connection = database.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO worlds (id, name, owner, saved_at, data)
                VALUES ($id, $name, $owner, $savedAt, zeroblob($length))
                ON CONFLICT (id) DO UPDATE SET
                    saved_at = excluded.saved_at, data = excluded.data
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$owner", owner);
            command.Parameters.AddWithValue("$savedAt", DateTime.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("$length", data.Length);
            command.ExecuteNonQuery();
        }
        using (var blob = new SqliteBlob(connection, "worlds", "data", id))
            data.WriteTo(blob);
        transaction.Commit();
    }

    public byte[]? Published(int id)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT published_data FROM worlds WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() as byte[];
    }

    public void Publish(int id, byte[] data)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE worlds SET published_data = $data, published_mood = mood, published_at = $publishedAt, play_data = NULL, play_backup = NULL WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$data", data);
        command.Parameters.AddWithValue("$publishedAt", DateTime.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
        Revision.Bump();
    }

    public List<byte[]> PlayStates(int id)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT play_data, play_backup FROM worlds WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using SqliteDataReader reader = command.ExecuteReader();

        var states = new List<byte[]>();
        if (reader.Read())
            for (int i = 0; i < 2; i++)
                if (!reader.IsDBNull(i)) states.Add((byte[])reader[i]);
        return states;
    }

    public void SavePlayState(int id, byte[] data)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE worlds SET play_backup = play_data, play_data = $data WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$data", data);
        command.ExecuteNonQuery();
    }

    public void MarkPlayed(int id)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE worlds SET played_at = $playedAt WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$playedAt", DateTime.UtcNow.ToString("O"));
        Changed(command.ExecuteNonQuery() > 0);
    }

    public bool Rename(int id, string name)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE worlds SET name = $name WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        return Changed(command.ExecuteNonQuery() > 0);
    }

    public bool Platformer(int id)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT platformer FROM worlds WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is long platformer && platformer != 0;
    }

    public bool SetPlatformer(int id, bool platformer)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE worlds SET platformer = $platformer WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$platformer", platformer ? 1 : 0);
        return Changed(command.ExecuteNonQuery() > 0);
    }

    public byte[]? Mood(int id, bool play)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = play ? "SELECT CASE WHEN published_at IS NULL THEN mood ELSE published_mood END FROM worlds WHERE id = $id" : "SELECT mood FROM worlds WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() as byte[];
    }

    public void SetMood(int id, byte[]? mood)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE worlds SET mood = $mood WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$mood", (object?)mood ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public bool Delete(int id)
    {
        using SqliteConnection connection = database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "DELETE FROM worlds WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return Changed(command.ExecuteNonQuery() > 0);
    }

    static bool Changed(bool changed)
    {
        if (changed) Revision.Bump();
        return changed;
    }
}
