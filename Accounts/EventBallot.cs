using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenKogama.Accounts;

public sealed class EventBallot(EventEntries entries, EventDuels duels, AccountStore accounts, Func<string, int, TimeSpan, bool> allow)
{
    const string MapsPath = "/event/maps";
    const string DuelPath = "/event/duel";
    const string PlayPath = "/event/play";
    const string Checked = "checked.zip";
    const int PlaySeconds = 60;
    const int LongestGap = 30;
    const int HereSeconds = 45;
    const int StaleSeconds = 2 * 60 * 60;
    const int MaxSkips = 3;
    const int AnswersPerHour = 120;
    const int PlaysPerHour = 600;
    const int AnswersPerSource = 400;
    static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    readonly ConcurrentDictionary<string, (DateTime Written, string Sha)> _shas = [];
    readonly Lock _sync = new();

    sealed record Contest(string Id, string Title, DateTime? Began, DateTime Ends, bool Results)
    {
        public bool Open => DateTime.UtcNow < Ends;
    }

    sealed record Entry(long Id, string Folder, string Map, JsonObject Info)
    {
        public string? Server => EventEntries.Text(Info, "server");
    }

    public static bool Handles(string path) => path is MapsPath or DuelPath or PlayPath || path.StartsWith(MapsPath + "/", StringComparison.Ordinal);

    public void DeleteVoter(long account) => duels.DeleteVoter(account);

    public async Task<Reply?> ServeAsync(HttpListenerContext context, string path, string source)
    {
        if (Current() is not Contest contest) return Error(404, "there is no voting right now");
        string method = context.Request.HttpMethod;
        if (method == "GET" && path == MapsPath) return List(contest);
        if (method == "GET" && path.StartsWith(MapsPath + "/", StringComparison.Ordinal))
            return path[MapsPath.Length..].Split('/') is ["", var id, var part] && Find(contest, id) is Entry entry
                && await SendAsync(context.Response, entry, part) ? null : Error(404, "not found");
        if (path is not (DuelPath or PlayPath) || method != "POST" && (method, path) != ("GET", DuelPath)) return Error(404, "not found");
        if (AccountOf(context.Request) is not Account account) return Error(401, "sign in again");
        if (contest.Open && account.Email is null && account.Google is null && accounts.CreatedAt(account.Id) > contest.Began)
        {
            Reply unproven = Error(403, "add an email to your account to vote");
            unproven.Body["email"] = true;
            return unproven;
        }
        lock (_sync)
            return method == "GET" ? Ok(Mine(contest, account, source))
                : !contest.Open ? Error(403, "voting is over")
                : path == PlayPath ? Play(contest, account, context.Request, source)
                : Answer(contest, account, context.Request, source);
    }

    Contest? Current() =>
        entries.Current() is JsonObject feed && feed["open"]?.GetValue<bool>() != true && EventEntries.Time(feed, "voting") is DateTime ends
            ? new Contest(EventEntries.Text(feed, "id")!, EventEntries.Text(feed, "title")!, EventEntries.Time(feed, "ends"), ends, feed["results"]?.GetValueKind() == JsonValueKind.True)
            : null;

    List<Entry> Entries(Contest contest)
    {
        string folder = entries.FolderOf(contest.Id);
        return !Directory.Exists(folder) ? []
            : [.. Directory.EnumerateDirectories(folder).Select(path => Find(contest, Path.GetFileName(path))).OfType<Entry>().OrderBy(entry => entry.Id)];
    }

    Reply List(Contest contest)
    {
        List<Entry> maps = Entries(contest);
        var list = maps.Select(entry =>
        {
            string plugin = Path.Combine(entry.Folder, Checked);
            return new JsonObject
            {
                ["id"] = entry.Id,
                ["name"] = EventEntries.Text(entry.Info, "name"),
                ["author"] = EventEntries.Text(entry.Info, "account"),
                ["about"] = EventEntries.Text(entry.Info, "about"),
                ["size"] = new FileInfo(entry.Map).Length,
                ["sha256"] = ShaOf(entry.Map),
                ["picture"] = File.Exists(Path.Combine(entry.Folder, EventEntries.Picture)),
                ["plugin"] = File.Exists(plugin) ? ShaOf(plugin) : null,
                ["server"] = entry.Server,
                ["world"] = entry.Info["world"]?.DeepClone(),
            };
        }).ToList();
        bool results = !contest.Open && contest.Results;
        if (results) list = Ranked(contest, list);
        return Ok(new JsonObject
        {
            ["id"] = contest.Id,
            ["title"] = contest.Title,
            ["ends"] = contest.Ends,
            ["open"] = contest.Open,
            ["results"] = results,
            ["maps"] = new JsonArray([.. list]),
        });
    }

