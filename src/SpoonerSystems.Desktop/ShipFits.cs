using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop;

// Keep the original ship/slot keys for fit 1 so existing plans survive the upgrade.
internal sealed class ShipFits(Dictionary<string, string> saved)
{
    internal static readonly string[] Names = ["Fit 1", "Fit 2", "Fit 3", "Fit 4"];
    internal int Active(string ship) => int.TryParse(saved.GetValueOrDefault("active/" + ship), out var n) && n is >= 0 and < 4 ? n : 0;
    internal void Activate(string ship, int n) => saved["active/" + ship] = n.ToString();
    private static string Prefix(string ship, int n) => (n == 0 ? "" : $"fit{n}/") + ship + "/";
    internal void Clear(string ship, int n, string slot = "")
    {
        var prefix = Prefix(ship, n) + slot;
        foreach (var k in saved.Keys.Where(k => slot == "" ? k.StartsWith(prefix, StringComparison.Ordinal) :
            k == prefix || k.StartsWith(prefix + "/", StringComparison.Ordinal)).ToArray()) saved.Remove(k);
    }
    internal void Put(string ship, int n, string key, string value, string stock = "")
    {
        var path = Prefix(ship, n) + key;
        if (value == stock) saved.Remove(path); else saved[path] = value;
    }
    internal string Get(string ship, int n, string key, string stock = "") =>
        n < 0 ? stock : saved.GetValueOrDefault(Prefix(ship, n) + key) ?? stock;
    internal string Part(string ship, int n, JsonElement slot) => Get(ship, n, slot.Str("key"), slot.Str("id"));
    internal static double Adjust(JsonElement item, string prop, double value, int quality)
    {
        if (quality < 0) return value;
        foreach (var effect in item.Rows("fx").Where(x => x.Str("prop") == prop))
            foreach (var r in effect.Rows("ranges"))
            {
                double from = r[0].Num(), to = r[1].Num();
                if (quality < from || quality > to) continue;
                var factor = r[2].Num() + (r[3].Num() - r[2].Num()) * (to == from ? 0 : (quality - from) / (to - from));
                value = r[4].ValueKind == JsonValueKind.True ? value + factor : value * factor;
                break;
            }
        return value;
    }
    internal sealed record Totals(double Shields, double Burst, double Supply, double Cooling, double Quantum, double Warhead, List<string> Shopping)
    {
        public override string ToString() => $"{Appearance.Translate("Shields")} {Shields:N0}   ·   {Appearance.Translate("Burst")} {Burst:N0} DPS   ·   {Appearance.Translate("Power")} {Supply:N1}   ·   {Appearance.Translate("Cooling")} {Cooling:N1}   ·   QT {Quantum:N1}   ·   {Appearance.Translate("Missiles")} {Warhead:N0} dmg";
    }
    internal Totals Stats(string ship, int n)
    {
        double shield = 0, burst = 0, power = 0, cooling = 0, quantum = 0, warhead = 0;
        var shopping = new List<string>();
        foreach (var slot in ShipLab.Ships.Field(ship).Rows("slots"))
        {
            var key = slot.Str("key");
            var id = Part(ship, n, slot);
            var item = ShipLab.Items.Field(id);
            var q = int.TryParse(Get(ship, n, key + "/quality"), out var quality) ? quality : -1;
            double Value(string k, string prop) => Adjust(item, prop, item.Field(k).Num(), q);
            shield += Value("shield", "shield_maxhealth");
            power += Value("supply", "itemresource_powergeneration");
            cooling += Value("cool", "itemresource_coolantgeneration");
            quantum += Value("quantum", "quantum_speed");
            burst += (Value("physical", "weapon_damage") + Value("energy", "weapon_damage")) * item.Field("rpm").Num() / 60;
            if (id != slot.Str("id") || q >= 0) shopping.Add(item.Str("name"));
            foreach (var port in Ports(slot, item))
            {
                var sub = Get(ship, n, port.Key, port.Stock);
                var part = ShipLab.Items.Field(sub);
                if (port.Kind == "missile") warhead += part.Field("hit").Num() * item.Field("cap").Num();
                if (sub != "" && sub != port.Stock)
                    shopping.AddRange(Enumerable.Repeat(part.Str("name"), port.Kind == "missile" ? (int)item.Field("cap").Num() : 1));
            }
        }
        return new(shield, burst, power, cooling, quantum, warhead, shopping);
    }

    internal sealed record Port(string Key, string Kind, string Stock, ShipChoice[] Options);
    internal static IEnumerable<Port> Ports(JsonElement slot, JsonElement item)
    {
        var kind = slot.Str("kind") switch { "rack" => "missile", "shead" => "smod", "head" => "module", _ => "" };
        if (kind == "") yield break;
        var options = ShipLab.Items.EnumerateObject().Where(p => p.Value.Str("kind") == kind &&
            (kind != "missile" || p.Value.Str("size") == item.Str("cal")) &&
            (kind != "smod" || p.Value.Str("own") == item.Str("own")))
            .Select(p => new ShipChoice(p.Name, p.Value.Str("name"))).OrderBy(p => p.Label).ToArray();
        var mods = slot.Rows("mods").Select(m => m.ToString()).ToArray();
        int count = kind == "missile" ? 1 : Math.Max(mods.Length, (int)item.Field("ports").Num());
        for (int i = 0; i < count; i++)
        {
            var stock = kind == "missile" ? slot.Str("missile") : mods.ElementAtOrDefault(i) ?? "";
            if (!options.Any(p => p.Id == stock)) stock = "";
            yield return new(slot.Str("key") + "/port" + i, kind, stock, [new("", Appearance.Translate("Empty")), .. options]);
        }
    }
    private static readonly Lazy<ShipChoice[]> Targets = new(() => ShipLab.Choices(ShipLab.Wrecks).OrderByDescending(x => x.Label.Length).ToArray());
    private static readonly Regex ContractTarget = new(@"(?:\bsalvage the |\bclaim #?\S*: ?|(?:salvage rights available|serious salvage offer|new salvage buy-in): ?|^high-risk )(.+?)(?: at .+| salvage rights| salvage)?[.]?$|^(.+?) available to salvage", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    internal static string? Target(IEnumerable<string> lines)
    {
        static string Words(string s) => " " + Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", " ").Trim() + " ";
        foreach (var line in lines)
        {
            if (!line.Contains("salvage", StringComparison.OrdinalIgnoreCase)) continue;
            var match = ContractTarget.Match(line.Trim());
            if (!match.Success) continue;
            var words = Words(match.Groups[1].Value + match.Groups[2].Value);
            if (Targets.Value.FirstOrDefault(c => words.Contains(Words(c.Label))) is { } choice) return choice.Id;
        }
        return null;
    }
}
