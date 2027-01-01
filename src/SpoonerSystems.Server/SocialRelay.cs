using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

// Dashboard documents and device-specific replies share the pairing and tap limits.
internal sealed partial class SocialRelay(ServerOptions options)
{
    private readonly Lock gate = new();
    private readonly string devices = Path.Combine(options.Data, "remote.json");
    private readonly List<(double At, string Device, object Request)> requests = [];
    private readonly Dictionary<string, Queue<(double At, object Reply)>> answers = [];
    private readonly Dictionary<string, Queue<double>> taps = [];
    private JsonObject? document;
    private double published, asked;
    private long revision;

    private static bool Private(IPAddress ip) => ip.Equals(IPAddress.Loopback) ||
        ip.GetAddressBytes() is [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];

    public static IPEndPoint? Endpoint(ServerOptions options)
    {
        if (options.Test)
            return int.TryParse(Environment.GetEnvironmentVariable("SPOONER_TEST_SOCIAL_PORT"), out int port) && port > 0
                ? new(IPAddress.Loopback, port) : null;
        if (!options.BrowserEnabled) return null;
        var bind = Environment.GetEnvironmentVariable("SPOONER_SOCIAL_BIND");
        if (string.IsNullOrEmpty(bind)) return null;
        if (!IPEndPoint.TryParse(bind, out var ep) || !Private(ep.Address) || ep.Port == 0 || ep.Port == options.Port)
            throw new InvalidOperationException("SPOONER_SOCIAL_BIND requires a private IPv4 address and a dedicated port.");
        return ep;
    }

    private sealed record Device(string Id, bool Controls, bool Swap = false);
    public IResult Dashboard(JsonObject? update)
    {
        lock (gate)
        {
            var now = Files.Now;
            if (update != null)
            {
                if (update["ans"] is JsonArray replies)
                {
                    foreach (var reply in replies.OfType<JsonObject>())
                    {
                        var key = reply["key"].Text()?.Split(':', 2);
                        if (key is not [var id, var number] || !answers.TryGetValue(id, out var queue)) continue;
                        queue.Enqueue((now, new { id = number, r = reply["r"]?.DeepClone(), err = reply["err"]?.DeepClone() }));
                        while (queue.Count > 12) queue.Dequeue();
                    }
                }
                update.Remove("ans");
                if (!JsonNode.DeepEquals(document, update)) { document = update; revision++; }
                published = now;
            }
            var asks = requests.Where(r => now - r.At < 15).Select(r => r.Request).ToList();
            requests.Clear();
            return Results.Ok(new { want = now - asked < 20, asks });
        }
    }

    private object Poll(string device, int have)
    {
        lock (gate)
        {
            asked = Files.Now;
            if (document == null || asked - published > 20)
            {
                answers.Remove(device);
                return new { n = 0, doc = (object?)null };
            }
            var result = new Dictionary<string, object> { ["n"] = revision };
            if (revision != have) result["doc"] = document;
            if (answers.Remove(device, out var queue))
            {
                var replies = queue.Where(a => asked - a.At < 30).Select(a => a.Reply).ToArray();
                if (replies.Length != 0) result["ans"] = replies;
            }
            return result;
        }
    }

    private static readonly HashSet<string> Commands =
    [
        "request", "accept", "decline", "invite", "remove", "setHidden", "setOrg", "setBeacons", "setServerBeacons",
        "beacon", "bkAccept", "bkDismiss", "bkCancel", "omwNow", "offerSay", "rateNow", "rateCallerNow", "setRequests",
        "setLfgNotify", "setLfgActs", "joinFriend", "startAdding", "requestCode"
    ];

    private object Enqueue(Device device, JsonObject body)
    {
        var no = new { ok = false, status = "NOT_LISTED", message = "that can only be done on your PC" };
        var id = device.Id;
        var t = body["t"].Text() ?? "lfg";
        object request;
        bool read = false;
        switch (t)
        {
            case "lfg":
                var group = body["base"].Text();
                var path = body["path"].Text();
                read = (group, path) is ("lfg", "list" or "seen") or ("org", "me" or "view" or "find" or "who" or "seen")
                    or ("friends", "card");
                if (!read && (group, path) is not (("friends", "request" or "block" or "unblock" or "report")
                    or ("lfg", "edit" or "answer" or "apply" or "close" or "create" or "friend" or "ginvite" or "gjoin"
                        or "invite" or "leave" or "remove" or "report" or "role" or "say"))) return no;
                if (body["id"].Number() is not (long number and > 0 and < 1000000000) || body["b"] is not (null or JsonObject)) return no;
                request = new { t, key = $"{id}:{number}", path, b = body["b"] ?? new JsonObject(), @base = group };
                break;
            case "cmd" when body["cmd"].Text() is string cmd && Commands.Contains(cmd) && body["a"] is JsonArray { Count: <= 8 } args:
                request = new { t, key = id + ":c", cmd, a = args };
                break;
            case "pact" when body["kind"].Text() is "start" or "leave" or "help" or "promote" or "kick" && body["a"] is null or JsonObject:
                request = new { t, key = id + ":p", kind = body["kind"], a = body["a"] ?? new JsonObject() };
                break;
            case "join" when body["code"].Text() is string code && Regex.IsMatch(code, @"^[A-Za-z0-9]{3}-?[A-Za-z0-9]{3}\z"):
                request = new { t, key = id + ":j", code };
                break;
            default: return no;
        }
        lock (gate)
        {
            var now = Files.Now;
            var busy = new { ok = false, status = "TOO_QUICK", message = "too quick - one at a time" };
            if (!read && Ready(device) is { } denied) return denied;
            requests.RemoveAll(r => now - r.At >= 15);
            if (requests.Count(r => r.Device == id) >= 12) return busy;
            requests.Add((now, id, request));
            answers.TryAdd(id, new());
            asked = now;
            return new { ok = true };
        }
    }
}