    List<JsonObject> Ranked(Contest contest, List<JsonObject> list)
    {
        HashSet<long> excluded = duels.Excluded(contest.Id);
        List<Duel> all = [.. duels.Duels(contest.Id).Where(duel => !excluded.Contains(duel.Voter))];
        Dictionary<long, int> ratings = EventRating.Of([.. list.Select(IdOf)], all);
        foreach (JsonObject map in list)
        {
            long id = IdOf(map);
            map["elo"] = ratings[id];
            map["rank"] = 1 + ratings.Values.Count(rating => rating > ratings[id]);
            map["won"] = all.Count(duel => duel.Winner == id);
            map["duels"] = all.Count(duel => duel.Winner is not null && duel.Has(id));
        }
        return [.. list.OrderByDescending(map => ratings[IdOf(map)])];
    }

    static long IdOf(JsonObject map) => map["id"]!.GetValue<long>();

    Reply Refuse(Contest contest, Account account, string source, string detail, int status, string message)
    {
        Note(contest, account, "refused", detail, source);
        return Error(status, message);
    }

    void Note(Contest contest, Account account, string action, string detail, string source)
    {
        duels.Note(contest.Id, account.Id, action, detail, source);
        Console.WriteLine($"event: {account.Name} {action} {detail}, from {source}");
    }

    Reply Play(Contest contest, Account account, HttpListenerRequest request, string source)
    {
        if (!allow("play " + account.Id, PlaysPerHour, Hour)) return Error(429, "too many tries, wait a bit");
        if (OpenDuel(contest, account) is not Duel duel || !long.TryParse(request.QueryString["map"], NumberStyles.None, CultureInfo.InvariantCulture, out long map) || !duel.Has(map))
            return Refuse(contest, account, source, "a play outside the pair", 404, "this map is not in your pair");
        Play? before = PlayOf(duels.Plays(contest.Id), account, map);
        duels.Played(contest.Id, account.Id, map, LongestGap);
        if (before is null || EventDuels.Now - before.Seen > LongestGap) Note(contest, account, "play", $"{map}", source);
        if (before?.Seconds < PlaySeconds && Finished(duels.Plays(contest.Id), account, map)) Note(contest, account, "played", $"{map}", source);
        return Ok(Mine(contest, account, source));
    }

    Reply Answer(Contest contest, Account account, HttpListenerRequest request, string source)
    {
        if (!allow("duel " + account.Id, AnswersPerHour, Hour) || !allow("duel from " + source, AnswersPerSource, Hour)) return Error(429, "too many tries, wait a bit");
        if (OpenDuel(contest, account) is not Duel duel) return Error(404, "you have no pair to compare");
        if (request.QueryString["skip"] is not null)
        {
            if (Skipped(duels.Duels(contest.Id), account) >= MaxSkips)
                return Refuse(contest, account, source, "a skip with none left", 403, "you cannot skip more pairs");
            duels.Close(contest.Id, duel, null);
            Note(contest, account, "skip", $"{duel.First} {duel.Second}", source);
            return Ok(Mine(contest, account, source));
        }
        if (!long.TryParse(request.QueryString["winner"], NumberStyles.None, CultureInfo.InvariantCulture, out long winner) || !duel.Has(winner))
            return Refuse(contest, account, source, "a choice outside the pair", 404, "this map is not in your pair");
        List<Play> plays = duels.Plays(contest.Id);
        if (!Finished(plays, account, duel.First) || !Finished(plays, account, duel.Second))
            return Refuse(contest, account, source, "a choice before playing", 403, "play both maps first");
        duels.Close(contest.Id, duel, winner);
        long loser = duel.Other(winner);
        Note(contest, account, "choice", $"{winner} over {loser}, played {PlayOf(plays, account, winner)?.Seconds} s and {PlayOf(plays, account, loser)?.Seconds} s, {EventDuels.Now - duel.Dealt} s after the pair", source);
        return Ok(Mine(contest, account, source));
    }

    JsonObject Mine(Contest contest, Account account, string source)
    {
        Duel? duel = contest.Open ? OpenDuel(contest, account) ?? Deal(contest, account, source) : null;
        List<Duel> all = duels.Duels(contest.Id);
        List<Play> plays = duels.Plays(contest.Id);
        JsonObject Side(long map) => new()
        {
            ["id"] = map,
            ["played"] = Finished(plays, account, map),
            ["here"] = Here(plays, account, map),
        };
        return new JsonObject
        {
            ["open"] = contest.Open,
            ["judged"] = all.Count(past => past.Voter == account.Id && past.Winner is not null),
            ["skips"] = MaxSkips - Skipped(all, account),
            ["seconds"] = PlaySeconds,
            ["maps"] = duel is null ? new JsonArray() : new JsonArray(Side(duel.First), Side(duel.Second)),
        };
    }

