using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed partial class SocialRelay
{
    private readonly IPEndPoint? endpoint = Endpoint(options);
    private readonly Dictionary<string, long> seen = [];
    private string? code;
    private double expires, rrr;
    private int attempts, feeds;
    private readonly Mirror mirror = new();

    public void Map(RouteGroupBuilder api, IServiceProvider services)
    {
        var dashboard = services.GetRequiredService<Dashboard>();
        api.MapGet("/remote", () => Manage(null));
        api.Write("/remote", body =>
        {
            var result = Manage(body);
            // Snapshot reads PendingKey while holding the dashboard lock. Never notify inside gate.
            dashboard.Notify();
            return result;
        }, 1024);
        paired = endpoint != null && LoadRegistry() is { On:true, Devices.Length:>0 };
        api.MapGet("/look/in", () => PendingLook());
        api.MapGet("/desktop/look/in", () => PendingLook(true));
        api.Write("/look", body => Publish(body,false,dashboard), 4000000);
        api.Write("/desktop/look", body => Publish(body,true,dashboard), 4000000);
        mirror.Map(api, dashboard);
    }

    public object Restrict(object snapshot) => mirror.Restrict(snapshot);

    private sealed record Registry(bool On, JsonObject[] Devices);

    private Registry LoadRegistry()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllBytes(devices)) is JsonObject saved)
                return new(saved["on"]?.GetValueKind() == JsonValueKind.True,
                    (saved["devices"] as JsonArray ?? []).OfType<JsonObject>()
                    .Where(d => d["id"].Text() is { Length: > 0 } id && !id.Contains(':') &&
                        d["hash"].Text() is { Length: 64 } hash && hash.All(char.IsAsciiHexDigit))
                    .Take(8).ToArray());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new(false, []);
    }

    private void SaveRegistry(Registry registry)
    {
        foreach (var item in registry.Devices)
            if (seen.TryGetValue(item["id"]!.ToString(), out var at)) item["seen"] = at;
        Files.Replace(devices, JsonSerializer.SerializeToUtf8Bytes(registry, JsonSerializerOptions.Web));
    }

    private Device? Authenticate(string? cookie, out bool enabled)
    {
        lock (gate)
        {
            var registry = LoadRegistry();
            enabled = registry.On;
            if (!enabled || string.IsNullOrEmpty(cookie)) return null;
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(cookie));
            foreach (var d in registry.Devices)
            {
                if (!CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(d["hash"]!.ToString()))) continue;
                var id = d["id"]!.ToString();
                seen[id] = (long)Files.Now;
                return new(id, d["ctrl"]?.GetValueKind() == JsonValueKind.True, d["swap"]?.GetValueKind() == JsonValueKind.True);
            }
            return null;
        }
    }

    private IResult Manage(JsonObject? body)
    {
        lock (gate)
        {
            if (body?["claim"].Text() is { Length: > 0 } claim)
            {
                var mine = pending is { Claimed: false } key && key.Id == claim && key.Active;
                if (mine) pending!.Claimed = true;
                return Results.Ok(new { mine });
            }
            if (body?["did"].Text() is { Length: > 0 } did)
            {
                if (pending?.Id == did)
                {
                    var why = body["why"].Text() ?? "";
                    bool success = body["ok"]?.GetValueKind() == JsonValueKind.True;
                    if (success && pending.Claimed && pending.LocationStart is double at)
                        locationRequests[pending.Device] = at;
                    pending.Answer.TrySetResult(success
                        ? Results.Ok(new { ok = true, status = "OK", message = "" })
                        : Deny("KEY", why[..Math.Min(200, why.Length)]));
                    pending = null;
                }
                return Results.Ok(new { ok = true });
            }
            if (body?["rrr"]?.GetValueKind() == JsonValueKind.True)
            {
                rrr = Files.Now;
                return Results.Ok(new { ok = true });
            }

            var registry = LoadRegistry();
            var dirty = false;
            if (body?["native"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False && native != body["native"]!.GetValue<bool>())
            {
                native = !native;
                ResetLook();
            }
            if (body?["device"].Text() is string who && body["swap"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            {
                foreach (var d in registry.Devices.Where(d => d["id"].Text() == who))
                    d["swap"] = body["swap"]!.GetValue<bool>();
                dirty = true;
            }
            if (body?["device"].Text() is string target && body["ctrl"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            {
                foreach (var d in registry.Devices.Where(d => d["id"].Text() == target))
                    d["ctrl"] = body["ctrl"]!.GetValue<bool>();
                if (!body["ctrl"]!.GetValue<bool>()) CancelDeviceChanges(target);
                dirty = true;
            }
            if (body?["on"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            {
                registry = registry with { On = body["on"]!.GetValue<bool>() && endpoint != null };
                dirty = true;
            }
            var on = registry.On && endpoint != null;
            if (!on)
            {
                if (pending != null) CancelDeviceChanges(pending.Device);
                locationRequests.Clear();
                ResetLook();
            }
            if (!on || Files.Now > expires) code = null;
            if (on && body?["code"]?.GetValueKind() == JsonValueKind.True)
            {
                code = RandomNumberGenerator.GetString("ABCDEFGHJKMNPQRSTUVWXYZ23456789", 8);
                expires = Files.Now + 300;
                attempts = 0;
            }
            if (body?["remove"].Text() is string remove)
            {
                registry = registry with { Devices = registry.Devices.Where(d => d["id"].Text() != remove).ToArray() };
                seen.Remove(remove);
                CancelDeviceChanges(remove);
                answers.Remove(remove);
                taps.Remove(remove);
                requests.RemoveAll(x => x.Device == remove);
                dirty = true;
            }
            if (dirty) SaveRegistry(registry);
            paired = on && registry.Devices.Length > 0;
            if (!paired) ResetLook();
            return Results.Ok(new
            {
                on, error = "", port = endpoint?.Port ?? options.Port + 1,
                addresses = on ? new[] { endpoint!.Address.ToString() } : Array.Empty<string>(),
                code, left = code == null ? 0 : Math.Max(0, Math.Round(expires - Files.Now)),
                devices = registry.Devices.Select(d => new
                {
                    id = d["id"], name = d["name"], added = d["added"],
                    seen = seen.GetValueOrDefault(d["id"]!.ToString(), d["seen"].Number() ?? 0),
                    swap = d["swap"]?.GetValueKind() == JsonValueKind.True,
                    ctrl = d["ctrl"]?.GetValueKind() == JsonValueKind.True
                }).ToArray()
            });
        }
    }

    private static string DeviceName(string agent) =>
        agent.Contains("iPad") ? "iPad" : agent.Contains("iPhone") ? "iPhone" :
        agent.Contains("Android") ? (agent.Contains("Mobile") ? "Android phone" : "Android tablet") :
        agent.Contains("Windows") ? "Windows PC" : agent.Contains("Macintosh") ? "Mac or iPad" :
        agent.Contains("Linux") ? "Linux PC" : "Device";

    private string? Pair(HttpContext ctx, string input)
    {
        var normalized = Regex.Replace(input.ToUpperInvariant(), "[^A-Z0-9]", "");
        lock (gate)
        {
            var registry = LoadRegistry();
            if (!registry.On || code == null || Files.Now > expires)
                return "That code has run out. Press SHOW A CODE on your PC for a new one.";
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(normalized), Encoding.ASCII.GetBytes(code)))
            {
                if (++attempts >= 10) code = null;
                return "That isn't the code. Check it on your PC and try again.";
            }
            if (registry.Devices.Length >= 8) return "There are already 8 devices. Remove one in Settings on your PC first.";
            var token = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            var now = (long)Files.Now;
            var device = new JsonObject
            {
                ["id"] = RandomNumberGenerator.GetHexString(12, lowercase: true),
                ["name"] = DeviceName(ctx.Request.Headers.UserAgent.ToString()),
                ["hash"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token))),
                ["added"] = now, ["seen"] = now
            };
            SaveRegistry(new(true, [.. registry.Devices, device]));
            paired = true;
            code = null;
            ctx.Response.Cookies.Append($"spooner_device_{ctx.Connection.LocalPort}", token,
                new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromDays(365) });
            return null;
        }
    }
}
