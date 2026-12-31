using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop;

internal sealed record Shipment(string Good, string Origin, string Destination, int Total,
    int Loaded = 0, int Delivered = 0, string Source = "", string? ContractPart = null, bool Paused = false)
{
    [JsonIgnore] public int Waiting => Total - Loaded - Delivered;
    [JsonIgnore] public string State => (Paused ? "Paused   ·   " : "") + $"{Waiting:N0} awaiting pickup    ·    {Loaded:N0} aboard    ·    {Delivered:N0} delivered";
    [JsonIgnore] public string Route => $"{Origin}   →   {Destination}";
    [JsonIgnore] public string Label => $"{Good}    /    {Total:N0} SCU";
    internal bool Valid => Total is > 0 and <= 1000000 && Loaded >= 0 && Delivered >= 0 &&
        (long)Loaded + Delivered <= Total && (!Paused || Loaded == 0) && !string.IsNullOrWhiteSpace(Good) &&
        !string.IsNullOrWhiteSpace(Origin) && !string.IsNullOrWhiteSpace(Destination);
}

internal sealed record Manifest
{
    public int Capacity { get; init; } = 64;
    public Shipment[] Loads { get; init; } = [];
    internal int Aboard => Loads.Sum(x => x.Loaded);
    internal bool Valid => Capacity is > 0 and <= 1000000 && Loads != null &&
        Loads.All(x => x is { Valid: true }) && Loads.Sum(x => (long)x.Loaded) <= Capacity;

    internal Manifest? Transfer(int index, int amount, bool pickup)
    {
        if (index < 0 || index >= Loads.Length || amount < 1) return null;
        var job = Loads[index];
        if (job.Paused || (pickup ? amount > Math.Min(job.Waiting, Capacity - Aboard) : amount > job.Loaded)) return null;
        var updated = Loads.ToArray();
        updated[index] = pickup ? job with { Loaded = job.Loaded + amount } :
            job with { Loaded = job.Loaded - amount, Delivered = job.Delivered + amount };
        return this with { Loads = updated };
    }

    // Visit priority jobs first. Consolidate pickups and unload before reusing hold space.
    internal IEnumerable<string> Stops() => Visits().Select(v => v.Text);

    internal IEnumerable<(string? Location, string Text)> Visits()
    {
        var pending = Loads.Select(x => x.Paused ? 0 : x.Waiting).ToArray();
        var aboard = Loads.Select(x => x.Loaded).ToArray();
        int free = Capacity - Aboard;
        for (int step = 1; step <= 100; step++)
        {
            int drop = Array.FindIndex(aboard, n => n > 0);
            int pick = Array.FindIndex(pending, n => n > 0);
            if (drop < 0 && pick < 0) yield break;
            var at = drop >= 0 ? Loads[drop].Destination : Loads[pick].Origin;
            var actions = new List<string>();
            for (var i = 0; i < Loads.Length; i++)
            {
                if (aboard[i] == 0 || !Loads[i].Destination.Equals(at, StringComparison.OrdinalIgnoreCase)) continue;
                actions.Add($"Deliver {aboard[i]} {Loads[i].Good}");
                free += aboard[i];
                aboard[i] = 0;
            }
            for (var i = 0; i < Loads.Length && free > 0; i++)
            {
                if (pending[i] == 0 || !Loads[i].Origin.Equals(at, StringComparison.OrdinalIgnoreCase)) continue;
                var count = Math.Min(pending[i], free);
                actions.Add($"Pick up {count} {Loads[i].Good}");
                free -= count;
                aboard[i] += count;
                pending[i] -= count;
            }
            yield return (at, $"{step:00}   {at}\n       {string.Join("   ·   ", actions)}   /   {Capacity - free} SCU aboard");
        }
        if (pending.Any(x => x > 0) || aboard.Any(x => x > 0)) yield return (null, "Showing the next 100 stops.");
    }
}

