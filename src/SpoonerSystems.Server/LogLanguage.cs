using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed class LogLanguage
{
    private readonly Dictionary<string,string> ships = new(), stations = new();
    private readonly List<(Regex Pattern, Func<Match, string> English)> rules = [];
    private readonly LogCatalog catalog;
    private static readonly Regex Placeholder = new(@"%(?:\d+\$)?l?[sSudi]");

    public LogLanguage(string dir, LogCatalog catalog)
    {
        this.catalog = catalog;
        foreach (var pack in LogCatalog.Packs(dir)) Register(pack);
        foreach (var language in catalog.Words.GetProperty("langs").EnumerateObject())
            Register(language.Value.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetString()!));
    }

    private void Register(Dictionary<string,string> pack)
    {
        const string injury = "hud_actorstatus_injurywarning_";
        string Text(string key) => pack.GetValueOrDefault(key) ?? catalog.Lookup("GAME_LINES", key) ?? "";
        foreach (var (key, value) in pack)
        {
            var clean = LogCatalog.Clean(value);
            if (clean == "") continue;
            if (key.StartsWith("vehicle_name") && !key.EndsWith("_short") && !key.EndsWith("_desc"))
                ships.TryAdd(clean.ToLowerInvariant(), key[12..]);
            if (catalog.Words.GetProperty("places").TryGetProperty(key, out var station))
                stations.TryAdd(clean.ToLowerInvariant(), station.GetString()!);
            var english = catalog.Lookup("CONTRACT_LINES", key) ?? catalog.Lookup("GAME_LINES", key);
            if (english == null || english == clean) continue;
            if (key.StartsWith("mobiglas_") && clean.Contains("%s"))
                RegisterFormat(clean, m => english + " " + m.Groups[1].Value.Trim());
            else if (key is "hud_enter_green_zone" or "hud_leave_green_zone")
                RegisterFormat(clean, _ => english);
            else if (key is "hud_law_enteredjurisdiction" or "refinery_ui_jobcomplete")
                RegisterFormat(clean, m => english.Replace("%ls", m.Groups[1].Value));
            else if (key == "refinery_ui_multiplejobscomplete")
            {
                var placeFirst = Placeholder.Match(clean).Value.EndsWith("s", StringComparison.OrdinalIgnoreCase);
                RegisterFormat(clean, m => english.Replace("%ls", m.Groups[placeFirst ? 1 : 2].Value)
                    .Replace("%u", m.Groups[placeFirst ? 2 : 1].Value));
            }
        }
        foreach (var action in new[] { "joined_auto", "left" })
        {
            var key = "comms_local_player_" + action;
            if (!pack.ContainsKey(key) && !pack.ContainsKey("comms_suffix_ship_channel")) continue;
            var channel = Text("comms_suffix_ship_channel").Replace("%S", "%s");
            var phrase = Text(key).Replace("%s", channel);
            RegisterFormat(phrase, m => $"You have {(action == "left" ? "left" : "joined")} channel '{m.Groups[1].Value}'.");
        }
        if (!pack.Keys.Any(k => k.StartsWith(injury))) return;
        var severity = new[] { "deadlyinjury", "majorinjury", "injury" };
        var parts = new[] { "head", "torso", "leftarm", "rightarm", "leftleg", "rightleg" };
        RegisterFormat(Text(injury + "base"), m =>
        {
            var level = Array.FindIndex(severity, v => Text(injury + "severity_" + v).Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
            var part = parts.FirstOrDefault(v => Text(injury + "bodypart_" + v).Equals(m.Groups[2].Value, StringComparison.OrdinalIgnoreCase));
            if (part == null || level < 0) return m.Value;
            return $"{catalog.Lookup("GAME_LINES", injury + "severity_" + severity[level])} - {catalog.Lookup("GAME_LINES", injury + "bodypart_" + part)} - Tier {level + 1}";
        });
    }

    private void RegisterFormat(string format, Func<Match,string> translate)
    {
        var segments = Placeholder.Split(LogCatalog.Clean(format));
        if (segments.Length > 4) return;
        var pattern = string.Join("(.+?)", segments.Select(Regex.Escape));
        rules.Add((new Regex("^" + pattern + "$", RegexOptions.NonBacktracking), translate));
    }

    public string? ShipClass(string name)
    {
        if (name.StartsWith("@vehicle_Name")) return name[13..].ToLowerInvariant();
        var key = Regex.Replace(name, @"\s+", " ").ToLowerInvariant();
        return catalog.Ships.GetValueOrDefault(key) ?? ships.GetValueOrDefault(key) ??
            (catalog.Words.GetProperty("ships").TryGetProperty(key, out var known) ? known.GetString() : null);
    }

    public string Translate(string line)
    {
        const string prefix = "Added notification \"";
        var at = line.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length;
        var rest = LogCatalog.Clean(line[at..]);
        var end = rest.IndexOf(": \" [", StringComparison.Ordinal);
        var words = end < 0 ? rest : rest[..end].Trim();
        if (words.Length < 500)
        {
            foreach (var (rx, translate) in rules)
            {
                var match = rx.Match(words);
                if (!match.Success) continue;
                words = translate(match);
                break;
            }
        }
        const string completed = " been Completed at ";
        var station = words.IndexOf(completed, StringComparison.Ordinal);
        if (station >= 0 && words.Contains("Refinery Work Order"))
        {
            var pos = station + completed.Length;
            if (stations.TryGetValue(words[pos..].ToLowerInvariant(), out var name)) words = words[..pos] + name;
        }
        return line[..at] + words + (end < 0 ? "" : rest[end..]);
    }
}

