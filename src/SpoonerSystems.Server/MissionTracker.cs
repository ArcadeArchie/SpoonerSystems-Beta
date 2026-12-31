using System.Globalization;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed record MissionList(string Session, Dictionary<string, object>[] Missions, string[] Ended)
{
    public static readonly MissionList Empty = new("", [], []);
}

internal sealed class MissionTracker(LogCatalog catalog, LogData data)
{
    private sealed record StepMemory(string Title, string[] Steps, string When);
    private sealed record Spot(string Objective, string Zone, double[] Km);
    private sealed record Update(string Id, string Text, bool Progress, bool Hidden);
    private sealed class Job(string id)
    {
        public string Id => id;
        public string Title = "", Accepted = "", Generator = "", Code = "", Org = "", Definition = "", When = "";
        public bool Arena, Dropped, Told;
        public long Last;
        public readonly Dictionary<string, string> Objectives = [];
        public readonly Dictionary<string, string> Progress = [];
        public readonly Dictionary<string, string> Variables = [];
        public readonly HashSet<string> Guessed = [];
        public readonly List<string> History = [];
        public readonly List<Spot> Spots = [];
        public readonly HashSet<string> Waypoints = [];
    }

    private readonly Dictionary<string, Job> jobs = [];
    private readonly List<Job> active = [];
    private readonly HashSet<string> ended = [];
    private readonly Queue<string> recent = [];
    private readonly Dictionary<string, string> planets = [], templates = [];
    private readonly Dictionary<string, StepMemory> remembered = data.Read<Dictionary<string, StepMemory>>("contract-steps");
    private bool dirty, arena;
    private string? split;
    private Update? update;
    private long now, repeat;
    private static bool Valid(string mid) => mid.Length is > 20 and <= 100 && !mid.StartsWith("00000000-0000");
    private static string Between(string text, string start, string end)
    {
        var i = text.IndexOf(start, StringComparison.Ordinal);
        if (i < 0) return "";
        i += start.Length;
        var j = text.IndexOf(end, i, StringComparison.Ordinal);
        return j < 0 ? "" : text[i..j];
    }

    private Job? Find(string mid, bool seen = false)
    {
        if (!Valid(mid) || ended.Contains(mid)) return null;
        if (!jobs.TryGetValue(mid, out var job)) jobs[mid] = job = new(mid);
        if (seen)
        {
            if (!active.Contains(job)) { job.Arena = arena; active.Add(job); }
            job.Last = now;
            job.Dropped = false;
        }
        return job;
    }

    private void End(string id)
    {
        if (!Valid(id) || !ended.Add(id)) return;
        if (jobs.TryGetValue(id, out var job)) active.Remove(job);
        recent.Enqueue(id);
        if (recent.Count > 30) recent.Dequeue();
    }

