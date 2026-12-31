using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal sealed record MiningShip(string Name, string Stock, string[] Sizes, string[] Seats)
{
    internal static readonly MiningShip[] Ships =
    [
        new("Prospector", "Arbor MH1", ["1"], ["Primary"]),
        new("MOLE", "Arbor MH2", ["2"], ["Left", "Middle", "Right"]),
        new("Golem", "Pitman", ["golem"], ["Primary"]),
        new("Hyun", "Hyun S1", ["hyun", "1"], ["Primary"])
    ];
    internal LaserFit[] Fit(LaserFit[]? saved = null) => Seats.Select((_, i) =>
    {
        var fit = saved?.ElementAtOrDefault(i);
        var head = LaserSolver.Heads.FirstOrDefault(h => h.Name == fit?.Head && Sizes.Contains(h.Size.ToString())) ??
            LaserSolver.Heads.First(h => h.Name == Stock);
        return new LaserFit(head.Name, Enumerable.Range(0, head.Slots)
            .Select(j => LaserSolver.Modules.FirstOrDefault(m => m.Name == fit?.Modules?.ElementAtOrDefault(j))?.Name ?? "")
            .ToArray(), fit?.Enabled ?? true);
    }).ToArray();
    public override string ToString() => Name;
}

internal sealed record LaserFit(string Head, string[] Modules, bool Enabled = true);
internal sealed record LaserPart(string Name, double Power, double Res, double Inst, double Win, double Rate,
    double Pull, int Secs, int Uses, JsonElement Size, int Full, int Zero, int Min, int Slots)
{
    public override string ToString() => Name;
    internal string Stats => string.Join("   ·   ", new[] { ("Power", Full > 0 ? 0 : Power), ("Resistance", Res), ("Instability", Inst),
            ("Window", Win), ("Rate", Rate), ("Pull", Pull) }.Where(s => s.Item2 != 0)
        .Select(s => $"{s.Item1} {s.Item2:+0.##;-0.##}%").Concat(Secs > 0 ? [$"{Secs}s × {Uses}"] : Array.Empty<string>()));
}

internal sealed record LaserReading(string Seat, LaserPart Head, double Power, double Throttle, double Passive, string[] Active);
internal sealed record BreakResult(string Verdict, string Advice, double? Setting, double Resistance, double Need, LaserReading[] Lasers);

internal static class LaserSolver
{
    private static readonly JsonElement Data = BundledTables.Read("break_data");
    private static LaserPart[] Parts(string key) => Data.Field(key).Deserialize<LaserPart[]>(JsonSerializerOptions.Web)!;
    internal static readonly LaserPart[] Heads = Parts("HEADS");
    internal static readonly LaserPart[] Modules = Parts("MODS");
    internal static readonly LaserPart[] Gadgets = Parts("GADGETS");

    internal static BreakResult Solve(MiningShip ship, LaserFit[] fit, double mass, double resistance,
        bool adjusted, LaserPart? gadget, bool tips = true)
    {
        double need = mass * Data.Field("DECAY").Num();
        var enabled = fit.Select((f, index) => (Fit: f, Seat: ship.Seats[index], Head: Heads.First(h => h.Name == f.Head)))
            .Where(s => s.Fit.Enabled).ToArray();
        if (enabled.Length == 0) return new("No lasers", "Enable at least one mining laser.", null, resistance, need, []);
        if (adjusted) resistance = Math.Min(100, resistance / (1 + enabled[0].Head.Res / 100));
        var lasers = enabled.Select(s =>
        {
            var mods = s.Fit.Modules.Select(name => Modules.FirstOrDefault(m => m.Name == name)).OfType<LaserPart>().ToArray();
            double Output(bool passive)
            {
                double power = s.Head.Power, modifier = s.Head.Res + (gadget?.Res ?? 0);
                foreach (var m in mods)
                {
                    if (passive && m.Secs > 0) continue;
                    power *= 1 + m.Power / 100;
                    modifier += m.Res;
                }
                return power * (1 - Math.Clamp(resistance / 100 * (1 + modifier / 100), 0, 1));
            }
            double power = Output(false);
            return new LaserReading(s.Seat, s.Head, power, need / power * 100, need / Output(true) * 100,
                mods.Where(m => m.Secs > 0).Select(m => m.Name).ToArray());
        }).ToArray();
        BreakResult Result(string verdict, string text, double? set = null) =>
            new(verdict, text, set, resistance, need, lasers);
        var solo = lasers.Where(l => l.Throttle >= l.Head.Min && l.Throttle <= 100)
            .OrderBy(l => l.Passive > 100).ThenBy(l => Math.Abs(l.Throttle - 60)).FirstOrDefault();
        if (solo != null)
        {
            var active = solo.Active.Length == 0 ? "" : $" With {string.Join(", ", solo.Active)} active.";
            return Result(solo.Throttle > 90 ? "Only just" : "Can break",
                $"{solo.Seat}   ·   {solo.Head.Name}\nHold near {solo.Throttle:0.#}% below {solo.Head.Full} on LASER RANGE. Increase slightly to fill.{active}",
                solo.Throttle);
        }
        var burst = lasers.Where(l => l.Throttle < l.Head.Min).MaxBy(l => l.Throttle / l.Head.Min);
        if (burst != null)
        {
            double ratio = burst.Throttle / burst.Head.Min;
            static string Seconds(double s) => s >= 10 ? "10+" : Math.Max(1, Math.Round(s, MidpointRounding.AwayFromZero)).ToString();
            var span = burst.Head.Zero - burst.Head.Full;
            string timing = ratio > .85 ? "Stop as the charge passes the green." :
                $"{Seconds(ratio / (1 - ratio))} s on, {Seconds((1 - ratio) / ratio)} s off." +
                (span < 30 ? "" : $" Alternatively try LASER RANGE {burst.Head.Full + span * (1 - ratio):0}.");
            return Result("Short bursts", $"{burst.Seat}   ·   {burst.Head.Name}\nEven minimum power is too high. {timing}", burst.Head.Min);
        }
        for (int count = 2; count <= lasers.Length; count++)
        {
            IEnumerable<LaserReading[]> groups = count == lasers.Length ? [lasers] :
                lasers.SelectMany((l, i) => lasers.Skip(i + 1).Select(other => new[] { l, other }));
            var best = groups.Select(g => (Team: g, Setting: need / g.Sum(l => l.Power) * 100))
                .Where(x => x.Setting <= 100 && x.Team.All(l => x.Setting >= l.Head.Min))
                .OrderBy(x => x.Setting).FirstOrDefault();
            if (best.Team != null && (best.Setting <= 90 || count == lasers.Length))
                return Result(count == 2 ? "Needs 2 lasers" : "All 3 lasers",
                    $"{string.Join(" + ", best.Team.Select(l => l.Seat))}\nFire together at {best.Setting:0.#}% each.", best.Setting);
        }
        var advice = $"Needs {need:N0} power. Only {lasers.Sum(l => l.Power):N0} gets through.";
        if (tips)
        foreach (var option in Gadgets.Where(g => g.Name is "OptiMax" or "Sabir" && g != gadget))
        {
            var alt = Solve(ship, fit, mass, resistance, false, option, false);
            if (alt.Setting == null || alt.Verdict == "Short bursts") continue;
            advice += $" Try {option.Name} at {alt.Setting:0.#}%.";
            break;
        }
        return Result("Can't break", advice);
    }
}
