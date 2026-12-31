using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed record Destruction(double T, string Type, string Name, string Cls, string Reason, int To);
internal sealed record Sighting(string Kind, double At, int Count);
internal sealed record Order(long T, string At, int N);
internal sealed record Boarding(string Ship, string Owner, string? Cls);

internal sealed record LogState
{
    public string Build { get; set; } = "live";
    public string? Handle { get; set; }
    public string? Shard { get; set; }
    public Dictionary<string, int> Injuries { get; set; } = [];
    public Dictionary<string, Sighting> Ships { get; set; } = [];
    public List<Order> Refined { get; set; } = [];
    public long AtcAt { get; set; }
    public Boarding? Aboard { get; set; }
    public long? Loc { get; set; }
    public string? LocAs { get; set; }
    public object? Nav { get; set; }
    public object? Arr { get; set; }
    public object? Place { get; set; }
    public object? Loadout { get; set; }
    public object? Kit { get; set; }
    public MissionList Contracts { get; set; } = MissionList.Empty;
}

internal sealed class GameLogReader(GameFiles files, Dashboard dashboard, LogCatalog catalog,
    ServerOptions options, LogData data, ILogger<GameLogReader> logger) : BackgroundService
{
    private FileCursor? cursor;
    private LogSession? session;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var log = files.Builds().Values.Select(d => new FileInfo(Path.Combine(d, "Game.log")))
                    .Where(f => f.Exists).MaxBy(f => f.LastWriteTimeUtc);
                if (log != null) Read(log, token);
                else if (session != null)
                {
                    session = null;
                    cursor = null;
                    dashboard.UpdateLog(new(), []);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Unable to read game log");
            }
            await Task.Delay(250, token);
        }
    }

    private void Read(FileInfo log, CancellationToken token)
    {
        var reset = cursor == null || cursor.Replaced(log);
        if (reset)
        {
            session = new(log.Directory!, catalog, options, data);
            cursor = new(log);
        }
        var active = session!;
        var changed = reset;
        cursor!.Read(log, line => changed |= active.Parse(line), token);
        if (!changed) return;
        dashboard.UpdateLog(active.Publish(cursor.Stamp), active.Events);
        active.Events.Clear();
    }
}

// One cursor per file. Keep unfinished UTF-8 bytes between polls, including split multibyte characters.
internal sealed class FileCursor(FileInfo file)
{
    private readonly string path = file.FullName;
    private readonly DateTime created = file.CreationTimeUtc;
    private readonly MemoryStream pending = new();
    private DateTime modified;
    private bool first = true;
    private long position;
    private bool skip;
    public string Stamp { get; private set; } = "";

    public bool Replaced(FileInfo info)
    {
        if (path != info.FullName || created != info.CreationTimeUtc || info.Length < position) return true;
        if (Stamp == "" || info.Length == position && info.LastWriteTimeUtc == modified) return false;
        using var stream = Open();
        Span<byte> head = stackalloc byte[64];
        var n = stream.Read(head);
        return !Encoding.UTF8.GetString(head[..n]).StartsWith("<" + Stamp, StringComparison.Ordinal);
    }

    private FileStream Open() => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public void Read(FileInfo info, Action<string> parse, CancellationToken token)
    {
        if (info.Length == position) return;
        using var stream = Open();
        stream.Position = position;
        var buffer = new byte[65536];
        while (!token.IsCancellationRequested && stream.Read(buffer) is > 0 and var count)
        {
            var bytes = buffer.AsSpan(0, count);
            while (!bytes.IsEmpty)
            {
                var end = bytes.IndexOf((byte)'\n');
                var slice = end < 0 ? bytes : bytes[..end];
                if (pending.Length + slice.Length > 1024 * 1024) skip = true;
                if (!skip) pending.Write(slice);
                if (end < 0) break;
                if (!skip)
                {
                    var line = Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length).TrimEnd('\r');
                    if (first)
                        Stamp = Regex.Match(line, @"^<(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?)Z?>").Groups[1].Value;
                    parse(line);
                }
                first = false;
                skip = false;
                pending.SetLength(0);
                bytes = bytes[(end + 1)..];
            }
            position = stream.Position;
        }
        modified = info.LastWriteTimeUtc;
    }
}

internal sealed class LogSession(DirectoryInfo build, LogCatalog catalog, ServerOptions options, LogData data)
{
    private readonly MissionTracker tracker = new(catalog, data);
    private readonly LogNavigation navigation = new(catalog, data);
    private readonly PlayerGear equipment = new(catalog, options);
    private readonly LogLanguage language = new(build.FullName, catalog);
    private readonly LogState state = new() { Build = build.Name.ToLowerInvariant() is "ptu" or "eptu" or "tech-preview" or "techpreview" ? "ptu" : "live" };
    public List<Destruction> Events { get; } = [];
    private static readonly string[] Excluded = ["ATC","Dashboard","SCItem","Seat","Tube","Manager","Door","Elevator","Panel","Turret","Weapon","Light","Console"];
    private static readonly Regex Ship = new(@"\b((?:AEGS|ANVL|ARGO|BANU|CNOU|CRUS|DRAK|ESPR|GAMA|GLSN|GRIN|KRIG|MISC|MRAI|ORIG|RSI|TMBL|VNCL|XIAN|XNAA)_[A-Za-z0-9_]+?)_(\d{9,13})\b");

