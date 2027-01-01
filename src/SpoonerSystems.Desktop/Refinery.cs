using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop;

internal sealed record RefineryEvent(long T, string At, int N);
internal sealed record RefineryStation(string SystemName, string Name)
{
    public override string ToString() => SystemName == "" ? Name : $"{SystemName}   /   {Name}";
    internal static readonly RefineryStation[] Known =
    [
        new("Stanton", "ARC-L1 Wide Forest Station"),
        new("Stanton", "ARC-L2 Lively Pathway Station"),
        new("Stanton", "ARC-L4 Faint Glen Station"),
        new("Stanton", "CRU-L1 Ambitious Dream Station"),
        new("Stanton", "HUR-L1 Green Glade Station"),
        new("Stanton", "HUR-L2 Faithful Dream Station"),
        new("Stanton", "MIC-L1 Shallow Frontier Station"),
        new("Stanton", "MIC-L2 Long Forest Station"),
        new("Stanton", "MIC-L5 Modern Icarus Station"),
        new("Stanton", "Nyx Gateway"),
        new("Stanton", "Pyro Gateway"),
        new("Stanton", "Terra Gateway"),
        new("Pyro", "Checkmate"),
        new("Pyro", "Orbituary"),
        new("Pyro", "Ruin Station"),
        new("Pyro", "Nyx Gateway"),
        new("Pyro", "Stanton Gateway"),
        new("Nyx", "Levski"),
        new("Nyx", "Pyro Gateway"),
        new("Nyx", "Stanton Gateway"),
    ];

    internal static RefineryStation FromLog(string label, string? system)
    {
        static string Normalize(string s) => Regex.Replace(s.ToUpperInvariant(), "[^A-Z0-9]", "").Replace("STATION", "");
        var key = Normalize(label);
        var code = Regex.Match(key, "(ARC|CRU|HUR|MIC)L[1-5]");
        var matches = Known.Where(s => code.Success ? Normalize(s.Name).StartsWith(code.Value) :
            Normalize(s.Name) == key).ToArray();
        return matches.Length == 1 ? matches[0] :
            matches.FirstOrDefault(x => x.SystemName.Equals(system, StringComparison.OrdinalIgnoreCase)) ?? new("", label.Trim());
    }
}

internal sealed record RefineryMethod(string Name, string Info)
{
    public override string ToString() => Name;
    internal static readonly RefineryMethod[] All =
    [
        new("Unspecified", ""),
        new("Pyrometric Chromalysis", "high yield · high cost · slightly fast"),
        new("Gaskin Process", "moderate yield · high cost · fast"),
        new("XCR Reaction", "low yield · high cost · fastest"),
        new("Ferron Exchange", "high yield · moderate cost · very slow"),
        new("Electrostarolysis", "moderate yield · moderate cost · moderate speed"),
        new("Cormack Method", "low yield · moderate cost · very fast"),
        new("Dinyx Solventation", "high yield · low cost · slowest"),
        new("Thermonatic Deposition", "moderate yield · low cost · slow"),
        new("Kazen Winnowing", "low yield · low cost · slightly slow"),
    ];
}

internal sealed record RefineryOrder(Guid Id, RefineryStation Station, string Ores, string Method, string Note,
    long Created, long Due, long Completed = 0, bool FromLog = false, int Count = 1,
    int Number = 0, bool Scanned = false, bool ManualTimer = false, bool ManualOres = false, long? TerminalDue = null)
{
    [JsonIgnore] public bool Ready => Completed > 0;
    [JsonIgnore] public string Location => Station + (Number > 0 ? $"   ·   #{Number}" : "");
    [JsonIgnore] public string Contents => FromLog ? $"{Count} completed   ·   Game.log" : Ores;
    [JsonIgnore] public string Info => Ready ? "READY   ·   " + OperationData.Stamp(Completed) :
        $"Due {OperationData.Stamp(Due)}   ·   {Method}" + (Scanned ? "   ·   Terminal" : "");
    internal string Remaining(long now)
    {
        if (Ready || now >= Due) return Appearance.Translate("Ready for collection");
        var delta = TimeSpan.FromSeconds(Due - now);
        return $"{(int)delta.TotalHours:00}:{delta.Minutes:00}:{delta.Seconds:00} {Appearance.Translate("remaining")}";
    }
}

internal sealed partial record RefineryBook
{
    public RefineryOrder[] Orders { get; init; } = [];
    // Persist event keys so a repeated snapshot can't recreate a collected order.
    public string[] Seen { get; init; } = [];
    public long Since { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    internal RefineryBook Advance(long now, RefineryEvent[]? events, string? system)
    {
        var orders = Orders.ToList();
        var seen = Seen.ToList();
        bool changed = false;
        foreach (var e in (events ?? []).OrderBy(x => x.T))
        {
            if (e.T < Since || e.T > now + 60 || string.IsNullOrWhiteSpace(e.At)) continue;
            var key = $"{e.T}/{e.N}/{e.At}";
            if (seen.Contains(key)) continue;
            seen.Add(key);
            changed = true;
            var station = RefineryStation.FromLog(e.At, system);
            var here = orders.Where(o => o.Created <= e.T && o.Station.Name.Equals(station.Name, StringComparison.OrdinalIgnoreCase)
                && (station.SystemName == "" || o.Station.SystemName == "" || o.Station.SystemName == station.SystemName)).ToArray();
            // The game reports station totals, without order IDs. Allow for
            // approximate manual timers, and leave later orders alone.
            var count = Math.Max(1, e.N) - here.Where(o => o.Ready).Sum(o => o.Count);
            foreach (var job in here.Where(o => !o.Ready && o.Due <= e.T + 900).OrderBy(o => o.Due))
            {
                if (count <= 0) break;
                orders[orders.IndexOf(job)] = job with { Completed = e.T };
                count--;
            }
            if (count > 0) orders.Add(new(Guid.NewGuid(), station, "", "", "", e.T, e.T, e.T, true, count));
        }
        for (int i = 0; i < orders.Count; i++)
        {
            var job = orders[i];
            if (job.Ready || job.Due > now) continue;
            orders[i] = job with { Completed = job.Due };
            changed = true;
        }
        return changed ? this with { Orders = orders.ToArray(), Seen = seen.TakeLast(100).ToArray() } : this;
    }
}
