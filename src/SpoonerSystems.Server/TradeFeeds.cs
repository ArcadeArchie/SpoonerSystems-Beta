using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed class TradeFeeds(ServerOptions options, ILogger<TradeFeeds> logger) : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8_000_000
    };
    private readonly string url = (Environment.GetEnvironmentVariable("SPOONER_UEX") ?? "https://api.uexcorp.space/2.0").TrimEnd('/');
    private readonly string cache = Path.Combine(options.Data, "cargo.json");
    private readonly SemaphoreSlim marketLock = new(1), cargoLock = new(1);
    private JsonObject market = new();

    private async Task<IEnumerable<JsonObject>> Feed(string name, CancellationToken token)
    {
        byte[] raw;
        if (options.Test)
            raw = await File.ReadAllBytesAsync(Path.Combine(options.Root, "uex", name + ".json"), token);
        else
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{url}/{name}");
            request.Headers.Add("User-Agent", "Mozilla/5.0 (companion app)");
            request.Headers.Add("Accept", "application/json");
            using var response = await http.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            raw = await response.Content.ReadAsByteArrayAsync(token);
        }
        if (JsonNode.Parse(raw) is not JsonObject data || data["data"] is not JsonArray rows)
            throw new InvalidDataException("Missing feed data");
        return rows.OfType<JsonObject>();
    }

    private static double Value(JsonNode? n) => double.TryParse(n?.ToString(), NumberStyles.Float,
        CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;
    private static bool Flag(JsonNode? n) => n?.ToString() == "true" || Value(n) != 0;
    private static string Text(JsonNode? node, int limit)
    {
        var s = node?.ToString() ?? "";
        if (s.Length <= limit) return s;
        return s[..(char.IsHighSurrogate(s[limit - 1]) ? limit - 1 : limit)];
    }

    private static bool Unavailable(Exception ex) => ex is IOException or InvalidDataException or HttpRequestException
        or JsonException or UnauthorizedAccessException or TaskCanceledException or UriFormatException or InvalidOperationException;

    public async Task<JsonObject> Get(bool listings, CancellationToken token)
    {
        var gate = listings ? marketLock : cargoLock;
        await gate.WaitAsync(token);
        var previous = listings ? market : new JsonObject();
        try
        {
            if (!listings && File.Exists(cache))
                previous = JsonNode.Parse(await File.ReadAllBytesAsync(cache, token)) as JsonObject ?? new();
            var now = Files.Now;
            bool version = listings || previous["v"].Number() == 2;
            if (version && previous["rows"] is JsonArray { Count: > 0 } &&
                now - Value(previous["at"]) < (listings ? 600 : 1800)) return previous;
            bool refresh = !version || now - Value(previous["listAt"]) > 86400;
            var next = (JsonObject)previous.DeepClone();
            if (listings) await Market(next, now, refresh, token);
            else await Cargo(next, now, refresh, token);
            next.Remove("error");
            next["at"] = now;
            if (listings) market = next;
            else Files.Replace(cache, JsonSerializer.SerializeToUtf8Bytes(next));
            return next;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && Unavailable(ex))
        {
            logger.LogDebug("Trade data unavailable ({Reason})", ex.GetType().Name);
            var fallback = (JsonObject)previous.DeepClone();
            if (listings) fallback["rows"] ??= new JsonArray();
            fallback["error"] = "couldn't reach uexcorp.space";
            return fallback;
        }
        finally { gate.Release(); }
    }

    public async Task<JsonObject> Shops(CancellationToken token)
    {
        var path = Path.Combine(options.Data, "shops.json");
        await cargoLock.WaitAsync(token);
        var previous = new JsonObject();
        try
        {
            try
            {
                if (File.Exists(path))
                    previous = JsonNode.Parse(await File.ReadAllBytesAsync(path, token)) as JsonObject ?? new();
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            if (previous["places"] is JsonArray { Count: > 0 } && Files.Now - Value(previous["at"]) < 86400)
                return previous;

            var groups = new Dictionary<(string First, string Second, string Third, string System), SortedSet<string>>();
            foreach (var t in await Feed("terminals", token))
            {
                if (!Flag(t["is_available_live"]) || t["type"].Text() is not ("item" or "vehicle_rent" or "vehicle_buy" or "refinery"))
                    continue;
                var name = Regex.Split(t["name"]?.ToString() ?? "", @"\s*-\s")[0].Trim();
                if (name is "" or "Shop Terminal" or "Shop") continue;
                var at = new[] { "outpost_name", "space_station_name", "city_name" }
                    .Select(k => Text(t[k], 80)).Where(v => v.Length > 0).ToArray();
                if (at.Length == 0) continue;
                var key = (at[0], at.ElementAtOrDefault(1) ?? "", at.ElementAtOrDefault(2) ?? "", Text(t["star_system_name"], 20));
                if (!groups.TryGetValue(key, out var names)) groups[key] = names = new(StringComparer.Ordinal);
                names.Add(Text(name, 60));
            }
            if (groups.Count == 0) throw new InvalidDataException("No shops");
            var places = groups.OrderBy(g => g.Key.First, StringComparer.Ordinal)
                .ThenBy(g => g.Key.Second, StringComparer.Ordinal).ThenBy(g => g.Key.Third, StringComparer.Ordinal)
                .ThenBy(g => g.Key.System, StringComparer.Ordinal)
                .Select(g => new object[] { new[] { g.Key.First, g.Key.Second, g.Key.Third }.Where(s => s != ""), g.Key.System, g.Value });
            var next = new JsonObject { ["at"] = Files.Now, ["places"] = JsonSerializer.SerializeToNode(places) };
            Files.Replace(path, JsonSerializer.SerializeToUtf8Bytes(next));
            return next;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && Unavailable(ex))
        {
            previous["error"] = "couldn't reach uexcorp.space";
            return previous;
        }
        finally { cargoLock.Release(); }
    }

    private async Task Market(JsonObject data, double now, bool refresh, CancellationToken token)
    {
        if (refresh || data["cats"] == null)
        {
            var categories = new JsonObject();
            foreach (var c in await Feed("categories", token))
                categories[Text(c["id"], 30)] = new JsonArray(Text(c["section"], 40), Text(c["name"], 40));
            var systems = new JsonObject();
            foreach (var s in await Feed("star_systems", token))
                systems[Text(s["id"], 30)] = Text(s["name"], 24);
            data["cats"] = categories;
            data["systems"] = systems;
            data["listAt"] = now;
        }
        var rows = new JsonArray();
        foreach (var item in (await Feed("marketplace_listings", token)).Take(600))
        {
            if (!long.TryParse(item["id"]?.ToString(), out var id)) continue;
            var slug = item["slug"].Text() ?? "";
            var pictures = (item["photos"].Text() ?? "").Split(',', StringSplitOptions.TrimEntries)
                .Where(s => s.StartsWith("https://cdn.uexcorp.space/", StringComparison.Ordinal) && s.Length < 300 &&
                    !Regex.IsMatch(s, @"[\s""'<>\\]")).Take(4);
            var user = Text(item["user_name"], 40);
            rows.Add(new
            {
                id, op = Text(item["operation"], 8), type = Text(item["type"], 10), t = Text(item["title"], 120),
                d = Text(item["description"], 800), price = Value(item["price"]), unit = Text(item["unit"], 12),
                loc = Text(item["location"], 90), sys = item["id_star_system"]?.ToString() ?? "0",
                cat = item["id_category"]?.ToString() ?? "0", q = (int)Value(item["quality"]), stock = (int)Value(item["in_stock"]),
                @out = Flag(item["is_sold_out"]) ? 1 : 0, who = user == "" ? Text(item["user_username"], 40) : user,
                added = (long)Value(item["date_added"]), ends = (long)Value(item["date_expiration"]), pics = pictures,
                slug = Regex.IsMatch(slug, @"^[A-Za-z0-9-]{1,160}\z") ? slug : ""
            });
        }
        data["rows"] = rows;
    }

    private async Task Cargo(JsonObject data, double now, bool refresh, CancellationToken token)
    {
        if (refresh || data["shops"] is not JsonArray { Count: > 0 })
        {
            var goods = await Feed("commodities", token);
            data["goods"] = JsonSerializer.SerializeToNode(goods.Select(g => new
                { id = g["id"], n = Text(g["name"], 60), ill = Flag(g["is_illegal"]) ? 1 : 0 }));
            var terminals = await Feed("terminals", token);
            data["shops"] = JsonSerializer.SerializeToNode(terminals
                .Where(t => t["type"].Text() is "commodity" or "commodity_raw" && Flag(t["is_available_live"]))
                .Select(t => new { id = t["id"], n = Text(t["name"], 90), sys = Text(t["star_system_name"], 20),
                    own = Flag(t["is_player_owned"]) ? 1 : 0,
                    at = new[] { "outpost_name", "space_station_name", "city_name" }.Select(k => Text(t[k], 80)).Where(v => v != "") }));
            var ships = await Feed("vehicles", token);
            data["ships"] = JsonSerializer.SerializeToNode(ships.Where(v => Flag(v["scu"]) && !Flag(v["is_concept"]))
                .Select(v => new object?[] { Text(v["name"], 60), v["scu"] }));
            data["listAt"] = now;
        }
        var known = data["shops"]!.AsArray().OfType<JsonObject>().Select(s => s["id"]?.ToString()).OfType<string>().ToHashSet();
        var rows = new JsonArray();
        void Append(IEnumerable<JsonObject> prices, bool raw)
        {
            foreach (var p in prices)
            {
                if (p["id_terminal"]?.ToString() is not string shop || !known.Contains(shop)) continue;
                var sell = Value(p["price_sell"]);
                if (raw && sell <= 0) continue;
                var stock = Value(p["scu_sell"]);
                rows.Add(new JsonArray(p["id_commodity"]?.DeepClone(), p["id_terminal"]?.DeepClone(),
                    raw ? 0 : Value(p["price_buy"]), sell, raw ? 0 : Value(p["scu_buy"]),
                    raw ? 0 : stock == 0 ? Value(p["scu_sell_avg"]) : stock, Value(p["date_modified"])));
            }
        }
        Append(await Feed("commodities_prices_all", token), false);
        try { Append(await Feed("commodities_raw_prices_all", token), true); }
        catch (Exception e) when (!token.IsCancellationRequested && Unavailable(e))
        {
            logger.LogDebug("Raw ore prices unavailable");
        }
        data["rows"] = rows;
        data["v"] = 2;
    }

    public void Dispose()
    {
        http.Dispose();
        marketLock.Dispose();
        cargoLock.Dispose();
    }
}

internal sealed class TradeRefresh(ServerOptions options, TradeFeeds feeds) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (options.Test) return;
        await Task.Delay(TimeSpan.FromSeconds(90), token);
        while (!token.IsCancellationRequested)
        {
            bool Stale(string name)
            {
                var path = Path.Combine(options.Data, name);
                return File.Exists(path) && Files.Now - Files.Timestamp(path) > 86400;
            }
            if (Stale("cargo.json")) await feeds.Get(false, token);
            if (Stale("shops.json")) await feeds.Shops(token);
            await Task.Delay(TimeSpan.FromMinutes(30), token);
        }
    }
}

