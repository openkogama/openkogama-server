namespace OpenKogama.Accounts;

public static class EventRating
{
    const double Average = 1000;
    const double Spread = 400;
    const int Rounds = 500;

    public static Dictionary<long, int> Of(IReadOnlyList<long> maps, IReadOnlyList<Duel> duels)
    {
        var decided = duels.Where(duel => duel.Winner is not null && maps.Contains(duel.First) && maps.Contains(duel.Second)).ToList();
        var strength = maps.ToDictionary(map => map, _ => 1.0);
        for (int round = 0; round < Rounds; round++)
            strength = maps.ToDictionary(map => map, map =>
            {
                double won = 1 + decided.Count(duel => duel.Winner == map);
                double met = 2 / (strength[map] + 1) + decided.Where(duel => duel.Has(map)).Sum(duel => 1 / (strength[map] + strength[duel.Other(map)]));
                return won / met;
            });
        return maps.ToDictionary(map => map, map => (int)Math.Round(Average + Spread * Math.Log10(strength[map])));
    }
}
