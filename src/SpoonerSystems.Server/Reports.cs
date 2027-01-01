using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed class Reports(ServerOptions options, Dashboard state, GameFiles game, PerformanceMonitor performance,
    Saves saves, LogCatalog catalog, MaintenanceHttp http, ILogger<Reports> logger)
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, double> recent = [];
    private readonly string crashes = Path.Combine(options.Test ? options.Root :
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Star Citizen", "Crashes");
    private static readonly string[] Writes = ["POST", "PUT"];
    private string Data(string name) => Path.Combine(options.Data, name);
    private string Version => options.Release ?? "dev";

    internal void Map(RouteGroupBuilder api, IHostApplicationLifetime lifetime)
    {
        if (!options.Test)
        {
            AppDomain.CurrentDomain.UnhandledException += Record;
            lifetime.ApplicationStopped.Register(() => AppDomain.CurrentDomain.UnhandledException -= Record);
        }
        api.Write("/clientlog", ClientLog, 16384);
        api.Write("/guncheck", GunCheck, 262144);
        api.MapGet("/report/pending", () => new { pending = Pending() });
        api.MapGet("/report/gamecrash", () => new { crash = GameCrashInfo() });
        api.MapMethods("/report/dismiss", Writes, () => { Mark("dismissed", Files.Now); return new { ok = true }; });
        api.MapMethods("/report", Writes, (HttpRequest request) => Export(request.Query["quiet"] == "1"));
        api.WriteAsync("/report/send", (data, token) => Send(data, false, token), 6_500_000);
        api.WriteAsync("/report/sendgame", (data, token) => Send(data, true, token), 6_500_000);
    }

    private void Record(object sender, UnhandledExceptionEventArgs args)
    {
        try
        {
            File.WriteAllText(Data($"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt"),
                $"Spooner Systems {Version} - Game running: {game.GameRunning()} - {args.ExceptionObject}");
        }
        catch (Exception) { /* The process is terminating. */ }
    }

    private static string Clip(string text, int limit) => text[..Math.Min(text.Length, limit)];
    private static string End(string text, int limit) => text[Math.Max(0, text.Length - limit)..];

    private IResult ClientLog(JsonObject data)
    {
        string Field(string key) => (data[key]?.ToString() ?? "").ReplaceLineEndings(" ");
        var msg = Clip(Field("msg"), 500);
        var src = End(Field("src"), 80);
        var line = Clip(Field("line"), 12);
        var key = $"{msg}|{src}|{line}";
        lock (gate)
        {
            var now = Files.Now;
            if (msg.Length > 0 && now - recent.GetValueOrDefault(key) >= 60)
            {
                if (recent.Count >= 500) recent.Remove(recent.MinBy(kv => kv.Value).Key);
                recent[key] = now;
                var stack = Clip(data["stack"].Text() ?? "", 3000).ReplaceLineEndings("\n    ");
                var entry = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}  ({src}:{line}:{Field("col")}, " +
                    $"{Clip(Field("page"), 40)}, {Field("w")}x{Field("h")})\n";
                File.AppendAllText(Data("page-errors.log"), entry + (stack == "" ? "" : $"    {stack}\n"));
            }
        }
        return Results.Ok(new { ok = true });
    }

    private IResult GunCheck(JsonObject data)
    {
        lock (gate)
        {
            foreach (var (key, file) in new[] { ("marks", "gun_check.json"), ("holds", "gun_holds.json") })
                if (data[key] is JsonObject doc)
                    Files.Replace(Data(file), JsonSerializer.SerializeToUtf8Bytes(doc, new JsonSerializerOptions { WriteIndented = true }));
        }
        return Results.Ok(new { ok = true });
    }

    private static bool Regular(string path) => File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    private static string Read(string path, int bytes, bool tail = false)
    {
        if (!Regular(path)) return "";
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[Math.Min(bytes, stream.Length)];
        if (tail) stream.Seek(-buffer.Length, SeekOrigin.End);
        var count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buffer, 0, count).TrimStart('\uFEFF');
    }

    private static readonly Regex Sensitive = new(@"account[ _-]?id|token|password|passphrase|e-?mail|authorization|api[ _-]?key|secret",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private static string Clean(string text)
    {
        text = string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Where(l => !Sensitive.IsMatch(l)));
        text = Regex.Replace(text, @"(?i)([a-z]:[\\/]+Users[\\/]+)[^\\/\s""']+", "$1(you)");
        if (Environment.UserName is { Length: >= 3 } user)
            text = Regex.Replace(text, @"\b" + Regex.Escape(user) + @"\b", "(you)", RegexOptions.IgnoreCase);
        return Regex.Replace(text, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", m => m.Value == "127.0.0.1" ? m.Value : "(ip)");
    }

    private IEnumerable<string> CrashFiles() => Directory.EnumerateFiles(options.Data, "crash-*.txt")
        .Where(Regular).OrderByDescending(File.GetLastWriteTimeUtc);
    private double Seen(string key) => saves.Read("crash-sent")?[key] is JsonValue v && v.TryGetValue<double>(out var t) ? t : 0;
    private void Mark(string key, double time)
    {
        lock (gate)
        {
            var seen = saves.Read("crash-sent") ?? new JsonObject();
            seen[key] = time;
            Files.Replace(Data("crash-sent.json"), JsonSerializer.SerializeToUtf8Bytes(seen));
        }
    }

    private sealed record Notice(string When, string Summary);
    private Notice? Pending()
    {
        var path = CrashFiles().FirstOrDefault();
        if (path == null || Files.Timestamp(path) <= Math.Max(Seen("sent"), Seen("dismissed"))) return null;
        return new(File.GetLastWriteTime(path).ToString("HH:mm"), Clean(Read(path, 4096).ReplaceLineEndings("\n").Split('\n')[0].Trim()));
    }

    private sealed record GameCrash(double T, string When, string Version, string Owner, string Build, bool Gpu, bool Sent);
    private GameCrash? GameCrashInfo()
    {
        var path = Path.Combine(crashes, "build.info");
        if (!Regular(path)) return null;
        var info = Read(path, 20000);
        string Field(string name) => Regex.Match(info, "(?m)^" + name + @":[ \t]*(.*)$").Groups[1].Value.Trim();
        var t = Files.Timestamp(path);
        return new(t, File.GetLastWriteTime(path).ToString("dd MMM HH:mm", CultureInfo.InvariantCulture),
            Field("Version"), Field("Initial Crash Owner"), Regex.Match(info, "<environment>(.*?)</>").Groups[1].Value,
            Regular(Path.Combine(crashes, "gpu_error.log")), Seen("game") >= t);
    }

    private string About => $"Spooner Systems {Version}\nmade {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{Environment.OSVersion}\n.NET {Environment.Version}";
    private string GameSettings(bool detailed)
    {
        var result = new StringBuilder();
        foreach (var (name, dir) in game.Builds())
        {
            var cfg = Path.Combine(dir, "USER.cfg");
            var enabled = Regex.IsMatch(Read(cfg, 256000), @"(?im)^\s*(server\.game\.telemetry\.enabled|grpc\.client\.server\.enabled)\s*=\s*1\b");
            result.AppendLine($"{name}: " + (!File.Exists(cfg) ? "no USER.cfg" : enabled ? "on" : "off"));
            if (!detailed) continue;
            var status = GameStatus.Read(dir, GameFiles.Config.Load(dir), false);
            result.AppendLine($"  build {status.Version}, telemetry server {status.Server ?? "not mentioned"}, configured {status.Cfg}, read {status.ReadLines}");
            if (status.Opts is { } opts)
                result.AppendLine($"  telemetry {opts.On}, actions {opts.Actions}, debug info {opts.Debug}, credentials saved {opts.Pass}");
        }
        return result.ToString();
    }

    private string Language()
    {
        var result = new StringBuilder();
        foreach (var (name, dir) in game.Builds())
        {
            var cfg = Read(Path.Combine(dir, "USER.cfg"), 256000);
            var lang = Regex.Match(cfg, @"(?im)^\s*g_language\s*=\s*[""']?([\w()\- ]{1,40})").Groups[1].Value.Trim();
            result.AppendLine($"{name}: game language: {(lang.Length == 0 ? "not set (English)" : lang)}");
            try
            {
                foreach (var pack in LogCatalog.Packs(dir))
                {
                    var contracts = pack.Keys.Count(k => catalog.Lookup("CONTRACT_LINES", k) != null);
                    var other = pack.Keys.Count(k => catalog.Lookup("GAME_LINES", k) != null);
                    result.AppendLine($"  language pack: {pack.Count} lines, {contracts} known contract lines, {other} other known lines");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.AppendLine("  could not read language pack");
            }
        }
        return result.ToString();
    }

    private void AddLauncherLog(Dictionary<string, string> files, double time)
    {
        var root = Path.Combine(options.Test ? options.Root :
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EasyAntiCheat");
        if (!Directory.Exists(root)) return;
        var search = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2,
            IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var logs = Directory.EnumerateFiles(root, "anticheatlauncher*.log", search)
            .Where(path => Path.GetRelativePath(root, path).Count(c => c == Path.DirectorySeparatorChar) == 2)
            .Select(path => (path, t: Files.Timestamp(path)))
            .Select(p => (p.path, p.t, near: p.t >= time - 60 && p.t <= time + 900))
            .OrderByDescending(p => p.near).ThenBy(p => p.near ? p.t : -p.t);
        foreach (var entry in logs)
        {
            if (!Read(entry.path, 3000).Contains("StarCitizen", StringComparison.Ordinal)) continue;
            var label = Path.GetFileName(entry.path) + (entry.near ? "" : " (newest session, not the crash)");
            files["EasyAntiCheat " + label] = string.Join('\n',
                Read(entry.path, 16000, true).ReplaceLineEndings("\n").Split('\n').TakeLast(40));
            break;
        }
    }

    private IResult Export(bool quiet)
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var name = $"SpoonerSystems-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
            var path = Path.Combine(options.Test || !Directory.Exists(desktop) ? options.Data : desktop, name);
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            {
                void Add(string key, string value)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(key).Open());
                    writer.Write(value);
                }
                foreach (var file in Directory.EnumerateFiles(options.Data).Where(Regular))
                {
                    var key = Path.GetFileName(file);
                    if (key is "window.json" or "config.json" || key.EndsWith(".log") ||
                        key.StartsWith("crash-") && key.EndsWith(".txt"))
                        Add(key, Read(file, 3_000_000, true));
                }
                Add("about.txt", About);
                Add("language.txt", Language());
            }
            Files.Replace(path, buffer.ToArray());
            if (!quiet && !options.Test && OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
            return Results.Ok(new { ok = true, name, path });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return Results.Ok(new { ok = false, error = ex.Message });
        }
    }

    private Dictionary<string, string> Collect(GameCrash? crash, bool includeHardware)
    {
        Dictionary<string, string> files = new() { ["about.txt"] = About, ["memory.txt"] = JsonSerializer.Serialize(performance.Memory()) };
        if (includeHardware && !options.Test && OperatingSystem.IsWindows())
        {
            var times = crash == null ? CrashFiles().Select(File.GetLastWriteTimeUtc) :
                new[] { DateTime.UnixEpoch.AddSeconds(crash.T) };
            files["hardware.txt"] = CrashDiagnostics.Collect(times);
        }
        var settings = GameSettings(crash == null);
        if (crash == null)
        {
            files["language.txt"] = Language();
            files["game.txt"] = settings;
            void Tail(string file, int lines)
            {
                if (Regular(file)) files[Path.GetFileName(file)] = string.Join('\n',
                    Read(file, 64000, true).ReplaceLineEndings("\n").Split('\n').TakeLast(lines));
            }
            foreach (var file in CrashFiles().Take(2)) Tail(file, 400);
            Tail(Data("app.log"), 250);
            Tail(Data("server.log"), 250);
            Tail(Data("page-errors.log"), 150);
            Tail(Data("window.json"), 50);
        }
        else
        {
            files["about.txt"] += $"\nStar Citizen crashed {crash.When} ({crash.Build} {crash.Version}), crash owner: {crash.Owner}\n{settings}";
            files["build.info"] = Read(Path.Combine(crashes, "build.info"), 6000);
            AddLauncherLog(files, crash.T);
            if (crash.Gpu) files["gpu_error.log (start)"] = Read(Path.Combine(crashes, "gpu_error.log"), 12000);
            var lines = Read(Path.Combine(crashes, "game.log"), 1_000_000, true).ReplaceLineEndings("\n").Split('\n').TakeLast(4000).ToArray();
            var matches = lines.Where(l => Regex.IsMatch(l, @"(?i)crash|fatal|EasyAntiCheat|\bEAC\b|disconnect|kicked|device lost|out of (video|system) memory"));
            files["game.log (crash and EAC lines)"] = string.Join('\n', matches.TakeLast(60).Select(s => Clip(s, 300)));
            files["game.log (end)"] = End(string.Join('\n', lines.TakeLast(150)), 24000);
        }
        return files.ToDictionary(p => p.Key, p => Clean(p.Value));
    }

    private static bool Picture(string? value, int limit) => value != null && value.Length <= limit &&
        value.StartsWith("/9j/", StringComparison.Ordinal) && Regex.IsMatch(value, @"\A[A-Za-z0-9+/]+={0,2}\z", RegexOptions.NonBacktracking);

    private async Task<IResult> Send(JsonObject data, bool gameReport, CancellationToken token)
    {
        try
        {
            var crash = gameReport ? GameCrashInfo() : null;
            if (gameReport && crash == null) return Results.Ok(new { ok = false, error = "no Star Citizen crash found on this PC" });
            var kind = gameReport ? "game" : data["kind"].Text() is "crash" or "mining" ? data["kind"].Text() : "manual";
            var summary = crash != null ? $"Star Citizen crash {crash.When} - {crash.Build} {crash.Version} {crash.Owner}" :
                kind == "mining" ? "mining scanner issue" : Pending()?.Summary ?? (kind == "crash" ? "a crash" : "sent from Settings");
            Dictionary<string, object?> body = new()
            {
                ["kind"] = kind, ["version"] = Version, ["handle"] = state.Handle,
                ["summary"] = Clip(Clean(Regex.Replace(summary, @"^Spooner Systems \S+ - ", "")), 140),
                ["note"] = Clean(Clip(data["note"].Text() ?? "", 2000)), ["files"] = Collect(crash, data["hardware"]?.GetValueKind() == JsonValueKind.True)
            };
            if (kind == "mining" && Picture(data["shot"].Text(), 2_000_000)) body["shot"] = data["shot"].Text();
            if (data["pics"] is JsonArray pics)
            {
                var valid = pics.Select(p => p.Text()).Where(p => Picture(p, 1_400_000)).Take(3).ToArray();
                if (valid.Length > 0) body["pics"] = valid;
            }
            var result = await http.Relay("/crash", body, token);
            if (result["issue"] == null || result["error"] != null) throw new InvalidDataException("Missing issue");
            Mark(gameReport ? "game" : "sent", crash?.T ?? Files.Now);
            return Results.Ok(new { ok = true, issue = result["issue"] });
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogWarning("Report submission failed ({Reason})", ex.GetType().Name);
            return Results.Ok(new { ok = false, error = "could not send it - try again later" });
        }
    }
}