internal sealed class BlueprintHistory(GameFiles files, LogCatalog catalog)
{
    private sealed record Journal(FileCursor Cursor, Dictionary<string,string> Receipts);
    private readonly Dictionary<string,Journal> journals = [];
    private readonly Lock gate = new();

    public object Read()
    {
        lock (gate)
        {
            if (!files.Builds().TryGetValue("LIVE", out var dir)) return new { got = Array.Empty<string[]>() };
            var backup = Path.Combine(dir, "logbackups");
            var paths = (Directory.Exists(backup) ? Directory.GetFiles(backup, "*.log") : [])
                .Append(Path.Combine(dir, "Game.log")).Where(File.Exists).ToHashSet();
            foreach (var stale in journals.Keys.Except(paths).ToArray()) journals.Remove(stale);
            var templates = new List<string> { "Received Blueprint: %s" };
            var translations = new Dictionary<string, string>();
            foreach (var pack in LogCatalog.Packs(dir))
            {
                if (pack.TryGetValue("crafting_hud_notification_received_blueprint", out var format) && format.Contains("%s"))
                    templates.Add(format);
                foreach (var (key, value) in pack)
                    if (catalog.Blueprints.TryGetValue(key, out var en)) translations[value] = en;
            }
            var patterns = templates.Select(t => new Regex("^<([^>]+)>.*?Added notification \"" +
                Regex.Escape(t).Replace("%s", "(.+?)") + ": \" \\[", RegexOptions.NonBacktracking)).ToArray();
            foreach (var path in paths)
            {
                var file = new FileInfo(path);
                if (!journals.TryGetValue(path, out var journal) || journal.Cursor.Replaced(file))
                    journals[path] = journal = new(new(file), []);
                journal.Cursor.Read(file, line =>
                {
                    if (!line.Contains("Added notification")) return;
                    foreach (var pattern in patterns)
                    {
                        var match = pattern.Match(line);
                        if (!match.Success) continue;
                        var name = LogCatalog.Clean(match.Groups[2].Value);
                        name = translations.GetValueOrDefault(name, name);
                        var stamp = match.Groups[1].Value;
                        if (string.CompareOrdinal(stamp, journal.Receipts.GetValueOrDefault(name)) > 0) journal.Receipts[name] = stamp;
                        break;
                    }
                }, CancellationToken.None);
            }
            return new { got = journals.Values.SelectMany(j => j.Receipts).GroupBy(x => x.Key)
                .Select(g => new[] {g.Key, g.Max(x => x.Value)}).OrderByDescending(x => x[1], StringComparer.Ordinal).ToArray() };
        }
    }
}
