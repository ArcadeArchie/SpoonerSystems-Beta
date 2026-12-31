using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpoonerSystems.Server;

internal sealed partial class GameFiles
{
    private static readonly StringComparer PathsComparer = StringComparer.OrdinalIgnoreCase;
    private readonly bool explicitRoot = !options.Test && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SC_GAME_ROOT"));
    private readonly Lock discovery = new();
    private double nextProcessCheck, nextStatusCheck;
    private bool running;
    private string? runningDir;
    private GameStatus? status;

    private JsonNode? ReadData(string file)
    {
        try
        {
            var path = Path.Combine(options.Data, file);
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllBytes(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // Only local, fully-qualified paths. A check query must never open a UNC share.
    private string? LocalPath(string? value)
    {
        var path = value?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (path.StartsWith(@"\\") || path.AsSpan(2).Contains(':')) return null;
            if (options.Test && !WithinTestGame(path)) return null;
            return path;
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        { return null; }
    }

    private bool WithinTestGame(string path)
    {
        if (!PathsComparer.Equals(path, options.GameRoot) &&
            !path.StartsWith(options.GameRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        // Reject junctions and symlinks before following any intermediate directory.
        var current = options.Root;
        foreach (var part in Path.GetRelativePath(current, path).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { break; }
        }
        return true;
    }

    private string? FoundRoot() => explicitRoot ? null : LocalPath((ReadData("game-found.json") as JsonObject)?["root"].Text());

    private List<string> Roots()
    {
        var roots = new List<string>();
        if (!explicitRoot && ReadData("config.json") is JsonObject config)
        {
            if (config["gameRoots"] is JsonArray values)
                foreach (var value in values)
                    if (LocalPath(value.Text()) is string path) roots.Add(path);
            if (roots.Count == 0 && LocalPath(config["gameRoot"].Text()) is string single) roots.Add(single);
        }
        if (roots.Count == 0) roots.Add(options.GameRoot);
        if (FoundRoot() is string found && Directory.Exists(found)) roots.Insert(0, found);
        return roots.Distinct(PathsComparer).ToList();
    }

    private static bool HasGame(string dir) => File.Exists(Path.Combine(dir, "Bin64", "StarCitizen.exe"));

    private bool IsBuild(string dir)
    {
        if (options.Test)
        {
            foreach (var file in new[] { "Game.log", "USER.cfg", Path.Combine("Bin64", "StarCitizen.exe"),
                         BindingsRelative, Path.Combine("user", "client", "0", "Profiles", "default", "attributes.xml") })
                if (LocalPath(Path.Combine(dir, file)) == null) return false;
        }
        return HasGame(dir) || File.Exists(Path.Combine(dir, "Game.log"));
    }

    private Dictionary<string, string> BuildsIn(string root)
    {
        var builds = new Dictionary<string, string>();
        if (LocalPath(root) is not string path || !Directory.Exists(path)) return builds;
        try
        {
            IEnumerable<string> candidates = IsBuild(path) ? [path] : Directory.GetDirectories(path).Order(StringComparer.Ordinal);
            foreach (var dir in candidates)
            {
                var name = Path.GetFileName(dir).ToUpperInvariant();
                if (name.Length != 0 && IsBuild(dir)) builds[name] = dir;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return builds;
    }

    private IEnumerable<KeyValuePair<string, string>> AllBuilds() =>
        Roots().SelectMany(root => BuildsIn(root)).DistinctBy(pair => pair.Value, PathsComparer);

    public Dictionary<string, string> Builds()
    {
        var builds = new Dictionary<string, string>();
        foreach (var (name, dir) in AllBuilds()) builds.TryAdd(name, dir);
        return builds;
    }

    private string? RunningBuild()
    {
        lock (discovery)
        {
            if (options.Test)
            {
                running = options.ReadLog;
                var live = Path.Combine(options.GameRoot, "LIVE");
                return running && IsBuild(live) ? live : null;
            }
            if (Files.Now < nextProcessCheck) return runningDir;
            nextProcessCheck = Files.Now + 5;
            runningDir = null;
            var processes = Process.GetProcessesByName("StarCitizen");
            running = processes.Length > 0;
            foreach (var process in processes)
            {
                using (process)
                {
                    try
                    {
                        if (runningDir != null || GameProcess.ExecutablePath(process) is not string exe ||
                            Path.GetDirectoryName(exe) is not string bin || !PathsComparer.Equals(Path.GetFileName(bin), "Bin64") ||
                            LocalPath(Path.GetDirectoryName(bin)) is not string dir) continue;
                        if (explicitRoot && !PathsComparer.Equals(dir, options.GameRoot) &&
                            !PathsComparer.Equals(Path.GetDirectoryName(dir), options.GameRoot)) continue;
                        if (HasGame(dir)) runningDir = dir;
                    }
                    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                }
            }
            return runningDir;
        }
    }

    public bool GameRunning()
    {
        RunningBuild();
        return running;
    }

    public IEnumerable<string> ProfileDirectories()
    {
        var active = RunningBuild();
        var dirs = Builds().Values;
        if (active != null) yield return active;
        foreach (var dir in dirs.Where(d => !PathsComparer.Equals(d, active))
                     .OrderByDescending(d => File.GetLastWriteTimeUtc(GameOptions.AttributesPath(d))))
            yield return dir;
    }

    public bool? DebugSetting() => RunningBuild() is string dir &&
        GameOptions.Read(dir) is { DebugSet: true } opts ? opts.Debug : null;

    internal void RememberRunningGame()
    {
        if (options.Test || explicitRoot || RunningBuild() is not string dir ||
            Path.GetDirectoryName(dir) is not string root || PathsComparer.Equals(root, FoundRoot())) return;
        Files.Replace(Path.Combine(options.Data, "game-found.json"),
            JsonSerializer.SerializeToUtf8Bytes(new { root, build = Path.GetFileName(dir), t = Files.Now }));
    }

    private GameStatus? RunningStatus()
    {
        lock (discovery)
        {
            if (Files.Now < nextStatusCheck) return status;
            nextStatusCheck = Files.Now + 10;
            status = RunningBuild() is string dir ? GameStatus.Read(dir, Config.Load(dir), true) : null;
            return status;
        }
    }

    public object? GameSays() => RunningStatus();

    public int? LocalTelemetryPort()
    {
        const string prefix = "127.0.0.1:";
        return RunningStatus()?.Endpoint is string endpoint && endpoint.StartsWith(prefix, StringComparison.Ordinal)
            && ushort.TryParse(endpoint.AsSpan(prefix.Length), out var port) && port > 0 ? port : null;
    }

    private string TidyRoot(string value)
    {
        if (LocalPath(value) is not string original) return value;
        var path = original;
        for (var i = 0; i < 3 && path != null; i++, path = Path.GetDirectoryName(path))
            if (BuildsIn(path).Count > 0) return path;
        return original;
    }

    private IEnumerable<string> SearchPaths()
    {
        if (options.Test || explicitRoot)
        {
            yield return options.GameRoot;
            yield break;
        }
        foreach (var drive in DriveInfo.GetDrives().OrderBy(d => d.Name))
        {
            if (drive.DriveType != DriveType.Fixed || drive.Name[0] < 'C') continue;
            foreach (var relative in new[] { @"Program Files\Roberts Space Industries\StarCitizen",
                         @"Roberts Space Industries\StarCitizen", @"RSI\StarCitizen",
                         @"Games\Roberts Space Industries\StarCitizen", @"Games\StarCitizen", "StarCitizen" })
                yield return Path.Combine(drive.Name, relative);
        }
    }

    private sealed record RootStatus(string Path, Dictionary<string, object> Builds, bool Ok);

    private RootStatus CheckRoot(string path)
    {
        var builds = new Dictionary<string, object>();
        var active = RunningBuild();
        var ok = false;
        foreach (var (name, dir) in BuildsIn(path))
        {
            var config = Config.Load(dir);
            var game = HasGame(dir);
            var log = File.Exists(Path.Combine(dir, "Game.log"));
            var telemetry = config.HasGrpc;
            var missing = config.Missing;
            if (!game)
            {
                builds[name] = new { game, log, telemetry, oldLines = telemetry, missing };
                continue;
            }
            ok = true;
            var running = PathsComparer.Equals(active, dir);
            var s = GameStatus.Read(dir, config, running);
            builds[name] = new { game, log, telemetry, oldLines = telemetry, missing, running,
                says = s.Say, s.Restart, wrong = s.Wrong.Length, s.Server, s.Version, cfg = s.Game, s.V5, s.Opts };
        }
        return new(path, builds, ok);
    }

    private object Paths(HttpRequest request)
    {
        if (request.Query["find"].Any(v => !string.IsNullOrEmpty(v)))
            return new { found = SearchPaths().Select(CheckRoot).Where(root => root.Ok).ToArray() };
        if (request.Query["check"].FirstOrDefault(v => !string.IsNullOrEmpty(v)) is string check)
            return CheckRoot(TidyRoot(check));
        return new { roots = Roots().Select(CheckRoot).ToArray(), @default = options.GameRoot, found = FoundRoot(), keybinds = lists };
    }
}

internal sealed class GameDiscoveryWorker(GameFiles files, ILogger<GameDiscoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var cleanupAt = Files.Now + 20;
        while (!token.IsCancellationRequested)
        {
            try
            {
                files.RememberRunningGame();
                if (Files.Now >= cleanupAt)
                {
                    cleanupAt = double.PositiveInfinity;
                    files.CleanOnce();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { logger.LogWarning(e, "Could not update game discovery data"); }
            await Task.Delay(TimeSpan.FromSeconds(5), token);
        }
    }
}
