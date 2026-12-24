using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using OpenKogama.P2p;

namespace OpenKogama.Accounts;

public static class EventReport
{
    const int NewAccountHours = 24;
    const int HurrySeconds = 75;
    const int HurryMaps = 4;
    const int ManyRefused = 5;
    const int FewestChoices = 3;
    const int NamesShown = 8;

    sealed record Voter(Account Account, List<Duel> Chosen, List<Trace> Traces, HashSet<string> Places, string? Email)
    {
        public long Id => Account.Id;
    }

    public static int Run(string[] options)
    {
        string db = Tunnel.Option(options, "db") ?? "accounts.db";
        if (!File.Exists(db)) return Fail($"there is no {db}");
        var accounts = new AccountStore(db);
        var duels = new EventDuels(db);
        var entries = new EventEntries(Tunnel.Option(options, "events") ?? "events", accounts, (_, _, _) => true);
        if (entries.Current() is not JsonObject feed || EventEntries.Text(feed, "id") is not string contest) return Fail("there is no event");

        foreach ((string option, bool exclude) in new[] { ("exclude", true), ("include", false) })
        {
            if (Tunnel.Option(options, option) is not string names) continue;
            foreach (string name in names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (accounts.ByName(name) is not Account account) return Fail($"there is no account {name}");
                duels.Exclude(contest, account.Id, exclude);
                Console.WriteLine($"{account.Name} {(exclude ? "no longer counts" : "counts again")}");
            }
        }
        if (Tunnel.Option(options, "log") is string who)
        {
            if (accounts.ByName(who) is not Account account) return Fail($"there is no account {who}");
            foreach (Trace trace in duels.Traces(contest).Where(trace => trace.Voter == account.Id))
                Console.WriteLine($"{Time(trace.At)}  {trace.Action,-8} {trace.Detail}  {trace.Source}");
            return 0;
        }

        Dictionary<long, string> maps = Maps(entries.FolderOf(contest));
        HashSet<long> excluded = duels.Excluded(contest);
        List<Duel> all = [.. duels.Duels(contest).Where(duel => duel.Winner is not null)];
        Standings(maps, [.. all.Where(duel => !excluded.Contains(duel.Voter))]);
        Suspects(accounts, duels, contest, maps, all, excluded);
        return 0;
    }

    static void Standings(Dictionary<long, string> maps, List<Duel> counted)
    {
        Console.WriteLine($"{counted.Count} choices of {counted.Select(duel => duel.Voter).Distinct().Count()} players count");
        Dictionary<long, int> ratings = EventRating.Of([.. maps.Keys], counted);
        foreach ((long map, int rating) in ratings.OrderByDescending(pair => pair.Value))
            Console.WriteLine($"  {rating,5}  won {counted.Count(duel => duel.Winner == map),3} of {counted.Count(duel => duel.Has(map)),3}  {maps[map]} ({map})");
    }

