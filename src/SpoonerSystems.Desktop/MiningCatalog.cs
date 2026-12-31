using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop;

// Read the distribution's constant tables without executing JavaScript.
internal static class BundledTables
{
    internal static JsonElement Read(string resource)
    {
        using var stream = typeof(MiningData).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        string data = reader.ReadToEnd().Trim();
        const string prefix = "export const ";
        if (!data.StartsWith(prefix, StringComparison.Ordinal)) throw new JsonException(resource);
        // map_data ends with browser-only additions from localStorage.
        int end = data.IndexOf(";try{", StringComparison.Ordinal);
        data = "{" + data[prefix.Length..(end < 0 ? data.Length : end)].TrimEnd(';') + "}";
        data = Regex.Replace(data, """ "(?:\\.|[^"\\])*" | '(?:\\.|[^'\\])*' | `[^`]*` | (?<key>\w+)[:=] | (?<!\d)(?<dot>\.)(?=\d) """,
            m => m.Groups["key"].Success ? "\"" + m.Groups["key"].Value + "\":" :
                 m.Groups["dot"].Success ? "0." : m.Value[0] == '"' ? m.Value :
                 JsonSerializer.Serialize(m.Value[1..^1].Replace("\\'", "'")), RegexOptions.IgnorePatternWhitespace);
        return JsonSerializer.Deserialize<JsonElement>(data);
    }

}

internal static class MiningData
{
    internal static bool Number(string? text, double limit, out double value) =>
        double.TryParse(text?.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && value >= 0 && value <= limit;
}

internal enum ScanZone { Anywhere, Space, Surface }

internal sealed record Deposit(string Key, string Name, int Rs, string Kind, JsonElement Data, JsonElement Element,
    string[] Places, string SearchPlaces = "")
{
    internal bool Ship => Kind == "Ship";
    internal bool Mineable => Ship || Kind is "Hand" or "ROC";
    internal string Info => $"{Kind}   ·   {Rs} RS" + (Ship ? "   ·   " + Data.Str("tier") : "");
    public override string ToString() => $"{Name}   /   {Kind}";
}

internal sealed record ScanMatch(Deposit Deposit, int Count)
{
    public override string ToString() => $"{Count} × {Deposit.Name}";
}

internal static class MiningCatalog
{
    private static readonly JsonElement Data = BundledTables.Read("mining_data");
    private static readonly JsonElement Elements = Data.Field("ELEMENTS");
    internal static readonly Deposit[] Ores = Data.Rows("ORES").Select(d => Entry(d, "Ship")).ToArray();
    internal static readonly Deposit[] Minerals = Data.Rows("MINERALS").Select(d => Entry(d, d.Str("how") == "roc" ? "ROC" : "Hand")).ToArray();
    internal static readonly Deposit[] Signals = [..Data.Rows("SIGNALS").Select(d => Entry(d,
        d.Str("key").EndsWith("type") ? "Asteroid" : "Deposit")), new("panel", "Salvage panels", 2000, "Salvage", default, default, [])];
    internal static readonly Deposit[] All = [..Ores, ..Minerals, ..Signals];
    internal static readonly string[] Grades = ["F", "E", "D", "C", "B", "A", "S", "MAX"];

    private static Deposit Entry(JsonElement d, string kind)
    {
        var sites = d.Rows("where").Select(row => (Place: Data.Field("PLACES").Field(row[0].ToString()), Weight: row[1].Num()))
            .Where(x => x.Place.Str("name") != "").OrderByDescending(x => x.Weight)
            .DistinctBy(x => (x.Place.Str("sys"), x.Place.Str("name"), x.Place.Str("at"))).ToArray();
        var locations = sites.GroupBy(x => x.Place.Str("sys")).OrderBy(g => g.Key)
            .Select(g => g.Key + "   /   " + string.Join("   ·   ", g.Take(5).Select(x =>
                x.Place.Str("name") + (x.Place.Str("at") == "" ? "" : $" ({x.Place.Str("at")})") +
                (x.Weight == 0 ? " caves" : $" {x.Weight}%")))).ToArray();
        var search = string.Join(" ", sites.Select(x => $"{x.Place.Str("sys")} {x.Place.Str("name")} {x.Place.Str("at")}"));
        return new(d.Str("key"), d.Str("name"), (int)d.Field("rs").Num(), kind, d, Elements.Field(d.Str("el")), locations, search);
    }

    internal static Deposit? ForMaterial(string name)
    {
        string clean = name.Trim().ToLowerInvariant().Replace("quantanium", "quantainium").Replace("pressurized ice", "ice");
        clean = Regex.Replace(clean, @" \((ore|raw)\)$", "");
        return All.FirstOrDefault(e => e.Mineable && e.Name.Equals(clean, StringComparison.OrdinalIgnoreCase));
    }

