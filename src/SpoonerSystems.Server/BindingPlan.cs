using System.Xml.Linq;

namespace SpoonerSystems.Server;

internal sealed class BindingPlan
{
    private static readonly HashSet<string> Modifiers = ["lalt", "ralt", "lctrl", "rctrl", "lshift", "rshift"];
    private static readonly string[] Spares = Enumerable.Range(0, 10).Select(n => $"np_{n}")
        .Concat(["np_subtract", "np_multiply", "np_divide", "np_period", "np_enter", "insert", "delete", "home", "end", "pgup", "pgdn"])
        .Select(key => "rctrl+" + key).ToArray();
    private static readonly string[] Owned = new[] { "rctrl", "rshift" }
        .SelectMany(mod => Enumerable.Range(1, 12).Select(n => $"{mod}+f{n}"))
        .Concat(Enumerable.Range(0, 10).Select(n => $"rshift+np_{n}")).Concat(Spares).ToArray();
    private static readonly string[] Retired = ["v_weapon_preset_guns0", "v_weapon_preset_guns1", "v_weapon_preset_guns2",
        "v_weapon_preset_guns3", "v_weapon_preset_next", "v_weapon_preset_prev"];

    private readonly Dictionary<string, BindingDefinition> definitions = [];
    private readonly Dictionary<string, string?> overrides = [];
    private readonly Dictionary<string, List<string>> pads = [];
    private readonly Dictionary<string, string> lone = [];
    private readonly Dictionary<string, string?> effective = [];
    private readonly Dictionary<string, string[]> clashes = [];
    public Dictionary<string, string?> Add { get; } = [];

    private static string? Normalize(string? raw)
    {
        if (raw == null || raw.Trim() is "" or "-") return null;
        var parts = raw.ToLowerInvariant().Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var keys = parts.Where(k => !Modifiers.Contains(k)).ToArray();
        return keys.Length == 1 ? string.Join('+', parts.Where(Modifiers.Contains).Append(keys[0])) : null;
    }

    private string Mode(string id) => definitions.GetValueOrDefault(id)?.Mode ?? "";

    public BindingPlan(BindingCatalog catalog, XElement? root)
    {
        foreach (var item in catalog.Definitions)
        {
            definitions.TryAdd(item.Id, item);
            if (Normalize(item.Keyboard) is { } key) effective.TryAdd(item.Id, key);
            if (item.Keyboard?.Trim().ToLowerInvariant() is string mod && Modifiers.Contains(mod)) lone.TryAdd(item.Id, mod);
        }
        foreach (var action in root?.Descendants("actionmap").Elements("action") ?? [])
        {
            if ((string?)action.Attribute("name") is not string id) continue;
            foreach (var binding in action.Elements("rebind"))
            {
                var input = (string?)binding.Attribute("input") ?? "";
                if (input.StartsWith("kb1_"))
                {
                    var raw = input[4..].Trim().ToLowerInvariant();
                    if (Modifiers.Contains(raw)) lone[id] = raw;
                    else lone.Remove(id);
                    effective[id] = overrides[id] = Normalize(raw);
                }
                else if ((input.StartsWith("js") || input.StartsWith("gp")) && input.Contains('_') &&
                         input[(input.IndexOf('_') + 1)..].Trim() != "")
                {
                    if (!pads.TryGetValue(id, out var list)) pads[id] = list = [];
                    list.Add(input);
                }
            }
        }
        var groups = GameActions.Pressable.Where(a => effective.GetValueOrDefault(a) != null)
            .GroupBy(a => (effective[a], Mode(a)));
        foreach (var group in groups)
        foreach (var id in group)
            clashes[id] = group.Where(other => other != id).Order(StringComparer.Ordinal).ToArray();
    }

    public object Describe(string path)
    {
        var result = new Dictionary<string, object>();
        foreach (var id in GameActions.Pressable)
            result[id] = new { keys = effective.GetValueOrDefault(id), mode = Mode(id), yours = overrides.ContainsKey(id),
                label = definitions.GetValueOrDefault(id)?.Label ?? id, pads = pads.GetValueOrDefault(id) ?? [],
                clash = clashes.GetValueOrDefault(id) ?? [] };
        result["_file"] = new { path, saved = File.Exists(path) ? Files.Timestamp(path) : (double?)null };
        return result;
    }

    internal DesktopBinding[] DesktopActions(BindingCatalog catalog) => GameActions.Pressable
        .Select(id =>
        {
            var maps = catalog.Definitions.Where(d => d.Id == id).Select(d => d.Map).Distinct().ToArray();
            return new DesktopBinding(id, maps.Length == 1 ? maps[0] : null, definitions.GetValueOrDefault(id)?.Label ?? id,
                Mode(id), effective.GetValueOrDefault(id), overrides.ContainsKey(id),
                pads.GetValueOrDefault(id)?.ToArray() ?? [], clashes.GetValueOrDefault(id) ?? []);
        }).OrderBy(action => action.Label).ToArray();

    public string? Plan()
    {
        var modifiers = lone.Values.ToHashSet();
        bool Blocked(string key) => key.Split('+').SkipLast(1).Any(modifiers.Contains);
        string? Spare() => Spares.FirstOrDefault(k => !Blocked(k) && !effective.ContainsValue(k));
        void Give(string id, string? key) => effective[id] = Add[id] = key;
        const string exhausted = "ran out of spare keys";

        foreach (var id in Retired)
            if (definitions.ContainsKey(id) && Owned.Contains(overrides.GetValueOrDefault(id))) Give(id, null);

        var actions = GameActions.Pressable.Where(definitions.ContainsKey).ToArray();
        // Reclaim previous automatic assignments whose modifier now fires an action by itself.
        foreach (var id in actions.Where(a => overrides.GetValueOrDefault(a) is string k && Owned.Contains(k) && Blocked(k))
                     .OrderByDescending(a => Array.IndexOf(Owned, overrides[a])))
        {
            if (Spare() is not string spare) return exhausted;
            Give(id, spare);
        }
        foreach (var id in actions)
        {
            var key = effective.GetValueOrDefault(id);
            if (Add.ContainsKey(id) || key != null && (overrides.ContainsKey(id) || !key.Split('+').Contains("ralt"))) continue;
            if (Spare() is not string spare) return exhausted;
            Give(id, spare);
        }

        var taken = actions.Where(a => !clashes.TryGetValue(a, out var group) || group.Length == 0)
            .Select(a => (effective.GetValueOrDefault(a), Mode(a))).ToHashSet();
        foreach (var id in actions.Where(a => clashes.GetValueOrDefault(a)?.Length > 0 && !Add.ContainsKey(a)).Order(StringComparer.Ordinal))
        {
            var key = Normalize(definitions[id].Keyboard);
            if (key == null || key == effective[id] || taken.Contains((key, Mode(id))) || key.Split('+').Contains("ralt"))
                key = Spare();
            if (key == null) return exhausted;
            taken.Add((key, Mode(id)));
            Give(id, key);
        }
        return null;
    }

    public void Apply(XElement profile)
    {
        foreach (var (id, key) in Add)
            BindingEditor.Rebind(profile, definitions[id].Map, id, "kb", 1, key, automatic: true);
    }
}