    static void Suspects(AccountStore accounts, EventDuels duels, string contest, Dictionary<long, string> maps, List<Duel> all, HashSet<long> excluded)
    {
        ILookup<long, Trace> traces = duels.Traces(contest).ToLookup(trace => trace.Voter);
        List<Play> plays = duels.Plays(contest);
        List<Voter> voters = [.. all.Select(duel => duel.Voter).Concat(traces.Select(own => own.Key)).Distinct()
            .Select(accounts.ById).OfType<Account>()
            .Select(account => new Voter(account, [.. all.Where(duel => duel.Voter == account.Id)], [.. traces[account.Id]],
                [.. traces[account.Id].Select(trace => Place(trace.Source))], Mailbox(account.Email)))];

        var found = new List<(int Weight, string Text)>();
        foreach (Voter voter in voters)
        {
            int weight = 0;
            List<string> signs = [];
            void Sign(int points, string text)
            {
                weight += points;
                signs.Add(text);
            }

            foreach ((string link, List<Voter> others) in new[]
            {
                ("the same mailbox", voters.Where(other => other != voter && voter.Email is not null && other.Email == voter.Email).ToList()),
                ("the same address", voters.Where(other => other != voter && other.Places.Overlaps(voter.Places)).ToList()),
            })
            {
                if (others.Count > 0)
                    Sign(2, $"{link} as {string.Join(", ", others.Take(NamesShown).Select(other => other.Account.Name))}{(others.Count > NamesShown ? $" and {others.Count - NamesShown} more" : "")}");
                foreach (Voter author in others.Where(other => voter.Chosen.Any(duel => duel.Winner == other.Id)))
                    Sign(5, $"{link} as {author.Account.Name}, the author of {maps.GetValueOrDefault(author.Id)}, picked it {voter.Chosen.Count(duel => duel.Winner == author.Id)} of {voter.Chosen.Count(duel => duel.Has(author.Id))} times");
            }
            double age = voter.Traces.Count == 0 ? double.MaxValue : (DateTimeOffset.FromUnixTimeSeconds(voter.Traces[0].At).UtcDateTime - accounts.CreatedAt(voter.Id)).TotalHours;
            if (age < NewAccountHours) Sign(1, $"the account was {Math.Max(0, age):0} h old at the first pair");
            if (voter.Account.Email is null && voter.Account.Google is null) Sign(1, "no email");
            List<Play> finished = [.. plays.Where(play => play.Voter == voter.Id && voter.Chosen.Any(duel => duel.Has(play.Map)))];
            if (finished.Count >= HurryMaps && finished.All(play => play.Seconds <= HurrySeconds)) Sign(2, $"never more than {finished.Max(play => play.Seconds)} s in a map, {finished.Count} maps");
            int refused = voter.Traces.Count(trace => trace.Action == "refused");
            if (refused >= ManyRefused) Sign(3, $"{refused} refused requests");
            if (signs.Count == 0 || voter.Chosen.Count == 0 && weight < 3) continue;

            var favourite = voter.Chosen.GroupBy(duel => duel.Winner!.Value).OrderByDescending(group => group.Count()).FirstOrDefault();
            if (favourite is not null && favourite.Count() >= FewestChoices) signs.Add($"picked {maps.GetValueOrDefault(favourite.Key)} {favourite.Count()} times");
            found.Add((weight, $"  {voter.Account.Name}{(excluded.Contains(voter.Id) ? " (does not count)" : "")}, {voter.Chosen.Count} choices\n    " + string.Join("\n    ", signs)));
        }

        Console.WriteLine(found.Count == 0 ? "\nnothing looks odd" : "\nworth a look, the oddest first");
        foreach ((_, string text) in found.OrderByDescending(one => one.Weight)) Console.WriteLine(text);
        Console.WriteLine("\n--log NAME shows everything a player did, --exclude NAME,NAME leaves their choices out, --include NAME counts them again");
    }

    static Dictionary<long, string> Maps(string folder)
    {
        var maps = new Dictionary<long, string>();
        foreach (string entry in Directory.Exists(folder) ? Directory.GetDirectories(folder) : [])
        {
            string info = Path.Combine(entry, EventEntries.Info);
            if (long.TryParse(Path.GetFileName(entry), NumberStyles.None, CultureInfo.InvariantCulture, out long id) && File.Exists(info)
                && JsonNode.Parse(File.ReadAllText(info)) is JsonObject read)
                maps[id] = EventEntries.Text(read, "name") ?? "";
        }
        return maps;
    }

    static string Place(string source)
    {
        if (!IPAddress.TryParse(source, out IPAddress? address) || address.GetAddressBytes() is not { Length: 16 } bytes) return source;
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : Convert.ToHexString(bytes, 0, 8);
    }

    static string? Mailbox(string? email)
    {
        if (email?.ToLowerInvariant().Split('@') is not [var user, var host]) return null;
        user = user.Split('+')[0];
        return host is "gmail.com" or "googlemail.com" ? user.Replace(".", "") + "@gmail.com" : user + "@" + host;
    }

    static string Time(long at) => DateTimeOffset.FromUnixTimeSeconds(at).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    static int Fail(string message)
    {
        Console.WriteLine(message);
        return 1;
    }
}