internal static class ContractCargo
{
    private sealed record Step(bool Pick, string Good, string Place, int Volume);
    private static Step? Read(string text)
    {
        var match = Regex.Match(text.Trim().TrimEnd('.', ':'), @"^(?:optional:\s*)?(?<verb>collect|recover|retrieve|pick ?up|gather|obtain|load|deliver|drop off|bring|take|unload)\s+" +
            @"(?:(?:(?<done>[\d,.]+)\s*/\s*)?(?<total>[\d,.]+)\s*SCU\s+of\s+)?(?:the |a |an )?(?<good>.+?)" +
            @"(?:\s+(?:to|from|at)\s+(?<place>.+?))?(?:\s*:\s*(?<done>[\d,.]+)\s*/\s*(?<total>[\d,.]+)\s*SCU)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        if (!match.Success) return null;
        string Part(string key) => match.Groups[key].Value.Trim();
        static int Volume(string value) => int.TryParse(Regex.Replace(value, @"[,.](?=\d{3}\b)", ""), out var v) ? v : 0;
        bool pick = !Regex.IsMatch(Part("verb"), "^(deliver|drop off|bring|take|unload)$", RegexOptions.IgnoreCase);
        int remaining = Math.Max(0, Volume(Part("total")) - Volume(Part("done")));
        return new(pick, Part("good"), Part("place"), remaining);
    }

    internal static IEnumerable<Shipment> Drafts(Mission mission)
    {
        string Pin(string action) => mission.Pins?.FirstOrDefault(p => p.Do == action)?.Location ?? "";
        var steps = (mission.Objectives ?? []).Select(Read).OfType<Step>();
        foreach (var group in steps.GroupBy(s => s.Good, StringComparer.OrdinalIgnoreCase))
        {
            var pickups = group.Where(s => s.Pick).ToArray();
            var drops = group.Where(s => !s.Pick).ToArray();
            var splitPickups = pickups.Length > drops.Length;
            foreach (var step in splitPickups ? pickups : drops)
            {
                var from = step.Pick ? step : pickups.Length == 1 ? pickups[0] : null;
                var to = !step.Pick ? step : drops.Length == 1 ? drops[0] : null;
                yield return new(group.Key, from?.Place is { Length: > 0 } a ? a : Pin("pick"),
                    to?.Place is { Length: > 0 } b ? b : Pin("drop"), step.Volume, Source: mission.Title);
            }
        }
    }
}

internal sealed record Quote(string Id, string Good, bool Illegal, string Terminal, string Name, string SystemName,
    string Area, double Buy, double Sell, double Stock, double Demand, double Updated)
{
    internal static Quote[] Read(JsonElement data)
    {
        var goods = data.Rows("goods").ToLookup(x => x.Str("id"));
        var shops = data.Rows("shops").ToLookup(x => x.Str("id"));
        var prices = new List<Quote>();
        foreach (var row in data.Rows("rows"))
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 7) continue;
            var g = goods[row[0].ToString()].FirstOrDefault();
            var s = shops[row[1].ToString()].FirstOrDefault();
            if (g.Str("n") == "" || s.Str("n") == "") continue;
            prices.Add(new(row[0].ToString(), g.Str("n"), g.Field("ill").Num() > 0, row[1].ToString(),
                s.Str("n"), s.Str("sys"), string.Join(" ", s.Rows("at")), row[2].Num(), row[3].Num(),
                row[4].Num(), row[5].Num(), row[6].Num()));
        }
        return prices.ToArray();
    }
}

internal sealed record Leg(Quote From, Quote To, int Amount)
{
    internal double Profit => (To.Sell - From.Buy) * Amount;
    internal Shipment Load => new(From.Good, From.Name, To.Name, Amount, Source: "UEX");
    public override string ToString() => $"{Amount} SCU   ·   {From.Good}   ·   {Profit:N0} aUEC profit\n" +
        $"{From.Name}   →   {To.Name}\nBuy {From.Buy:N2}   /   Sell {To.Sell:N2}   ·   Cost {Amount * From.Buy:N0} aUEC" +
        (From.Stock <= 0 || To.Demand <= 0 ? "   ·   Unconfirmed volume" : "");
}

internal sealed record Offer(string Label, string Route, string Details, Leg[] Legs);

internal static class CargoMarket
{
    internal static IEnumerable<Leg[]> Routes(IEnumerable<Quote> prices, int capacity, double budget, bool uncertain, int length)
    {
        IEnumerable<Leg> Deals()
        {
            foreach (var group in prices.GroupBy(q => q.Id))
            foreach (var from in group.Where(q => q.Buy > 0 && (uncertain || q.Stock > 0)))
            {
                double space = Math.Min(capacity, from.Stock > 0 ? from.Stock : capacity);
                if (budget > 0) space = Math.Min(space, budget / from.Buy);
                foreach (var to in group)
                {
                    if (to.Sell <= from.Buy || to.Terminal == from.Terminal || !uncertain && to.Demand <= 0) continue;
                    int volume = (int)Math.Min(space, to.Demand > 0 ? to.Demand : capacity);
                    if (volume > 0) yield return new(from, to, volume);
                }
            }
        }
        if (length == 1)
        {
            foreach (var leg in Deals()) yield return [leg];
            yield break;
        }
        var best = new Dictionary<(string, string), Leg>();
        foreach (var leg in Deals())
        {
            var key = (leg.From.Terminal, leg.To.Terminal);
            if (!best.TryGetValue(key, out var old) || leg.Profit > old.Profit) best[key] = leg;
        }
        var departures = best.Values.ToLookup(l => l.From.Terminal);
        foreach (var ((a, b), first) in best)
        {
            // Canonical starting terminal avoids displaying rotations of the same loop.
            if (string.CompareOrdinal(a, b) >= 0) continue;
            if (length == 2)
            {
                if (best.TryGetValue((b, a), out var back)) yield return [first, back];
                continue;
            }
            foreach (var second in departures[b])
            {
                string c = second.To.Terminal;
                if (string.CompareOrdinal(a, c) < 0 && best.TryGetValue((c, a), out var last))
                    yield return [first, second, last];
            }
        }
    }
}
