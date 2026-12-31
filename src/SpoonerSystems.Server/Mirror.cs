using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpoonerSystems.Server;

internal sealed class Mirror
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, Channel> channels = [];
    private readonly Dictionary<string, (double At, Dictionary<string, object> Info)> health = [];
    private JsonObject? view;
    private double published;

    private sealed class Channel
    {
        public readonly JsonObject State = new();
        public long Sequence, HtmlVersion;
        public int Watching;
        public double Updated;
        public TaskCompletionSource Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static string Name(HttpRequest req) => req.Query["ch"].FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? "edge";

    public void Map(RouteGroupBuilder api, Dashboard dashboard)
    {
        api.MapGet("/stream/health", Health);
        api.MapGet("/mirror/watching", (HttpRequest req) =>
        {
            lock (gate) return new { watching = channels.GetValueOrDefault(Name(req))?.Watching ?? 0 };
        });
        api.MapGet("/mirror/live", Stream);
        api.MapMethods("/mirror/frame", ["POST", "PUT"], (HttpRequest req, JsonObject body) => Frame(Name(req), body));
        api.Write("/mirror", body =>
        {
            lock (gate)
            {
                published = Files.Now;
                view = new JsonObject { ["t"] = published, ["page"] = body.ContainsKey("page") ? body["page"]?.DeepClone() : "dash",
                    ["drawer"] = body["drawer"]?.GetValueKind() == JsonValueKind.True };
                foreach (var k in new[] { "profile", "accent", "mfd", "layout", "settings", "social", "V" })
                    view[k] = body[k]?.DeepClone();
            }
            dashboard.Notify();
            return Results.Ok(new { ok = true });
        });
    }

    public object Restrict(object snapshot)
    {
        var state = JsonSerializer.SerializeToNode(snapshot, JsonSerializerOptions.Web)!.AsObject();
        if (state["live"]?["actor"] is JsonObject actor)
            foreach (var k in new[] { "location", "placeIds", "jurisdiction", "armistice", "contract", "uec", "name", "crimestat", "seat" })
                actor[k] = null;
        if (state["live"]?["vehicle"]?["qt"] is JsonObject qt) qt["dest"] = qt["dist"] = null;
        foreach (var k in new[] { "handle", "ships", "aboard", "shard", "nav", "arr", "hop", "fix", "loc", "locAs", "refined", "devkey" })
            state[k] = null;
        state["helper"] = new JsonObject { ["ok"] = false, ["missions"] = new JsonArray(), ["tracked"] = null,
            ["game"] = state["helper"]?["game"]?.GetValueKind() == JsonValueKind.True };
        state["stream"] = true;
        lock (gate) state["mirror"] = Files.Now - published < 3 ? view?.DeepClone() : null;
        return state;
    }

    private IResult Health(HttpContext ctx)
    {
        var data = ctx.Request.Query.Select(p => (p.Key, Value: p.Value.FirstOrDefault(x => !string.IsNullOrEmpty(x))))
            .Where(p => p.Value != null).Take(12).ToDictionary(p => p.Key, p => (object)p.Value![..Math.Min(200, p.Value!.Length)]);
        lock (gate)
        {
            var now = Files.Now;
            if (data.Count == 0) return Results.Ok(health.ToDictionary(x => x.Key,
                x => new Dictionary<string, object>(x.Value.Info) { ["ago"] = Math.Round(now - x.Value.At) }));
            foreach (var old in health.Where(e => now - e.Value.At > 3600).Select(e => e.Key).ToArray()) health.Remove(old);
            var id = ctx.Request.Query["id"].FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? "-";
            var key = $"{ctx.Connection.RemoteIpAddress} {id[..Math.Min(id.Length, 8)]}";
            data["t"] = now;
            if (health.Count < 20 || health.ContainsKey(key)) health[key] = (now, data);
            return Results.Ok(new { ok = true });
        }
    }

    private Channel Get(string name)
    {
        if (!channels.TryGetValue(name, out var channel))
        {
            foreach (var key in channels.Where(e => e.Value.Watching == 0 && Files.Now - e.Value.Updated > 3600)
                         .Select(e => e.Key).ToArray()) channels.Remove(key);
            channels[name] = channel = new();
        }
        return channel;
    }

    private IResult Frame(string name, JsonObject body)
    {
        lock (gate)
        {
            var c = Get(name);
            var watching = c.Watching;
            if (body["html"] == null && !c.State.ContainsKey("html"))
                return Results.Conflict(new { ok = false, need = "html", watching });
            foreach (var (key, value) in body)
            {
                if (key is "html" or "css" && value == null) continue;
                c.State[key] = value?.DeepClone();
            }
            if (body["html"] != null) c.HtmlVersion++;
            c.Sequence++;
            c.Updated = Files.Now;
            c.Changed.TrySetResult();
            c.Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return Results.Ok(new { ok = true, watching });
        }
    }

    private async Task Stream(HttpContext ctx)
    {
        Channel c;
        lock (gate)
        {
            c = Get(Name(ctx.Request));
            c.Watching++;
        }
        var token = ctx.RequestAborted;
        ctx.Response.ContentType = "text/event-stream";
        long seen = -1, html = -1;
        try
        {
            await ctx.Response.StartAsync(token);
            while (!token.IsCancellationRequested)
            {
                Task changed;
                JsonObject? frame = null;
                lock (gate)
                {
                    if (c.Sequence != seen && Files.Now - c.Updated < 3)
                    {
                        frame = c.State.DeepClone().AsObject();
                        if (html == c.HtmlVersion) frame["html"] = frame["css"] = null;
                        html = c.HtmlVersion;
                        seen = c.Sequence;
                    }
                    changed = c.Changed.Task;
                }
                if (frame != null)
                {
                    await ctx.Response.WriteAsync($"data: {frame.ToJsonString()}\n\n", token);
                    await Task.Delay(80, token);
                }
                try { await changed.WaitAsync(TimeSpan.FromSeconds(10), token); }
                catch (TimeoutException) { await ctx.Response.WriteAsync(": beat\n\n", token); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { lock (gate) c.Watching--; }
    }
}
