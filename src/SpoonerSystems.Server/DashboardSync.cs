using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed partial class SocialRelay
{
    // One publisher owns the dashboard. Device edits stay pending until the publisher
    // returns the applied sequence number. Never put this data in the mirror feed.
    private readonly List<(long Sequence, string Device, JsonArray Changes, long Bytes)> changes = [];
    private JsonObject? look;
    private long sequence, lookVersion;
    private bool native;
    private static readonly Regex SharedKey = new(
        @"^(psa\.(layout|opts|extra|stacks)(\.[a-z]+)+|psa\.(opts|mfd\.pages|theme|themes|fonts|deck|flight\.ctrlFavs|cargo|trade|hangar|salvage|tuck)|map\.(by|near|here|scu|cash|numbers|auto|autoloc|autocam|drive|msort|pin)|spooner-(refinery|mining-(targets|now|last|rock|break)))\z", RegexOptions.NonBacktracking);

    private bool paired = false;
    public bool Paired { get { lock (gate) return paired; } }
    public bool WebPublisher { get { lock (gate) return paired && !native; } }
    public long LookVersion { get { lock (gate) return look == null ? 0 : lookVersion; } }
    public long Incoming { get { lock (gate) return changes.LastOrDefault().Sequence; } }

    private void ResetLook()
    {
        changes.Clear();
        look = null;
    }

    private IResult PendingLook(bool desktop = false)
    {
        lock (gate)
            return desktop != native ? Results.Ok(new { n = 0, q = Array.Empty<object>() }) : Results.Ok(new { n = Incoming, q = changes.Select(c => new { n = c.Sequence, ch = c.Changes }).ToArray() });
    }

    private IResult Publish(JsonObject body, bool desktop, Dashboard dashboard)
    {
        if (body["k"] is not JsonObject keys || body["cfg"] is not JsonObject cfg ||
            body["def"] is not JsonObject defaults || body["page"].Text() is not { Length: <= 32 } page ||
            keys.Any(k => !SharedKey.IsMatch(k.Key) || k.Value.Text() is not { Length: <= 400000 })) return Api.Invalid();
        lock (gate)
        {
            if (desktop != native || endpoint == null || !LoadRegistry().On) return Results.Ok(new { ok = false });
            long done = body["done"].Number() ?? 0;
            if (done > sequence || done != 0 && done < (look?["done"].Number() ?? 0)) return Api.Invalid();
            changes.RemoveAll(c => c.Sequence <= done);
            // Copy only the public dashboard document, never the PC's server configuration.
            look = new JsonObject
            {
                ["v"] = ++lookVersion,
                ["done"] = done,
                ["page"] = page,
                ["k"] = keys.DeepClone(),
                ["cfg"] = cfg.DeepClone(),
                ["def"] = defaults.DeepClone(),
                ["desktop"] = desktop ? body["desktop"]?.DeepClone() : null
            };
        }
        dashboard.Notify();
        return Results.Ok(new { ok = true });
    }

    private IResult ReadLook()
    {
        lock (gate) return Results.Ok(look ?? new JsonObject { ["v"] = 0 });
    }

    private static readonly string[] ChangeKinds = ["page", "k", "c", "pg", "board", "transfer"];

    private bool ValidChange(JsonNode? item)
    {
        if (item is not JsonObject entry || ChangeKinds.Count(entry.ContainsKey) != 1) return false;
        if (entry["page"].Text() is { Length: > 0 and <= 32 }) return true;
        if (entry["c"].Text() is string name) return look!["cfg"]!.AsObject().ContainsKey(name);
        if (entry["k"].Text() is string key)
            return SharedKey.IsMatch(key) && (!native || look!["k"]!.AsObject().ContainsKey(key));
        if (native)
            return entry["board"] is JsonObject board && board["before"] is JsonObject && board["next"] is JsonObject ||
                entry["transfer"] is JsonObject;
        return entry["pg"].Text() is { Length: > 0 and <= 32 } && entry["s"] is JsonObject values &&
            values.All(k => SharedKey.IsMatch(k.Key) && k.Value.Text() is { Length: <= 400000 });
    }

    private IResult ChangeLook(Device device, JsonObject body, long bytes, Dashboard dashboard)
    {
        if (body["swap"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            Manage(new JsonObject { ["device"] = device.Id, ["swap"] = body["swap"]!.GetValue<bool>() });
            dashboard.Notify();
            return Results.Ok(new { ok = true });
        }
        if (Ready(device) is { } denied) return Results.Ok(denied);
        long number;
        lock (gate)
        {
            // The PC may have revoked control while the request body was being read.
            if (!LoadRegistry().Devices.Any(d => d["id"].Text() == device.Id &&
                    d["ctrl"]?.GetValueKind() == JsonValueKind.True)) return Deny("NOT_ALLOWED");
            if (look == null || body["ch"] is not JsonArray { Count: > 0 and <= 100 } batch ||
                !batch.All(ValidChange)) return InvalidChange();
            if (changes.Count >= 32 || changes.Sum(c => c.Bytes) + bytes > 1048576) return Deny("TOO_QUICK");
            number = ++sequence;
            changes.Add((number, device.Id, batch, bytes));
        }
        dashboard.Notify();
        return Results.Ok(new { ok = true, n = number });
    }
}
