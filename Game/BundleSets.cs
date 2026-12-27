using System.Text.Json;
using OpenKogama.Web;

namespace OpenKogama.Game;

public static class BundleSets
{
    sealed record Range(string From, string Set);
    sealed record Config(Dictionary<string, string> Sets, List<Range> Ranges, Dictionary<string, string> Builds, Dictionary<string, string>? Engines, Dictionary<string, string>? Renamed);

    static readonly Config Loaded = JsonSerializer.Deserialize<Config>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "streaming", "bundles.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    public static IReadOnlyDictionary<string, string> Roots => Loaded.Sets;

    public static string EngineOf(string set) => Loaded.Engines?.GetValueOrDefault(set) ?? "5";

    public static string FileOf(string file) => Loaded.Renamed?.GetValueOrDefault(file) ?? file;

    public const string Regama = "regama";

    sealed record Rebuilt(string Root, Dictionary<string, string> Files);

    static readonly Rebuilt RegamaBundles = JsonSerializer.Deserialize<Rebuilt>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "streaming", "regama.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    public static string RegamaRoot => RegamaBundles.Root;

    public static string? RegamaFile(string file) => RegamaBundles.Files.GetValueOrDefault(FromRegama(file));

    // Unity caches bundles by their file name alone, so those of another engine need names of their own.
    const string Extension = ".unity3d", RebuiltExtension = "-u6" + Extension;

    public static string ToRegama(string file) => RegamaBundles.Files.ContainsKey(file) ? file[..^Extension.Length] + RebuiltExtension : file;

    public static string FromRegama(string file) => file.EndsWith(RebuiltExtension, StringComparison.Ordinal) ? file[..^RebuiltExtension.Length] + Extension : file;

    public static string? For(string build, string? unity = null)
    {
        if (Loaded.Builds.TryGetValue(build, out string? exact)) return exact;
        if (!Version.TryParse(build, out Version? version)) return null;
        string? set = Loaded.Ranges.LastOrDefault(range => version >= Version.Parse(range.From))?.Set;
        if (ClientEngines.Engine(unity) is not string engine || set is null || EngineOf(set) == engine) return set;
        List<string> matching = [.. Loaded.Sets.Keys.Where(name => EngineOf(name) == engine).OrderBy(Number)];
        if (matching.Count == 0) return set;
        return Loaded.Ranges.LastOrDefault(range => version >= Version.Parse(range.From) && matching.Contains(range.Set))?.Set ?? matching[^1];
    }

    static int Number(string set) => int.TryParse(set.TrimStart('v'), out int number) ? number : 0;

    public const string WebGL = "-webgl";

    public static List<string> Installed(string client)
    {
        string build = client.Split('@')[0];
        string? unity = client.Contains('@') ? client[(client.IndexOf('@') + 1)..] : null;
        if (Kogama.Protocols.ProtocolTable.Resolve(build) is string table && Kogama.Protocols.ProtocolTable.IsLegacy(table)) return ["2015"];
        string? engine = ClientEngines.Engine(unity);
        IEnumerable<string> rebuilt = ClientEngines.Regama(build, unity) ? [Regama] : [];
        return [.. rebuilt.Append(For(build, unity) ?? "2015")
            .Concat(Loaded.Ranges.Where(range => range.From.StartsWith(build + ".") && (engine is null || EngineOf(range.Set) == engine)).Select(range => range.Set))
            .Distinct()];
    }

    public static string WebGLRoot(string root) => root.Replace("/kogama_assets_u5/", "/kogama_assets_u5_webgl/");

    public const string Legacy = "2015";

    public static string Url(string build, bool webgl = false, string? unity = null, string? root = null)
    {
        root ??= SessionLocator.PublicUrl;
        if (ClientEngines.Regama(build, unity)) return $"{root}/bundles-{Regama}/";
        return For(build, unity) is string set ? $"{root}/bundles-{set}{(webgl ? WebGL : "")}/"
            : webgl ? $"{root}/bundles-{Legacy}{WebGL}/" : $"{root}/bundles/";
    }
}
