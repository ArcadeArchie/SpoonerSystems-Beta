using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

// Static lookup data from the bundled 0.2.6 service, kept separate from user-learned names.
internal sealed class LogCatalog(ServerOptions options)
{
    private static T Load<T>(ServerOptions options, string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "LogData", name + ".json");
        if (options.Update != null)
        {
            var file = Path.Combine(options.Update, name == "name_keys" ? "app/bp" : "server", name + ".json");
            if (File.Exists(file)) path = file;
        }
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path))!;
    }
    private readonly JsonElement tables = JsonSerializer.Deserialize<JsonElement>(
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "LogTables.json")));
    public readonly JsonElement Words = Load<JsonElement>(options, "game_words");
    public readonly Dictionary<string,string> Ships = Load<Dictionary<string,string>>(options, "ship_names");
    public readonly Dictionary<string,string> Kit = Load<Dictionary<string,string>>(options, "kit_map");
    public readonly Dictionary<string,string[]> Weapons = Load<Dictionary<string,string[]>>(options, "weapon_names");
    public readonly Dictionary<string,string> Blueprints = Load<Dictionary<string,string>>(options, "name_keys");
    private sealed record RewardTable(JsonElement Names, JsonElement Pools, Dictionary<string, JsonElement> Contracts);
    private static RewardTable ReadRewards(ServerOptions options)
    {
        var root = Load<JsonElement>(options, "contract_rewards");
        return new(root.GetProperty("names"), root.GetProperty("pools"),
            root.GetProperty("contracts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value));
    }
    private readonly Lazy<RewardTable> rewards = new(() => ReadRewards(options));
    public string? Lookup(string table, string key) =>
        tables.GetProperty(table).TryGetProperty(key, out var value) ? value.GetString() : null;
    public bool Named(string id) => tables.GetProperty("named_by_game").EnumerateArray().Any(v => v.GetString() == id);
    public string? Category(string code)
    {
        foreach (var pair in tables.GetProperty("CATEGORIES").EnumerateArray())
            if (Regex.IsMatch(code, pair[0].GetString()!, RegexOptions.IgnoreCase)) return pair[1].GetString();
        return null;
    }

    public object? Pay(string definition)
    {
        if (definition == "" || !rewards.Value.Contracts.TryGetValue(definition, out var item)) return null;
        var names = rewards.Value.Names;
        var pools = rewards.Value.Pools;
        object[] Pair(JsonElement x) => [names[x[0].GetInt32()], x[1]];
        var result = new Dictionary<string, object>();
        foreach (var key in new[] { "rep", "aff" })
            if (item.TryGetProperty(key, out var points)) result[key] = points;
        if (item.TryGetProperty("bp", out var bp))
            result["bp"] = bp.EnumerateArray().Select(x => new
            {
                chance = x[1], names = pools[x[0].GetInt32()].EnumerateArray().Select(i => names[i.GetInt32()])
            });
        if (item.TryGetProperty("items", out var items)) result["items"] = items.EnumerateArray().Select(Pair);
        if (item.TryGetProperty("oneof", out var groups))
            result["oneof"] = groups.EnumerateArray().Select(g => g.EnumerateArray().Select(s => s.EnumerateArray().Select(Pair)));
        return result;
    }

    public static string Clean(string text) => Regex.Replace(text, @"</?EM\d*>", "", RegexOptions.IgnoreCase).Replace('\u00a0', ' ').Trim();
    public static IEnumerable<Dictionary<string, string>> Packs(string dir)
    {
        var path = Path.Combine(dir, "Data", "Localization");
        if (!Directory.Exists(path)) yield break;
        foreach (var folder in Directory.EnumerateDirectories(path))
        {
            var file = Path.Combine(folder, "global.ini");
            if (!File.Exists(file)) continue;
            var rows = new Dictionary<string, string>();
            foreach (var line in File.ReadLines(file))
            {
                var idx = line.IndexOf('=');
                if (idx <= 0 || line.Length - idx > 301) continue;
                var key = line[..idx].Split(',')[0].Trim().ToLowerInvariant();
                var value = line[(idx + 1)..].Trim();
                if (value.Length > 0) rows[key] = value;
            }
            yield return rows;
        }
    }
}

internal sealed class LogData(ServerOptions options, ILogger<LogData> logger)
{
    public T Read<T>(string file) where T : new()
    {
        string path = Path.Combine(options.Data, file + ".json");
        if (File.Exists(path))
        {
            try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), JsonSerializerOptions.Web) ?? new T(); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            { logger.LogWarning(e, "Could not read {File}", file); }
        }
        return new T();
    }

    public void Save<T>(string file, T value)
    {
        try
        {
            Files.Replace(Path.Combine(options.Data, file + ".json"), JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A failed cache write must not interrupt delivery of the parsed log.
            logger.LogWarning(e, "Could not persist {File}. Changes remain in memory.", file);
        }
    }
}