    Duel? OpenDuel(Contest contest, Account account)
    {
        if (duels.Duels(contest.Id).FirstOrDefault(duel => duel.Voter == account.Id && !duel.Closed) is not Duel open) return null;
        if (new[] { open.First, open.Second }.All(map => Find(contest, map.ToString(CultureInfo.InvariantCulture)) is not null)) return open;
        duels.Drop(contest.Id, open);
        return null;
    }

    Duel? Deal(Contest contest, Account account, string source)
    {
        List<Duel> all = duels.Duels(contest.Id);
        List<Play> plays = duels.Plays(contest.Id);
        List<Entry> maps = [.. Entries(contest).Where(entry => entry.Id != account.Id)];
        long now = EventDuels.Now;
        int Shown(Entry map) => all.Count(duel => duel.Has(map.Id) && (duel.Winner is not null || !duel.Closed && now - duel.Dealt < StaleSeconds));
        bool Fresh(Entry one, Entry other) => one != other && !all.Any(duel => duel.Voter == account.Id && duel.Between(one.Id, other.Id));
        bool Lively(Entry map) => map.Server is not null && Here(plays, account, map.Id) > 0 && !Finished(plays, account, map.Id);
        Entry[] order = [.. maps];
        Random.Shared.Shuffle(order);

        Entry? first = order.Where(map => maps.Any(other => Fresh(map, other))).OrderByDescending(Lively).ThenBy(Shown).FirstOrDefault();
        if (first is null) return null;
        Entry second = order.Where(map => Fresh(first, map)).OrderBy(Shown).First();
        if (Random.Shared.Next(2) == 0) (first, second) = (second, first);
        duels.Deal(contest.Id, account.Id, first.Id, second.Id);
        Note(contest, account, "pair", $"{first.Id} {second.Id}", source);
        return OpenDuel(contest, account);
    }

    static int Skipped(List<Duel> all, Account account) => all.Count(duel => duel.Voter == account.Id && duel.Closed && duel.Winner is null);

    static bool Finished(List<Play> plays, Account account, long map) =>
        PlayOf(plays, account, map)?.Seconds >= PlaySeconds;

    static Play? PlayOf(List<Play> plays, Account account, long map) => plays.FirstOrDefault(play => play.Voter == account.Id && play.Map == map);

    static int Here(List<Play> plays, Account account, long map) =>
        plays.Count(play => play.Voter != account.Id && play.Map == map && EventDuels.Now - play.Seen < HereSeconds);

    Entry? Find(Contest contest, string name)
    {
        if (!long.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out long id)) return null;
        string folder = Path.Combine(entries.FolderOf(contest.Id), id.ToString(CultureInfo.InvariantCulture));
        string info = Path.Combine(folder, EventEntries.Info);
        if (EventEntries.Maps.Select(map => Path.Combine(folder, map)).FirstOrDefault(File.Exists) is not string map || !File.Exists(info)) return null;
        try
        {
            return JsonNode.Parse(File.ReadAllText(info)) is JsonObject read ? new Entry(id, folder, map, read) : null;
        }
        catch (JsonException error)
        {
            Console.WriteLine($"event: cannot read {info}: {error.Message}");
            return null;
        }
    }

    string ShaOf(string file)
    {
        DateTime written = File.GetLastWriteTimeUtc(file);
        if (_shas.TryGetValue(file, out var known) && known.Written == written) return known.Sha;
        using FileStream stream = File.OpenRead(file);
        string sha = Convert.ToHexStringLower(SHA256.HashData(stream));
        _shas[file] = (written, sha);
        return sha;
    }

    static async Task<bool> SendAsync(HttpListenerResponse response, Entry entry, string part)
    {
        string path = part switch
        {
            "map" => entry.Map,
            "picture" => Path.Combine(entry.Folder, EventEntries.Picture),
            "plugin" => Path.Combine(entry.Folder, Checked),
            _ => "",
        };
        if (!File.Exists(path)) return false;
        await using FileStream stream = File.OpenRead(path);
        response.StatusCode = 200;
        response.ContentType = part == "picture" ? "image/jpeg" : "application/octet-stream";
        if (part == "map")
            response.AddHeader("Content-Disposition",
                $"attachment; filename*=UTF-8''{Uri.EscapeDataString(EventEntries.Text(entry.Info, "name") + Path.GetExtension(entry.Map))}");
        response.AddHeader("Cache-Control", "public, max-age=3600");
        response.AddHeader("X-Content-Type-Options", "nosniff");
        response.ContentLength64 = stream.Length;
        await stream.CopyToAsync(response.OutputStream);
        response.Close();
        return true;
    }

    Account? AccountOf(HttpListenerRequest request) => EventEntries.TokenOf(request) is string token ? accounts.Session(token) : null;

    static Reply Ok(JsonObject body) => new(200, body);

    static Reply Error(int status, string message) => new(status, new JsonObject { ["error"] = message });
}
