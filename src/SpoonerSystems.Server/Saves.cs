using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal static class Files
{
    // Write beside the destination so replacement stays on the same volume.
    public static void Replace(string path, byte[] contents, bool overwrite = true)
    {
        string part = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            File.WriteAllBytes(part, contents);
            File.Move(part, path, overwrite);
        }
        finally { File.Delete(part); }
    }

    public static long Milliseconds => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static double Now => Milliseconds / 1000d;
    public static double Timestamp(string file) => (File.GetLastWriteTimeUtc(file) - DateTime.UnixEpoch).TotalSeconds;
}

internal static class Fields
{
    public static string? Text(this JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    public static long? Number(this JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<long>(out var number) ? number : null;
}

internal sealed class Saves(ServerOptions options, Dashboard state, ILogger<Saves> logger)
{
    private readonly Lock gate = new();

    public void Map(RouteGroupBuilder api)
    {
        api.MapGet("/config", () => Read("config") ?? new JsonObject());
        api.Write("/desktop/import", Import, 4_194_304);
        api.Write("/desktop/preferences", changes =>
        {
            lock (gate)
            {
                var config = Read("config") ?? new JsonObject();
                foreach (var (key, value) in changes)
                {
                    if (key is not ("gameRoots" or "gameRoot" or "voice" or "voiceWas" or "voiceOff" or "lowFly"
                        or "rrrCheck" or "autoUpdate" or "downloadMbps")) return Api.Invalid();
                    config[key] = value?.DeepClone();
                }
                Save("config",config);
            }
            state.Notify();
            return Results.Ok(new { ok = true });
        },16384);
        api.Write("/config", doc =>
        {
            lock (gate) Save("config", doc);
            state.Notify();
            return Results.Ok(new { ok = true });
        });
        api.MapGet("/bpkeep", () => new { s = Read("blueprints-kept") });
        api.Write("/bpkeep", Blueprints);
        api.Write("/desktop/blueprints/edit", edit => ChangeBlueprint(edit)
            ? Results.Ok(new { s = Read("blueprints-kept") }) : Api.Invalid(), 4096);
        api.MapGet("/used", Usage);
        api.Write("/used", Increment);
        api.MapGet("/marks", () => Markers.Response(MarkData()));
        api.Write("/marks", EditMarks);
        state.Saved(Read("blueprints-kept")?["t"].Number() ?? 0, MarkData()["v"].Number() ?? 0, initial: true);
    }

    // Validate with the normal save handlers, and recheck under the same lock as
    // incoming device edits. Never accept a file path or a legacy list identity.
    private IResult Import(JsonObject request)
    {
        var name = request["name"].Text();
        if (name is not ("markers" or "blueprints-kept" or "wheel-used") ||
            request["data"] is not JsonObject data) return Api.Invalid();
        lock (gate)
        {
            if (File.Exists(Path.Combine(options.Data,name + ".json")))
                return Results.Ok(new { imported = false });
            switch (name)
            {
                case "markers":
                    if (data["marks"] is not JsonArray { Count: > 0 } marks) return Api.Invalid();
                    var list = Markers.Apply(MarkData(),new JsonObject { ["put"] = marks.DeepClone(), ["go"] = data["go"].Text() });
                    if (list == null) return Api.Invalid();
                    Save(name,list);
                    state.Saved(markers:list["v"]!.GetValue<long>());
                    break;
                case "blueprints-kept":
                    if (data["hunt"] is not JsonArray && data["got"] is not JsonObject &&
                        data["ticks"] is not JsonObject && data["ranks"] is not JsonObject) return Api.Invalid();
                    data["t"] = Files.Milliseconds;
                    Blueprints(new JsonObject { ["s"] = data.DeepClone() });
                    break;
                default:
                    if (data["ship"] is not JsonObject && data["emote"] is not JsonObject) return Api.Invalid();
                    foreach (var group in new[] {"ship","emote"})
                        if (data[group] is JsonObject counts)
                            Increment(new JsonObject { ["list"] = group, ["merge"] = counts.DeepClone() });
                    break;
            }
            return Results.Ok(new { imported = true });
        }
    }

    internal JsonObject? Read(string name)
    {
        lock (gate)
        {
            var path = Path.Combine(options.Data, name + ".json");
            if (!File.Exists(path)) return null;
            try { return JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject; }
            catch (JsonException)
            {
                logger.LogWarning("Cannot parse {Name}.json. Using defaults.", name);
                return null;
            }
        }
    }

    private void Save(string name, JsonObject doc) =>
        Files.Replace(Path.Combine(options.Data, name + ".json"), JsonSerializer.SerializeToUtf8Bytes(doc));

    private static JsonObject CleanBlueprints(JsonObject s)
    {
        static bool Key(string? k) => k?.Length is > 0 and <= 200;
        var hunt = new JsonArray();
        foreach (var item in (s["hunt"] as JsonArray ?? []).Take(3000))
            if (Key(item.Text())) hunt.Add(item.Text());

        var ticks = new JsonObject();
        foreach (var (key, value) in (s["ticks"] as JsonObject ?? []).Take(3000))
        {
            if (!Key(key) || value is not JsonObject group) continue;
            var checkedItems = new JsonObject();
            foreach (var index in group.Select(x => x.Key).Take(40))
                if (index.Length > 0 && index.All(char.IsDigit)) checkedItems[index] = 1;
            if (checkedItems.Count > 0) ticks[key] = checkedItems;
        }

        var got = new JsonObject();
        foreach (var (key, value) in (s["got"] as JsonObject ?? []).Take(5000))
        {
            if (!Key(key)) continue;
            if (value.Number() is long n) got[key] = n == 0 ? 0L : 1L;
            else if (value is JsonValue v && v.TryGetValue<bool>(out var b)) got[key] = b ? 1L : 0L;
        }
        var ranks = new JsonObject();
        foreach (var (key, value) in (s["ranks"] as JsonObject ?? []).Take(500))
            if (Key(key) && value.Number() is >= 0 and < 100) ranks[key] = value.Number();

        var t = s["t"].Number() ?? Files.Milliseconds;
        return new JsonObject { ["hunt"] = hunt, ["ticks"] = ticks, ["got"] = got, ["ranks"] = ranks, ["t"] = t };
    }

    private IResult Blueprints(JsonObject body)
    {
        if (body["s"] is not JsonObject s) return Api.Invalid();
        var clean = CleanBlueprints(s);
        var t = clean["t"]!.GetValue<long>();
        lock (gate)
        {
            var current = Read("blueprints-kept");
            if (current?["t"].Number() > t) return Results.Ok(new { ok = true, s = current });
            Save("blueprints-kept", clean);
            state.Saved(blueprints: t);
        }
        return Results.Ok(new { ok = true, s = clean });
    }

    // Paired devices submit one edit at a time. Never replace the local list with a device snapshot.
    internal bool ChangeBlueprint(JsonObject edit)
    {
        string? Key(string field) => edit[field].Text() is { Length: > 0 and <= 150 } key &&
            !key.Any(c => c < ' ') ? key : null;
        var toggle = edit["on"]?.GetValueKind();
        bool validToggle = toggle is JsonValueKind.True or JsonValueKind.False;
        bool on = toggle == JsonValueKind.True;
        lock (gate)
        {
            var doc = CleanBlueprints(Read("blueprints-kept") ?? new());
            var hunt = doc["hunt"]!.AsArray();
            var ticks = doc["ticks"]!.AsObject();
            var ranks = doc["ranks"]!.AsObject();
            if (Key("hunt") is string item && validToggle)
            {
                for (int i = hunt.Count - 1; i >= 0; i--)
                    if (hunt[i].Text() == item) hunt.RemoveAt(i);
                if (on) hunt.Add(item);
                else ticks.Remove(item);
            }
            else if (Key("tick") is string tick && validToggle && edit["part"].Number() is long part and >= 0 and <= 39)
            {
                var group = (ticks[tick] ??= new JsonObject()).AsObject();
                if (on) group[part.ToString()] = 1;
                else group.Remove(part.ToString());
            }
            else if (Key("got") is string got && validToggle) doc["got"]![got] = on ? 1L : 0L;
            else if (Key("rank") is string rank && edit.ContainsKey("n"))
            {
                if (edit["n"] == null) ranks.Remove(rank);
                else if (edit["n"].Number() is long n and >= 0 and <= 99) ranks[rank] = n;
                else return false;
            }
            else if (Key("move") is string move && edit["to"].Number() is long to and >= 0 and <= 3000)
            {
                var entry = hunt.FirstOrDefault(x => x.Text() == move);
                if (entry == null) return false;
                hunt.Remove(entry);
                hunt.Insert(Math.Min((int)to, hunt.Count), entry);
            }
            else return false;

            var previous = doc["t"]!.GetValue<long>();
            if (previous == long.MaxValue) return false;
            var next = Math.Max(Files.Milliseconds, previous + 1);
            doc["t"] = next;
            Save("blueprints-kept", CleanBlueprints(doc));
            state.Saved(blueprints: next);
            return true;
        }
    }

    private JsonObject Usage() => Read("wheel-used") ?? new JsonObject { ["ship"] = new JsonObject(), ["emote"] = new JsonObject() };

    private IResult Increment(JsonObject body)
    {
        static bool Valid(string? id) => id?.Length is > 0 and <= 64 && Regex.IsMatch(id, @"^[A-Za-z0-9_]+\z");
        var list = body["list"].Text();
        if (list is not ("ship" or "emote")) return Api.Invalid();
        lock (gate)
        {
            var all = Usage();
            if (all[list] is not JsonObject used) all[list] = used = new();
            var id = body["id"].Text();
            if (Valid(id))
                used[id!] = new JsonObject { ["n"] = (used[id!]?["n"].Number() ?? 0) + 1, ["t"] = Files.Milliseconds };
            else if (body["merge"] is JsonObject merge)
            {
                foreach (var (key, entry) in merge.Take(300))
                {
                    if (!Valid(key) || entry is not JsonObject x || x["n"].Number() is not long count) continue;
                    if (count > (used[key]?["n"].Number() ?? 0))
                        used[key] = new JsonObject { ["n"] = Math.Min(count, 1000000), ["t"] = x["t"].Number() ?? 0 };
                }
            }
            else return Api.Invalid();

            foreach (var item in used.OrderBy(e => e.Value?["n"].Number()).ThenBy(e => e.Value?["t"].Number())
                                     .Take(used.Count - 300).ToArray())
                used.Remove(item.Key);
            Save("wheel-used", all);
            return Results.Ok(new { ok = true, used });
        }
    }

    internal JsonObject MarkData() => Read("markers") ??
        new JsonObject { ["k"] = "", ["v"] = 0L, ["go"] = "", ["marks"] = new JsonArray() };

    internal IResult EditMarks(JsonObject body)
    {
        lock (gate)
        {
            var current = MarkData();
            var key = body["k"].Text();
            if (!string.IsNullOrEmpty(key) && key != current["k"].Text())
                return Results.Ok(new { ok = false, status = "OTHER_LIST" });
            var updated = Markers.Apply(current, body);
            if (updated == null) return Api.Invalid();
            if (updated != current)
            {
                Save("markers", updated);
                state.Saved(markers: updated["v"]!.GetValue<long>());
            }
            return Markers.Response(updated);
        }
    }
}

