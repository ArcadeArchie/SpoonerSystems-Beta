using System.Text.Json;

namespace SpoonerSystems.Server;

internal sealed class Dashboard(GameFiles files, LogData data, PcUsage pcUsage, PerformanceMonitor performance,
    NavigationFix navigation, SocialRelay social)
{
    private readonly Lock gate = new();
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long version, bpT, mksT, frames;
    public long Version { get { lock (gate) return version; } }
    internal string? Handle { get { lock (gate) return log.Handle; } }
    private int watched;
    private object? stamps, hop;
    private double lastCheck;
    private LogState log = new();
    private string status = "starting";
    private string? addr, error, build;
    private double? since;
    private readonly Dictionary<string, (double Time, object Value)> parts = [];
    private readonly List<GameEvent> events = [];
    private readonly ContractVisibility contracts = new(data);
    private bool gameRunning;
    private bool? debugInfo;
    private sealed record GameEvent(double T, object Payload);

    private void Bump()
    {
        version++;
        changed.TrySetResult();
        changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Notify()
    {
        lock (gate) Bump();
    }

    public void Saved(long? blueprints = null, long? markers = null, bool initial = false)
    {
        lock (gate)
        {
            bpT = blueprints ?? bpT;
            mksT = markers ?? mksT;
            if (!initial) Bump();
        }
    }

    public IResult RemoveContract(System.Text.Json.Nodes.JsonObject request)
    {
        lock (gate)
        {
            var result = contracts.Change(log.Contracts, request);
            Bump();
            return result;
        }
    }

    public void UpdateLog(LogState value, IEnumerable<Destruction> destroyed)
    {
        lock (gate)
        {
            log = value;
            foreach (var e in destroyed) events.Add(new(e.T, e));
            if (events.Count > 40) events.RemoveRange(0, events.Count - 40);
            Bump();
        }
    }

    public (string Status, string? Address, string? Error, string? Build) LinkStatus()
    {
        lock (gate) return (status, addr, error, build);
    }

    public void Connection(string phase, string? address = null, string? message = null)
    {
        performance.GameFps(null);
        lock (gate)
        {
            status = phase;
            addr = address;
            error = message;
            since = phase == "connected" ? Files.Now : null;
            parts.Clear();
            hop = null;
            frames = 0;
            build = null;
            Bump();
        }
    }

    public void Frame(Dictionary<string, object> values, IEnumerable<string> notifications, bool modern, object? completedHop,
        double? gameFps)
    {
        if (values.ContainsKey("game")) performance.GameFps(gameFps);
        lock (gate)
        {
            var now = Files.Now;
            foreach (var (key, value) in values) parts[key] = (now, value);
            hop = completedHop ?? hop;
            foreach (var type in notifications) events.Add(new(now, new { t = now, type }));
            if (events.Count > 40) events.RemoveRange(0, events.Count - 40);
            frames++;
            status = "live";
            if (modern) build = "5.0";
            build ??= "4.x";
            Bump();
        }
    }

    public object Snapshot()
    {
        lock (gate)
        {
            var now = Files.Now;
            if (now - lastCheck > 1)
            {
                gameRunning = files.GameRunning();
                stamps = files.Stamps(gameRunning);
                debugInfo = gameRunning ? files.DebugSetting() : null;
                lastCheck = now;
            }
            var live = parts.Where(p => now - p.Value.Time <= 2.5).ToDictionary(p => p.Key, p => p.Value.Value);
            if (live.GetValueOrDefault("actor") is ActorData { Locomotion: "on_foot" or "eva" }
                && parts.TryGetValue("vehicle", out var ship) && now - ship.Time > 0.6)
                live.Remove("vehicle");
            return new
            {
                server = new { time = now, version }, watched, memory = performance.Memory(), pc = pcUsage.Read(), debugInfo,
                gameSays = status == "live" ? null : files.GameSays(),
                telemetry = new { status, addr, since, frames, error, build },
                live = status == "live" ? live : null, events = events.Where(e => now - e.T < 30).Select(e => e.Payload).ToArray(),
                helper = contracts.Helper(log.Contracts, gameRunning),
                log.Place, shard = gameRunning ? log.Shard : null, log.Handle, log.Injuries, build = log.Build,
                locate = "button", log.AtcAt, log.Refined, ships = log.Ships.Where(x => now - x.Value.At < 3600)
                    .ToDictionary(x => x.Key, x => new object[] { x.Value.Kind, Math.Round(now - x.Value.At), x.Value.Count }),
                log.Loc, log.LocAs, hop, fix = navigation.Last,
                log.Arr, log.Nav, log.Kit, log.Loadout, log.Aboard, perf = performance.Perf(), devkey = social.PendingKey,
                paired = social.Paired, webPublisher = social.WebPublisher, lookT = social.LookVersion, lookIn = social.Incoming, bpT, mksT, keybinds = stamps
            };
        }
    }

    public async Task Stream(HttpContext context)
    {
        var response = context.Response;
        response.ContentType = "text/event-stream";
        var token = context.RequestAborted;
        var json = JsonSerializerOptions.Web;
        bool restricted = context.Request.Query["stream"] == "1";
        if (restricted) lock (gate) { watched++; Bump(); }
        try
        {
            while (!token.IsCancellationRequested)
            {
                Task next;
                object snapshot;
                lock (gate)
                {
                    next = changed.Task;
                    snapshot = Snapshot();
                }
                if (restricted) snapshot = social.Restrict(snapshot);
                await response.WriteAsync($"data: {JsonSerializer.Serialize(snapshot, json)}\n\n", token);
                await response.Body.FlushAsync(token);
                await Task.Delay(67, token);
                while (!next.IsCompleted)
                {
                    try { await next.WaitAsync(TimeSpan.FromSeconds(10), token); }
                    catch (TimeoutException) { await response.WriteAsync(": beat\n\n", token); }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (restricted) lock (gate) { watched--; Bump(); }
        }
    }
}
