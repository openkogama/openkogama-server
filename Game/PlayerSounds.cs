using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenKogama.Game;

public static partial class PlayerSounds
{
    public sealed record Sound(int Id, int Owner, string Name, string Path);

    const int FirstId = 2_000_000;
    const int MaxBytes = 5 * 1024 * 1024;
    const int MaxPerPlayer = 20;
    const long MaxTotal = 300L * 1024 * 1024;
    const int MaxName = 80;
    const int AmbientAudio = 1;
    const int CustomCategory = 10;
    const string Index = "sounds.json";
    const string Prefix = "generated/audio/";

    static readonly object Sync = new();
    static List<Sound> _sounds = [];
    static string _folder = "player-sounds";

    public static bool On { get; set; } = true;

    public static void Load(string folder)
    {
        lock (Sync)
        {
            _folder = folder;
            string index = Path.Combine(folder, Index);
            _sounds = File.Exists(index) ? JsonSerializer.Deserialize<List<Sound>>(File.ReadAllText(index)) ?? [] : [];
        }
    }

    public static (Sound? Sound, string? Error) Add(int owner, string file, byte[] data)
    {
        if (!On) return (null, "This server does not take music from players.");
        if (data.Length is 0 or > MaxBytes) return (null, "Choose an audio file up to 5 MB.");
        file = file.Replace('\\', '/')[(file.Replace('\\', '/').LastIndexOf('/') + 1)..];
        string format = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
        if (format is not ("mp3" or "ogg")) return (null, "Choose an MP3 or OGG file.");
        if (!Holds(data, format)) return (null, format == "ogg" ? "Choose an OGG file with Vorbis audio." : "The file is not a valid MP3.");
        string name = new string([.. Path.GetFileNameWithoutExtension(file).Where(letter => !char.IsControl(letter)).Take(MaxName)]).Trim();
        if (name.Length == 0) name = "Music";
        if (PublicList.TitleFilter.Blocks(name)) return (null, "Choose another name for the file.");

        lock (Sync)
        {
            if (_sounds.Count(sound => sound.Owner == owner) >= MaxPerPlayer) return (null, $"You already have {MaxPerPlayer} sounds on this server.");
            Directory.CreateDirectory(_folder);
            if (new DirectoryInfo(_folder).EnumerateFiles().Sum(saved => saved.Length) + data.Length > MaxTotal) return (null, "This server has no more room for music.");
            string stored = Guid.NewGuid().ToString("N") + "." + format;
            File.WriteAllBytes(Path.Combine(_folder, stored), data);
            var added = new Sound(_sounds.Count == 0 ? FirstId : _sounds.Max(sound => sound.Id) + 1, owner, name, Prefix + stored);
            List<Sound> all = [.. _sounds, added];
            string index = Path.Combine(_folder, Index);
            File.WriteAllText(index + ".tmp", JsonSerializer.Serialize(all));
            File.Move(index + ".tmp", index, overwrite: true);
            _sounds = all;
            return (added, null);
        }
    }

    static bool Holds(ReadOnlySpan<byte> data, string format) => format == "ogg"
        ? data.StartsWith("OggS"u8) && data[..Math.Min(data.Length, 128)].IndexOf("vorbis"u8) > 0
        : data.StartsWith("ID3"u8) || data.Length > 1 && data[0] == 0xFF && (data[1] & 0xE0) == 0xE0;

    public static IEnumerable<StreamingAsset> Listed(Player? player, object? types)
    {
        if (player?.UploadsSounds != true || types is int[] { Length: > 0 } wanted && !wanted.Contains(AmbientAudio)) return [];
        lock (Sync) return [.. _sounds.Where(sound => sound.Owner == player.ProfileId).Select(Listing)];
    }

    public static StreamingAsset Listing(Sound sound) => new()
    {
        Id = sound.Id,
        Type = AmbientAudio,
        Category = CustomCategory,
        Name = sound.Name,
        Path = sound.Path,
    };

    public static string? FileAt(string path)
    {
        if (!Address().IsMatch(path)) return null;
        string file = Path.Combine(_folder, path[(path.LastIndexOf('/') + 1)..]);
        return File.Exists(file) ? file : null;
    }

    [GeneratedRegex(@"^/generated/audio/[0-9a-f]{32}\.(mp3|ogg)$")]
    private static partial Regex Address();
}
