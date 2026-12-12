using Microsoft.Data.Sqlite;

namespace OpenKogama.Storage;

public static class Backups
{
    const int Keep = 3;

    public static void Make(string database, string folder)
    {
        string build = typeof(Backups).Assembly.ManifestModule.ModuleVersionId.ToString();
        string marker = Path.Combine(folder, "build.txt");

        try
        {
            if (!File.Exists(database) || (File.Exists(marker) && File.ReadAllText(marker) == build)) return;
            Directory.CreateDirectory(folder);
            string copy = Path.Combine(folder, $"server-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db");
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString()))
            {
                connection.Open();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "VACUUM INTO $copy";
                command.Parameters.AddWithValue("$copy", copy);
                command.ExecuteNonQuery();
            }
            File.WriteAllText(marker, build);

            foreach (string old in Directory.GetFiles(folder, "server-*.db").OrderDescending().Skip(Keep))
                File.Delete(old);
            Console.WriteLine($"backup of {database} saved to {copy}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            Console.WriteLine($"backup of {database} failed: {e.Message}");
        }
    }
}
