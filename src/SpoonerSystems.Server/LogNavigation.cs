using System.Globalization;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed class LogNavigation(LogCatalog catalog, LogData data)
{
    private readonly Dictionary<string,string> names = data.Read<Dictionary<string,string>>("places");
    private readonly Dictionary<string,string> systems = data.Read<Dictionary<string,string>>("place-systems");
    private readonly Dictionary<string,string> numbers = data.Read<Dictionary<string,string>>("place-numbers");
    private readonly HashSet<string> confirmed = [];
    private readonly Dictionary<string,string> entities = [];
    private string? id, name, system, jurisdiction;
    private double changed;
    private bool? armistice;
    private string? destination, ship, around;
    private long start;
    private double? fuel;
    private bool dirty;

    public void Publish(LogState state)
    {
        if (dirty)
        {
            data.Save("places", names);
            data.Save("place-systems", systems);
            data.Save("place-numbers", numbers);
            dirty = false;
        }
        state.Place = id == null && jurisdiction == null && system == null ? null :
            new { id, name, system, jurisdiction, armistice, t = changed };
        state.LocAs = numbers.GetValueOrDefault(state.Loc?.ToString() ?? "");
        if (destination == null) { state.Nav = null; return; }
        var to = entities.GetValueOrDefault(destination, destination);
        state.Nav = around == null ? new { to, t = start, fuel } : new { to, t = start, fuel, round = true, name = around };
    }

    private static string Split(string code) => Regex.Replace(code, "([a-z])([A-Z])", "$1 $2");
    private string Pretty(string code)
    {
        var label = catalog.Lookup("PLACE_RENAMES", code) ?? catalog.Lookup("GAME_NAMES", code);
        if (label != null) return label;
        if (code.EndsWith("_LEO") && catalog.Lookup("GAME_NAMES", code[..^4]) is string baseName) return baseName;
        if (code.StartsWith("RR_") && catalog.Lookup("REST_STOPS", code[3..]) is string rest) return rest;
        var jump = Regex.Match(code, @"^RR_JP_([A-Z][a-z]+)([A-Z][a-z]+)$");
        if (jump.Success) return jump.Groups[2].Value + " Gateway";
        if (Regex.IsMatch(code, @"^RR_[A-Z]{3}_(L\d|LEO)$")) return code[3..].Replace('_','-') + " Station";
        if (Regex.IsMatch(code, @"^RR_P\d+_(L\d|LEO)$")) return "PYR" + code[4..].Replace('_',' ');
        if (code.EndsWith("SolarSystem")) return code[..^11].Replace('_', ' ').Trim() + " System";
        if (code.Contains("_Outpost_col_")) return "Outpost";
        var parts = code.Split('_', StringSplitOptions.RemoveEmptyEntries).SkipWhile(p => p is "DC" or "OOC" or "JP" or "RR" or "LZ")
            .Where(p => !Regex.IsMatch(p, @"^(?:(Stanton|Pyro|Nyx|Castra|Magnus|Terra)(\d+[a-z]?)?|OLP|PAF|TSG|Social)$"));
        var text = string.Join(' ', parts.Select(Split)).Replace("Arc Corp","ArcCorp").Replace("micro Tech","microTech")
            .Replace("Asteroid Cluster Base", "Asteroid Base");
        return text == "" ? code : Regex.Replace(text, @"\bHDMS ?(?=[A-Z])", "HDMS-");
    }

    private void Learn(string? place, string? star)
    {
        if (place != null)
        {
            name = place;
            if (id != null && names.GetValueOrDefault(id) != place) { names[id] = place; dirty = true; }
        }
        if (star == null) return;
        system = star;
        if (id != null && id != "1037384677" && catalog.Lookup("place_systems", id) == null && systems.GetValueOrDefault(id) != star)
        { systems[id] = star; dirty = true; }
    }

    public bool Parse(string line, long time, LogState state)
    {
        if (line.Contains("<Update Inventory Location>"))
        {
            var location = Regex.Match(line, @"Location \[\d+\] -> \[(\d+)\]");
            if (!location.Success) return false;
            id = location.Groups[1].Value;
            name = names.GetValueOrDefault(id) ?? catalog.Lookup("place_names", id);
            system = systems.GetValueOrDefault(id) ?? catalog.Lookup("place_systems", id) ?? system;
            if (line.Contains("]. Pending") && long.TryParse(id, out long n)) state.Loc = n;
        }
        else if (line.Contains("<RequestLocationInventory>"))
        {
            var label = Regex.Match(line, @"Location\[(?:cluster|location)_ht_a_[^\]]*? \(([^()\]]{2,60})\)\]");
            if (label.Success && state.Loc != null)
            {
                numbers[state.Loc.ToString()!] = label.Groups[1].Value;
                dirty = true;
                return true;
            }
            var req = Regex.Match(line, @"requested inventory for Location\[([\w-]+)\]");
            if (!req.Success) return false;
            var code = req.Groups[1].Value;
            var match = Regex.Match(code, @"(?:^|_)(Stanton|Pyro|Nyx|Castra|Magnus|Terra)(?=[0-9A-Z_]|$)");
            var star = Regex.IsMatch(code, "^(RR_(ARC|CRU|HUR|MIC)_|GrimHEX)") ? "Stanton" :
                Regex.IsMatch(code, @"^RR_P\d+_") ? "Pyro" : match.Success ? match.Groups[1].Value : null;
            Learn(Pretty(code), star);
            if (id != null) confirmed.Add(id);
        }
        else if (line.Contains("Projected Start Location"))
        {
            var source = Regex.Match(line, @"Projected Start Location is (.+?) for route").Groups[1].Value.Trim();
            if (source.EndsWith("Gateway", StringComparison.OrdinalIgnoreCase)) return false;
            var direct = Regex.Match(source, @"^(Stanton|Pyro|Nyx|Castra|Magnus|Terra)\b");
            Learn(null, direct.Success ? direct.Value : Regex.IsMatch(source, @"^(ARC|CRU|HUR|MIC)[\s-]L\d") ? "Stanton" :
                Regex.IsMatch(source, @"^PYR\d") ? "Pyro" : catalog.Lookup("SYSTEM_OF_PLACE", source.ToLowerInvariant()));
        }
        else if (line.Contains("AImodule_ATC_"))
        {
            var atc = Regex.Match(line, "communication partner AImodule_ATC_([A-Za-z]+?)ATC\\d*_");
            if (!atc.Success || id != null && (confirmed.Contains(id) || catalog.Named(id))) return false;
            Learn(Split(atc.Groups[1].Value), null);
        }
        else if (line.Contains("Added notification") && line.Contains("Jurisdiction"))
        {
            var place = Regex.Match(line, @"Entered (.+?) Jurisdiction:");
            if (!place.Success) return false;
            jurisdiction = place.Groups[1].Value;
        }
        else if (line.Contains("Added notification") && line.Contains("Entering Armistice Zone")) armistice = true;
        else if (line.Contains("Added notification") && line.Contains("Leaving Armistice Zone")) armistice = false;
        else return Route(line, time, state);
        changed = Files.Now;
        return true;
    }

    private bool Route(string line, long time, LogState state)
    {
        if (line.Contains("Slot Host [location_") || line.Contains("zone host id = ") || line.Contains("Planet '"))
        {
            var site = Regex.Match(line, @"Slot Host \[location_[^\]]*? \(([^()\]]{2,60})\)\]\[(\d+)\]");
            var planet = Regex.Match(line, @"Planet '([^']+)' \(entity (\d+)\)");
            var zone = Regex.Match(line, @"zone host id = (\d+) name = (\S+)");
            if (!site.Success && !planet.Success && !zone.Success) return false;
            var number = site.Success ? site.Groups[2].Value : planet.Success ? planet.Groups[2].Value : zone.Groups[1].Value;
            if (entities.Count < 4000 && (site.Success || !entities.ContainsKey(number)))
                entities[number] = site.Success ? "place:" + site.Groups[1].Value : planet.Success ? planet.Groups[1].Value : zone.Groups[2].Value;
            return destination == number;
        }
        if (line.Contains("<Player Selected Quantum Target"))
        {
            var selected = Regex.Match(line, @"\[(\d+)\]\|.*?selected point (.+?) as their destination");
            if (!selected.Success || time <= 0) return false;
            ship = selected.Groups[1].Value;
            destination = selected.Groups[2].Value;
            start = time;
            fuel = null;
            around = null;
            return true;
        }
        if (destination == null) return false;
        var own = line.Contains($"[{ship}]");
        if (own && fuel == null && line.Contains("Successfully calculated route"))
        {
            var estimate = Regex.Match(line, @"Successfully calculated route to (\S+) fuel estimate ([\d.]+)");
            if (estimate.Groups[1].Value != destination || !double.TryParse(estimate.Groups[2].Value,
                CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) return false;
            fuel = value;
            return true;
        }
        if (own && fuel == null && line.Contains("Routing Around>"))
        {
            var detour = Regex.Match(line, @"Found obs\w+ while routing from .+? to (.{2,60}?) Routing around Obstructing Entity");
            if (!detour.Success) return false;
            around = detour.Groups[1].Value;
            return true;
        }
        bool arrived = own && line.Contains("Arrived at Final Destination>");
        if (!arrived && !line.Contains("::CancelQuantumRoute>") && !(own && line.Contains("<Vehicle Destroyed>") && line.Contains("-> [2]"))) return false;
        var at = entities.GetValueOrDefault(destination, "");
        state.Arr = arrived && time > 0 && at.StartsWith("place:") ? new { at, t = time } : null;
        destination = null;
        return true;
    }
}
