namespace OpenKogama.Storage;

public sealed record StoredWorld(int Id, string Name, int Owner, byte[] Data);

public sealed record WorldInfo(int Id, string Name, int Owner, string SavedAt, string? PublishedAt, string? PlayedAt, bool Platformer = false);

public interface IWorldStore
{
    List<WorldInfo> List();
    StoredWorld? World(int id);
    byte[]? Published(int id);
    List<byte[]> PlayStates(int id);
    int Create(string name, int owner, byte[] data);
    void SaveWorld(StoredWorld world);
    void SaveWorld(int id, string name, int owner, World.BytePackerWriter data) => SaveWorld(new StoredWorld(id, name, owner, data.ToArray()));
    void Publish(int id, byte[] data);
    void SavePlayState(int id, byte[] data);
    void MarkPlayed(int id);
    bool Rename(int id, string name);
    bool Platformer(int id);
    bool SetPlatformer(int id, bool platformer);
    byte[]? Mood(int id, bool play);
    void SetMood(int id, byte[]? mood);
    bool Delete(int id);
}
