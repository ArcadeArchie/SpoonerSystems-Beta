using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal static class Markers
{
    private static readonly Dictionary<string, int> Lengths = new()
    {
        ["b"] = 80, ["name"] = 80, ["note"] = 300, ["kind"] = 20, ["sn"] = 60, ["from"] = 60, ["sv"] = 80
    };

    private static bool Id(string? id) => id != null && Regex.IsMatch(id, @"^[\w-]{1,40}\z");
    private static bool Numeric(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && Math.Abs(d) < 1e15;
    private static bool Valid(JsonObject m)
    {
        if (m.Count > 30 || !Id(m["id"].Text()) || m["b"].Text() == null || !Numeric(m["t"]) ||
            m["v"] is not JsonArray { Count: 3 } coords || !coords.All(Numeric)) return false;
        foreach (var (key, value) in m)
        {
            if (key == "v") continue;
            if (Lengths.TryGetValue(key, out var max))
            {
                if (value.Text() is not string word || word.Length > max) return false;
            }
            else if (value != null && value.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)
                     && !Numeric(value) && value.Text()?.Length is not <= 40) return false;
        }
        return true;
    }

    private static bool Empty(JsonNode? value) =>
        value == null || value.Text() == "" || value.GetValueKind() == JsonValueKind.False || value.Number() == 0;

    public static IResult Response(JsonObject doc)
    {
        doc["ok"] = true;
        return Results.Ok(doc);
    }

    public static JsonObject? Apply(JsonObject current, JsonObject request)
    {
        var put = request["put"] as JsonArray ?? [];
        var set = request["set"] as JsonArray ?? [];
        var del = request["del"] as JsonArray ?? [];
        if (put.Count > 400 || set.Count > 400 || del.Count > 1000) return null;
        var list = (current["marks"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(m => m.DeepClone().AsObject()).ToList();

        // Synchronizing an existing marker fills gaps. Only explicit edits overwrite a custom name.
        foreach (var item in put.Reverse())
        {
            if (item is not JsonObject m || !Valid(m)) return null;
            var old = list.Find(x => x["id"].Text() == m["id"].Text());
            if (old == null) { list.Insert(0, m.DeepClone().AsObject()); continue; }
            foreach (var (key, value) in m)
            {
                if (key == "auto" && !Empty(value)) continue;
                if (key == "name")
                {
                    if (!Empty(old["auto"]) && Empty(m["auto"]))
                    {
                        old["name"] = value?.DeepClone();
                        old["auto"] = false;
                    }
                }
                else if (Empty(old[key])) old[key] = value?.DeepClone();
            }
        }
        foreach (var item in set)
        {
            if (item is not JsonObject patch || patch.Count > 30 || !Id(patch["id"].Text())) return null;
            var old = list.Find(x => x["id"].Text() == patch["id"].Text());
            if (old == null) continue;
            foreach (var (key, value) in patch) old[key] = value?.DeepClone();
            if (!Valid(old)) return null;
        }

        var removed = del.Select(n => n.Text()).ToHashSet();
        var result = new JsonArray(list.Where(m => !removed.Contains(m["id"].Text())).Take(400).ToArray<JsonNode?>());
        var go = request["go"].Text() ?? current["go"].Text();
        if (!result.Any(m => m?["id"].Text() == go)) go = "";
        var keyId = current["k"].Text();
        if (!string.IsNullOrEmpty(keyId) && go == current["go"].Text() && JsonNode.DeepEquals(current["marks"], result))
            return current;
        return new JsonObject
        {
            ["k"] = string.IsNullOrEmpty(keyId) ? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)) : keyId,
            ["v"] = Math.Max(Files.Milliseconds, (current["v"].Number() ?? 0) + 1),
            ["go"] = go, ["marks"] = result
        };
    }
}
