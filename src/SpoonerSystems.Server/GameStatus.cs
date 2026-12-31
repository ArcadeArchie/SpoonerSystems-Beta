using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed record GameOptions(bool On, bool Actions, bool Debug, bool Pass, bool DebugSet)
{
    internal static string AttributesPath(string dir) =>
        Path.Combine(dir, "user", "client", "0", "Profiles", "default", "attributes.xml");

    public static GameOptions? Read(string dir)
    {
        var path = AttributesPath(dir);
        if (!File.Exists(path)) return null;
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        var settings = new Dictionary<string, bool>();
        foreach (Match m in Regex.Matches(text, "<Attr\\s+name=\"GameTelemetry(\\w*)\"\\s+value=\"([^\"]*)\""))
        {
            var key = m.Groups[1].Value;
            var value = m.Groups[2].Value.Trim();
            settings[key] = key == "Passphrase" ? value.Length != 0 : value is not ("" or "false" or "0");
        }
        if (settings.Count == 0) return null;
        return new(settings.GetValueOrDefault("Enabled", true), settings.GetValueOrDefault("TriggerActions"),
            settings.GetValueOrDefault("DebugInfo", true), settings.GetValueOrDefault("Passphrase"), settings.ContainsKey("DebugInfo"));
    }
}

internal sealed record GameStatus(string Build, bool Cfg, [property: System.Text.Json.Serialization.JsonPropertyName("read")] bool? ReadLines, string? Server, string? Endpoint,
    bool Restart, string Say, string[][] Wrong, string Version, bool Busy, string Game, bool V5, GameOptions? Opts, string Path)
{
    private static string LogHead(string dir)
    {
        var path = System.IO.Path.Combine(dir, "Game.log");
        if (!File.Exists(path)) return "";
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[Math.Min(stream.Length, 3_000_000)];
            var count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Encoding.UTF8.GetString(buffer, 0, count);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    public static GameStatus Read(string dir, GameFiles.Config config, bool running)
    {
        var opts = GameOptions.Read(dir);
        var head = LogHead(dir);
        string Find(string pattern) => Regex.Match(head, pattern).Groups[1].Value;
        var version = Find(@"FileVersion: ([\d.]+)");
        var v5 = opts != null || version.StartsWith("5.");
        var services = Regex.Match(head, @"<GRPC Server> (?:Services configured: (\d+)|No services configured)");
        var server = !services.Success ? null : services.Groups[1].Value is "" or "0" ? "off" : "on";
        bool? read = head.Length == 0 ? null : Regex.IsMatch(head, @"\[User CFG \] *(grpc\.client\.server|server\.game\.telemetry)");
        var game = string.Join(", ", Regex.Matches(head,
            @"\[User CFG \] *((?:grpc\.client\.server|server\.game\.telemetry)[\w.]* *= *[^\r\n]{0,40})")
            .Take(8).Select(m => m.Groups[1].Value)
            .Where(line => !line.Contains("passphrase", StringComparison.OrdinalIgnoreCase))
            .Select(line => line.Trim().Replace("grpc.client.server.", "").Replace("server.game.", "")));
        if (head.Contains("GRPC_CLIENT_SERVER_ENABLED")) game += (game == "" ? "" : ", ") + "Windows variable set";
        var busy = head.Contains("gRPC service server failed to start");
        var endpoint = Find(@"Endpoint '([0-9.]+:\d+)'");
        var start = Find(@"^<(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)");
        var restart = running && config.Configured &&
            DateTime.TryParseExact(start, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
            && File.GetLastWriteTimeUtc(System.IO.Path.Combine(dir, "USER.cfg")) > time.AddSeconds(2);
        var says = true switch
        {
            _ when !v5 && !config.Configured => "TELEMETRY IS NOT SWITCHED ON IN THIS BUILD'S USER.CFG",
            _ when !v5 && config.Wrong.Length > 0 => "USER.CFG HAS TELEMETRY SWITCHED OFF - USE THE BUTTON BELOW",
            _ when !v5 && restart => "USER.CFG CHANGED AFTER THE GAME STARTED - RESTART THE GAME",
            _ when !v5 && read == false => running ? "THE GAME DID NOT READ THE TELEMETRY LINES - RESTART IT" :
                                         "LAST TIME THE GAME DID NOT READ THE TELEMETRY LINES",
            _ when busy => "ANOTHER PROGRAM HAS THE GAME'S TELEMETRY PORT - CLOSE IT AND RESTART THE GAME",
            _ when opts is { On: false } => "GAME TELEMETRY IS OFF: TURN IT ON IN THE GAME'S OPTIONS (COMMS, FOIP, VR & HEAD TRACKING)",
            _ when server == "on" => (running ? "THE GAME IS SENDING ON " : "LAST TIME THE GAME SENT ON ") +
                                     (endpoint == "" ? "?" : endpoint),
            _ when opts is { Pass: false } => "NO TELEMETRY PASSPHRASE SAVED YET: OPEN THE GAME'S OPTIONS (COMMS, FOIP, VR & HEAD TRACKING)",
            _ when head.Length == 0 => "NO GAME LOG YET - START THE GAME",
            _ when v5 => "5.0: TELEMETRY IS SWITCHED ON IN THE GAME'S OWN OPTIONS" + (running ? " - THE GAME IS STARTING IT" : ""),
            _ when server == "off" && version.StartsWith("4.") => "THE GAME READ THE LINES BUT SENDS NOTHING - RESTART YOUR PC, THEN START THE GAME AGAIN",
            _ when server == "off" => "THIS BUILD OF THE GAME" +
                (version == "" ? "" : $" ({string.Join('.', version.Split('.').Take(2))})") + " SENDS NO TELEMETRY",
            _ => running ? "THE GAME HAS NOT STARTED ITS TELEMETRY YET" : "THE GAME DID NOT START ITS TELEMETRY LAST TIME"
        };
        return new(System.IO.Path.GetFileName(dir), config.Configured, read, server, endpoint == "" ? null : endpoint,
            restart, says, config.Wrong, version, busy, game, v5, opts, dir);
    }
}