    public bool Parse(string line, long time)
    {
        if (line.Contains("Planet '"))
        {
            var planet = Regex.Match(line, @"Planet '(?:OOC_)?(Stanton|Pyro|Nyx)_?(\d[a-f]?)(?:_\w+)?' \(entity (\d+)\)", RegexOptions.IgnoreCase);
            if (planet.Success) planets[planet.Groups[3].Value] = planet.Groups[1].Value + planet.Groups[2].Value;
            return planet.Success;
        }
        if (line.Contains("Missions.Organization."))
        {
            if (Find(Between(line, "Mission: [", "]")) is not { } job) return false;
            job.Org = Regex.Match(line, @"Missions\.Organization\.([A-Za-z_]+)").Groups[1].Value;
            return true;
        }
        if (line.Contains("Creating objective marker") || line.Contains("zoneHostId ["))
            return Marker(line);
        if (!(line.Contains("Added notification") || split != null && line.Contains("] to queue.") ||
              line.Contains("<EndMission>") || line.Contains("<ObjectiveUpserted>") ||
              line.Contains("<CMissionLogEntry::UpdateActiveObjective>") || line.Contains("gamerules=\"") ||
              line.Contains("GameModeDestroyed"))) return false;

        if (time > 0) now = time;
        if (repeat > 0 && now - repeat >= 5)
        {
            foreach (var old in active.Where(j => j.Told && j.Last < repeat - 5)) old.Dropped = true;
            repeat = 0;
        }
        if (line.Contains("gamerules=\"")) arena = Between(line, "gamerules=\"", "\"").StartsWith("EA_");
        if (line.Contains("GameModeDestroyed"))
        {
            foreach (var job in active.Where(j => j.Arena).ToList()) End(job.Id);
            arena = false;
            return true;
        }
        if (line.Contains("<EndMission>"))
        {
            End(Between(line, "MissionId[", "]"));
            return true;
        }
        if (line.Contains("<CMissionLogEntry::UpdateActiveObjective>"))
        {
            var id = Between(line, "Objective updated id=", ",");
            var text = Between(line, "[Text=", "]");
            if (text.StartsWith("<=")) text = "";
            update = new(id, text, Between(line, "flags=", ",").Contains("ShowProgress"),
                line.Contains("hidden=1") || line.Contains("hiddenInUI=1"));
            if (templates.Count > 600) templates.Clear();
            if (text != "") templates[id] = text;
            return false;
        }
        if (line.Contains("<ObjectiveUpserted>"))
        {
            bool going = line.Contains("MISSION_OBJECTIVE_STATE_INPROGRESS");
            var oid = Between(line, "objective_id ", " -");
            if (oid == "" || Find(Between(line, "mission_id ", " -"), going) is not { } job) return false;
            if (going && update is { Progress: true, Hidden: false, Text.Length: > 0 } && update.Id == oid)
                job.Progress[oid] = update.Text;
            else if (!going || update?.Id == oid && update.Hidden) job.Progress.Remove(oid);
            if (going) job.Objectives.TryAdd(oid, "");
            else if (job.Guessed.Remove(oid)) Complete(job, oid);
            return true;
        }

        const string prefix = "Added notification \"";
        var at = line.IndexOf(prefix, StringComparison.Ordinal);
        string words;
        if (at >= 0)
        {
            var tail = line[(at + prefix.Length)..];
            var end = tail.IndexOf('"');
            if (end < 0) { split = tail; return false; }
            words = tail[..end];
        }
        else if (split != null && line.Contains("] to queue.")) { words = split; split = null; }
        else return false;
        if (Find(Between(line, "MissionId: [", "]"), true) is not { } mission) return false;
        var objective = Between(line, "ObjectiveId: [", "]");
        Notify(mission, objective, LogCatalog.Clean(words).TrimEnd(':', ' '), time);
        return true;
    }

    private void Notify(Job job, string oid, string words, long time)
    {
        var colon = words.IndexOfAny([':', '：']);
        var label = (colon < 0 ? words : words[..colon]).ToLowerInvariant();
        var text = words[(colon + 1)..].Trim();
        var clock = time > 0 ? DateTimeOffset.FromUnixTimeSeconds(time).ToString("HH:mm", CultureInfo.InvariantCulture) : "";
        switch (label)
        {
            case "contract accepted":
                if (job.Told && repeat == 0) repeat = now;
                job.Told = true;
                job.Title = text;
                if (job.Accepted == "") job.Accepted = clock;
                break;
            case "new objective":
                if (oid != "") job.Objectives[oid] = text;
                if (text != "" && !job.History.Contains(text))
                {
                    job.History.Add(text);
                    if (job.When == "" && clock != "") job.When = clock + " UTC";
                    Remember(job);
                }
                break;
            case "objective complete":
            case "objective withdrawn":
            case "objective failed":
                Complete(job, oid);
                break;
            default:
                if (label.StartsWith("contract ") || label.StartsWith("objective ") || text == "") break;
                if (oid == "" && job.Title == "") job.Title = text;
                else if (job.Objectives.GetValueOrDefault(oid) == "")
                {
                    job.Objectives[oid] = text;
                    job.Guessed.Add(oid);
                }
                break;
        }
    }