    internal static ScanMatch[] Identify(int signature, ScanZone zone) =>
        Ores.Concat(Signals).Where(d => zone switch
        {
            ScanZone.Space => d.Kind != "Deposit",
            ScanZone.Surface => d.Kind is not ("Asteroid" or "Salvage"),
            _ => true
        }).Where(d => signature > 0 && signature % d.Rs == 0 && signature / d.Rs <= (d.Ship ? 12 : 24))
          .Select(d => new ScanMatch(d, signature / d.Rs))
          .OrderBy(x => zone == ScanZone.Anywhere && x.Deposit.Kind == "Deposit")
          .ThenBy(x => x.Count).ThenByDescending(x => x.Deposit.Ship).ToArray();

    internal static string Alternatives(int rs, ScanZone zone)
    {
        var mixes = from i in Enumerable.Range(0, Ores.Length)
                    from b in Ores.Skip(i + 1)
                    from n in Enumerable.Range(1, 5)
                    from m in Enumerable.Range(1, 6 - n)
                    where Ores[i].Rs * n + b.Rs * m == rs
                    orderby n + m
                    select $"{n} × {Ores[i].Name} + {m} × {b.Name}";
        var rows = mixes.Take(4).ToList();
        if (rows.Count > 0) rows.Insert(0, "Possible mixed cluster");
        if (zone != ScanZone.Surface) rows.Add("In space, check for wreckage or ship parts.");
        if (zone != ScanZone.Space)
        {
            var near = Ores.Select(o => new ScanMatch(o, Math.Clamp((int)Math.Round((double)rs / o.Rs, MidpointRounding.AwayFromZero), 1, 12)))
                .MinBy(x => Math.Abs(rs - x.Deposit.Rs * x.Count))!;
            rows.Add($"Nearest single ore   ·   {near} = {near.Deposit.Rs * near.Count} RS");
        }
        return string.Join("\n", rows);
    }

    internal static string Composition(Deposit d, bool surface)
    {
        if (d.Kind == "Salvage") return "Scrape these panels with a salvage tool or ship.";
        if (d.Kind == "Deposit") return "Shared signature   ·   " + string.Join(", ", d.Data.Rows("items"));
        if (!d.Ship && d.Kind != "Asteroid") return "Other minerals share this signature. Check the deposit before mining.";
        var table = d.Kind == "Asteroid" ? "comp" : surface ? "surface" : "asteroid";
        var lines = d.Data.Rows(table).Select(p =>
            $"{Elements.Field(p[0].ToString()).Str("name")}   {p[1]}–{p[2]}%" + (p[3].Num() < 1 ? $"   ·   {p[3].Num() * 100:0.#}% chance" : ""));
        return string.Join("\n", lines.DefaultIfEmpty("No composition listed for this environment."));
    }

    internal static int Grade(Deposit ore, int quality) =>
        Array.FindIndex(ore.Element.Field("quality").Rows("q").ToArray(), n => n.Num() == quality);

    internal static string Quality(Deposit ore)
    {
        var quality = ore.Element.Field("quality");
        var grades = quality.Rows("q").Select((v, i) => $"{Grades[i]} {v.Num():0}").ToArray();
        if (grades.Length == 0) return "";
        var rows = new List<string> { string.Join("   ·   ", grades) };
        if (quality.Field("roll") is { ValueKind: JsonValueKind.Array } roll)
        {
            double limit = quality.Field("from")[5].Num();
            var common = Ores.Select(o => o.Element.Field("quality").Field("roll"))
                .Where(r => r.ValueKind == JsonValueKind.Array).MinBy(r => r[3].Num());
            rows.Add($"A or higher   ·   {Tail(limit, roll) / Tail(limit, common):0.##}× the odds of common ores");
            var at = quality.Field("at");
            if (at.Field("pyro") is { ValueKind: JsonValueKind.Array } pyro && pyro[3].Num() != roll[3].Num())
                rows.Add($"Pyro   ·   {Tail(limit, pyro) / Tail(limit, roll):0.##}× this ore’s usual odds");
            if (at.Field("nyx") is { ValueKind: JsonValueKind.Array } nyx && nyx[0].Num() > roll[0].Num())
                rows.Add($"Nyx rock-cracker sites   ·   minimum {nyx[0].Num():0}");
        }
        return string.Join("\n", rows);
    }

    // Same upper normal tail approximation as the bundled quality comparison.
    private static double Tail(double limit, JsonElement roll)
    {
        var z = (limit - roll[2].Num()) / roll[3].Num() / Math.Sqrt(2);
        var t = 1 / (1 + .3275911 * Math.Abs(z));
        var p = t * Math.Exp(-z*z) * (.254829592 + t * (-.284496736 + t * (1.421413741 + t * (-1.453152027 + t * 1.061405429))));
        return z >= 0 ? p / 2 : 1 - p / 2;
    }
}
