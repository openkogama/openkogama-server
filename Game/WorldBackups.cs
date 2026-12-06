using OpenKogama.World;

namespace OpenKogama.Game;

public static class WorldBackups
{
    const string Folder = "backups";
    const int Kept = 20;
    static readonly TimeSpan Every = TimeSpan.FromMinutes(15);
    static readonly Dictionary<int, DateTime> Last = [];

    public static void Keep(int id, BytePackerWriter data)
    {
        DateTime now = DateTime.UtcNow;
        lock (Last)
        {
            if (Last.TryGetValue(id, out DateTime last) && now - last < Every) return;
            Last[id] = now;
        }
        string path = Path.Combine(Folder, $"world-{id}-{now:yyyyMMdd-HHmmss}.bin");
        try
        {
            Directory.CreateDirectory(Folder);
            using (FileStream file = File.Create(path + ".part"))
                data.WriteTo(file);
            File.Move(path + ".part", path, overwrite: true);
            foreach (string old in Directory.GetFiles(Folder, $"world-{id}-*.bin").OrderByDescending(name => name, StringComparer.Ordinal).Skip(Kept))
                File.Delete(old);
            Console.WriteLine($"world {id}: backup {Path.GetFileName(path)}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"world {id}: backup failed, {error.Message}");
        }
    }
}