    private static void Complete(Job job, string oid)
    {
        job.Objectives.Remove(oid);
        job.Spots.RemoveAll(s => s.Objective == oid);
    }

    private void Remember(Job job)
    {
        if (job.Definition == "" || job.History.Count == 0) return;
        if (remembered.TryGetValue(job.Definition, out var old) && old.Steps.SequenceEqual(job.History)) return;
        remembered[job.Definition] = new(job.Title, job.History.ToArray(), job.When);
        dirty = true;
    }

    private bool Marker(string line)
    {
        if (Find(Between(line, "missionId [", "]")) is not { } job) return false;
        var oid = Between(line, "objectiveId [", "]");
        var def = Between(line, "contractDefinitionId[", "]");
        if (Guid.TryParseExact(def, "D", out _))
        {
            job.Definition = def;
            job.Generator = Between(line, "generator name [", "]");
            job.Code = Between(line, "contract [", "]");
            job.Waypoints.Add(oid);
            Remember(job);
        }
        var zone = Between(line, "zoneHostId [", "]");
        if (zone.Length == 0 || job.Spots.Count >= 60) return true;
        var pos = Regex.Match(line, @"position \[x: (-?[\d.]+), y: (-?[\d.]+), z: (-?[\d.]+)\]");
        if (!pos.Success) return true;
        var km = new double[3];
        for (int i = 0; i < 3; i++)
        {
            if (!double.TryParse(pos.Groups[i + 1].Value, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v)) return true;
            km[i] = Math.Round(v / 1000, 1);
        }
        job.Spots.Add(new(oid, zone, km));
        return true;
    }

    private List<object> Pins(Job job)
    {
        var pins = new List<object>();
        var local = new List<(string Body, double[] Km)>();
        var global = new HashSet<(string, double, double, double)>();
        foreach (var (oid, zone, km) in job.Spots)
        {
            if (pins.Count == 12) break;
            var action = oid.StartsWith("pickup") ? "pick" : oid.StartsWith("dropoff") ? "drop" : "go";
            var say = job.Objectives.GetValueOrDefault(oid, "");
            if (planets.TryGetValue(zone, out var b))
            {
                if (km.Sum(v => v * v) <= 10000 || local.Any(p => p.Body == b &&
                    p.Km.Zip(km, (x, y) => Math.Abs(x - y)).Max() < 3)) continue;
                local.Add((b, km));
                pins.Add(new { b, km, @do = action, o = oid, say });
            }
            else if (km.Max(Math.Abs) > 1e6)
            {
                var gm = km.Select(v => Math.Round(v / 1e6, 6)).ToArray();
                if (global.Add((oid, gm[0], gm[1], gm[2]))) pins.Add(new { gm, @do = action, o = oid, say });
            }
        }
        return pins;
    }

    private string Fill(Job job, string template)
    {
        foreach (var (id, word) in job.Objectives)
        {
            if (!templates.TryGetValue(id, out var example)) continue;
            var token = Regex.Match(example, @"~mission\(([^)]+)\)");
            if (!token.Success || token.NextMatch().Success) continue;
            var tail = example.Length - token.Index - token.Length;
            if (word.Length > token.Index + tail && word.StartsWith(example[..token.Index], StringComparison.OrdinalIgnoreCase)
                && word.EndsWith(example[^tail..], StringComparison.OrdinalIgnoreCase))
                job.Variables[token.Groups[1].Value] = word[token.Index..^tail].Trim();
        }
        return Regex.Replace(template, @"~mission\(([^)]+)\)", m => job.Variables.GetValueOrDefault(m.Groups[1].Value, m.Groups[1].Value)).Trim();
    }