    public LogState Publish(string stamp)
    {
        navigation.Publish(state);
        equipment.Publish(state);
        state.Contracts = tracker.Snapshot(stamp);
        // Only immutable values and detached collections may be shared with HTTP readers.
        return state with { Injuries = new(state.Injuries), Ships = new(state.Ships), Refined = [.. state.Refined] };
    }

    public bool Parse(string line)
    {
        bool changed = false;
        if (line.Contains("Handle[") || line.Contains("nickname=\""))
        {
            var handle = Regex.Match(line, """(?:Handle\[|nickname=")([A-Za-z0-9_-]{2,32})[\]"]""");
            if (handle.Success) { state.Handle = handle.Groups[1].Value; changed = true; }
        }
        if (line.Contains("Shard Id") || line.Contains("<Join PU>"))
        {
            var shard = Regex.Match(line, @"(?:New Shard Id: |<Join PU> .*?shard\[)([a-z]{2,6}_[A-Za-z0-9]+_\d+_\d+)");
            if (shard.Success) { state.Shard = shard.Groups[1].Value; changed = true; }
        }
        long time = 0;
        if (line.Length >= 20 && line[0] == '<' && DateTimeOffset.TryParseExact(line.AsSpan(1,19),
            "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var stamp))
            time = stamp.ToUnixTimeSeconds();
        if (line.Contains("Added notification \"")) line = language.Translate(line);
        changed |= tracker.Parse(line, time);
        changed |= navigation.Parse(line, time, state);
        changed |= equipment.Parse(line, state);
        changed |= Ships(line, time);

        if (time > state.AtcAt && line.Contains("DoEstablishCommunicationCommon") && line.Contains("partner ATC_DataManager_"))
        {
            state.AtcAt = time;
            changed = true;
        }
        if (time > 0 && line.Contains("Refinery Work Order"))
        {
            var result = Regex.Match(line, "Added notification \"(?:(?:A|(\\d+)) )?Refinery Work Orders? ha(?:s|ve) been Completed at ([^:\"]{2,80}?)\\s*:");
            if (result.Success)
            {
                var at = result.Groups[2].Value.Trim();
                var n = int.TryParse(result.Groups[1].Value, out var count) ? count : 1;
                if (!state.Refined.Any(o => o.At == at && o.N == n && Math.Abs(time - o.T) < 20))
                {
                    state.Refined.Add(new(time, at, n));
                    state.Refined = state.Refined.OrderBy(o => o.T).TakeLast(20).ToList();
                    changed = true;
                }
            }
        }
        return changed;
    }

    private bool Ships(string line, long time)
    {
        bool changed = false;
        if (line.Contains("_9") || line.Contains("_1"))
        {
            foreach (Match m in Ship.Matches(line))
            {
                string kind = m.Groups[1].Value, id = m.Groups[2].Value;
                if (Excluded.Any(kind.Contains)) continue;
                var at = time == 0 ? Files.Now : time;
                if (state.Ships.TryGetValue(id, out var old))
                    state.Ships[id] = new(old.Kind, Math.Max(old.At, at), old.Count + 1);
                else if (state.Ships.Count < 3000) state.Ships[id] = new(kind, at, 1);
                changed |= Files.Now - at < 3600;
            }
        }
        if (line.Contains("<Vehicle Destroyed>") && Files.Now - time < 20)
        {
            var m = Regex.Match(line, @"<Vehicle Destroyed> Vehicle '([^']+)' \[\d+\] class '([^']+)'.*?destroyed: reason \[([^\]]*)\] level \[\d+\] -> \[(\d+)\]");
            if (m.Success && int.TryParse(m.Groups[4].Value, out var to))
            {
                Events.Add(new(Files.Now, "vehicle_destroyed", m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, to));
                changed = true;
            }
        }
        if (!line.Contains(" channel '")) return changed;
        var board = Regex.Match(line, """Added notification "You have (joined|left)(?: the)? channel '(.+) : ([A-Za-z0-9_-]{2,32})'\.""");
        if (!board.Success) return changed;
        string ship = board.Groups[2].Value.Trim(), owner = board.Groups[3].Value;
        if (board.Groups[1].Value == "joined")
            state.Aboard = new(ship, owner, language.ShipClass(ship));
        else if (state.Aboard?.Ship == ship && state.Aboard.Owner == owner) state.Aboard = null;
        return true;
    }
}
