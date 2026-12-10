namespace OpenKogama.Api;

public interface IScripts
{
    IReadOnlyList<string> All { get; }
    bool Add(string name, IReadOnlyDictionary<string, byte[]> files);
    bool Remove(string name);
    IReadOnlyList<string> Files { get; }
    string? AddFile(byte[] data);
    string? AddFile(string path);
    bool RemoveFile(string id);
}