    private static string[] Derive(Job job)
    {
        var name = Regex.Replace(job.Title, @"\s*\[(?:BP|[-\d/, ]+Rep)\]\*?", "", RegexOptions.IgnoreCase);
        var claim = Regex.Match(name, @"^Claim #(\d+):\s*(.*?)\s*Salvage Rights", RegexOptions.IgnoreCase);
        if (claim.Success) return ["Locate Claim #" + claim.Groups[1].Value, "Salvage the " + claim.Groups[2].Value];
        var target = Regex.Match(name, @"(?:Contract|Bounty|Warrant)[^:]*:\s*(.+?)\s+(?:Elimination|Takedown|Kill)\b|\b(?:Eliminate|Kill)\s+(.+)$", RegexOptions.IgnoreCase);
        if (target.Success) return ["Find and eliminate " + (target.Groups[1].Value + target.Groups[2].Value).Trim()];
        var code = job.Code + " " + job.Generator;
        if (Regex.IsMatch(code, "Bounty|EliminateSpecific|KillShip", RegexOptions.IgnoreCase)) return ["Find and eliminate the target"];
        if (code.Contains("Salvage", StringComparison.OrdinalIgnoreCase)) return ["Locate the salvage site", "Salvage the wreck"];
        if (code.Contains("Refuel", StringComparison.OrdinalIgnoreCase)) return ["Go to the ship that needs fuel", "Refuel it"];
        var steps = new List<string>();
        foreach (var (prefix, verb) in new[] { ("pickup_", "Pick up"), ("dropoff_", "Deliver") })
        {
            var n = job.Waypoints.Count(o => o.StartsWith(prefix));
            if (n > 0) steps.Add($"{verb} the cargo ({n} stop{(n == 1 ? "" : "s")})");
        }
        return steps.ToArray();
    }

    private Dictionary<string, object>? Card(Job job)
    {
        var steps = job.Objectives.OrderBy(x => x.Key.Length).ThenBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => x.Value).Where(x => x != "").ToList();
        steps.AddRange(job.Progress.Values.Select(t => Fill(job, t) + "  ·  % shows on the game HUD only"));
        if (job.Title == "" && steps.Count == 0) return null;
        var card = new Dictionary<string, object> { ["mid"] = job.Id, ["title"] = job.Title };
        if (steps.Count == 0)
        {
            var previous = jobs.Values.LastOrDefault(j => j.Title.Equals(job.Title, StringComparison.OrdinalIgnoreCase) && j.History.Count > 0);
            if (job.History.Count > 0) steps.AddRange(job.History);
            else if (previous != null || remembered.ContainsKey(job.Definition))
            {
                var prior = previous == null ? remembered[job.Definition] : new(previous.Title, previous.History.ToArray(), previous.When);
                steps.AddRange(prior.Steps);
                card["recalled"] = prior.When == "" ? "earlier" : prior.When;
            }
            else
            {
                steps.AddRange(Derive(job));
                if (steps.Count > 0) card["derived"] = true;
            }
        }
        card["objectives"] = steps;
        var pins = Pins(job);
        if (pins.Count > 0) card["pins"] = pins;
        bool wikelo = job.Title.Contains("Wikelo", StringComparison.OrdinalIgnoreCase);
        var giver = catalog.Lookup("GIVERS", job.Org) ?? catalog.Lookup("GIVERS", job.Generator.Split('_')[0]);
        var category = catalog.Category(job.Code + " " + job.Generator);
        if (giver != null || wikelo) card["giver"] = giver ?? "Wikelo";
        if (category != null || wikelo) card["category"] = category ?? "COLLECTION";
        if (job.Accepted != "") card["accepted"] = job.Accepted;
        if (catalog.Pay(job.Definition) is { } pay) card["pays"] = pay;
        return card;
    }

    public MissionList Snapshot(string session)
    {
        if (dirty)
        {
            data.Save("contract-steps", remembered);
            dirty = false;
        }
        return new(session, active.Where(j => !j.Dropped).Select(Card).OfType<Dictionary<string, object>>().ToArray(), recent.ToArray());
    }
}
