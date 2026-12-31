using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed partial class GameFiles
{
    internal sealed class Config
    {
        private const string Header = "; --- Spooner Systems: the game's local telemetry feed";
        private static readonly Dictionary<string, string> Required = new(StringComparer.OrdinalIgnoreCase)
        {
            ["grpc.client.server.enabled"] = "1",
            ["grpc.client.server.address"] = "127.0.0.1:50051",
            ["grpc.client.server.port"] = "50051",
            ["server.game.telemetry.enabled"] = "1",
            ["server.game.telemetry.debug.displayinfo"] = "1"
        };

        private readonly string path;
        private readonly byte[] original;
        private readonly string text;
        private readonly Dictionary<string, string> remaining = new(Required, StringComparer.OrdinalIgnoreCase);
        public int Missing => remaining.Count;
        public bool HasGrpc { get; }
        public bool Configured { get; }
        public string[][] Wrong { get; }

        public static Config Load(string dir)
        {
            try { return new(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(dir, empty: true); }
        }

        public Config(string dir, bool empty = false)
        {
            path = Path.Combine(dir, "USER.cfg");
            original = !empty && File.Exists(path) ? File.ReadAllBytes(path) : [];
            text = Encoding.UTF8.GetString(original);
            Configured = Regex.IsMatch(text,
                @"^\s*(grpc\.client\.server\.(enabled|address|port)|server\.game\.telemetry\.enabled)\s*=", RegexOptions.Multiline);
            var wrong = new List<string[]>();
            foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
            {
                if (line.TrimStart().StartsWith(';')) continue;
                if (line.Contains("grpc.client.server")) HasGrpc = true;
                remaining.Remove(Key(line));
                var match = Regex.Match(line, @"^\s*(grpc\.client\.server\.enabled|server\.game\.telemetry\.enabled)\s*=\s*([^;\s]*)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (match.Success && match.Groups[2].Value.Trim('"', '\'').ToLowerInvariant() is not ("1" or "true"))
                    wrong.Add([line, match.Groups[1].Value.ToLowerInvariant() + " = 1"]);
            }
            Wrong = wrong.ToArray();
        }

        private static string Key(string line) => line.IndexOf('=') is int i && i >= 0 && !line.TrimStart().StartsWith(';')
            ? Regex.Replace(line[..i], @"\s+", "").ToLowerInvariant() : "";

        public bool Clean()
        {
            // Keep the user's line endings and all telemetry settings managed by the game itself.
            var result = new StringBuilder();
            foreach (Match match in Regex.Matches(text, @"[^\r\n]*(?:\r\n?|\n|\z)"))
            {
                var line = match.Value;
                if (line.TrimStart().StartsWith(Header, StringComparison.Ordinal) ||
                    Key(line) is "grpc.client.server.enabled" or "grpc.client.server.address" or "grpc.client.server.port") continue;
                result.Append(line);
            }
            if (result.Length == text.Length) return false;
            var kept = result.ToString();
            Save(string.IsNullOrWhiteSpace(kept) ? "" : kept);
            return true;
        }

        public bool Enable()
        {
            if (Missing + Wrong.Length == 0) return false;
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
                if (Wrong.FirstOrDefault(pair => pair[0] == lines[i]) is { } change) lines[i] = change[1];
            var result = new StringBuilder(string.Join("\r\n", lines).TrimEnd('\r', '\n'));
            if (result.Length > 0) result.Append("\r\n");
            if (Missing == Required.Count)
                result.Append(Header + ". Remove these lines to switch it off. ---\r\n");
            foreach (var (key, value) in remaining) result.Append($"{key} = {value}\r\n");
            Save(result.ToString());
            return true;
        }

        private void Save(string value)
        {
            if (original.Length > 0) File.Copy(path, path + $".before-spooner-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}");
            Files.Replace(path, Encoding.UTF8.GetBytes(value));
        }
    }

    private IResult EditTelemetry(bool clean)
    {
        if (!CanEdit) return Results.StatusCode(403);
        lock (gate)
        {
            var (done, failed) = UpdateConfigs(clean);
            return Results.Ok(new { done, failed, gameRunning = GameRunning() });
        }
    }

    private (List<string> Done, List<string> Failed) UpdateConfigs(bool clean, HashSet<string>? seen = null)
    {
        var done = new List<string>();
        var failed = new List<string>();
        foreach (var (name, dir) in AllBuilds())
        {
            try
            {
                var path = Path.Combine(dir, "USER.cfg");
                if (seen != null && (seen.Contains(path) || !HasGame(dir))) continue;
                if (!clean && (!HasGame(dir) || GameOptions.Read(dir) != null)) continue;
                var config = new Config(dir);
                if (clean && !GameStatus.Read(dir, config, false).V5) continue;
                if (clean ? config.Clean() : config.Enable()) done.Add(name);
                seen?.Add(path.ToLowerInvariant());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add($"{name} ({ex.Message})");
            }
        }
        return (done, failed);
    }

    internal void CleanOnce()
    {
        if (!CanEdit || options.Test) return;
        lock (gate)
        {
            const string file = "old-lines-done.json";
            var seen = new HashSet<string>(PathsComparer);
            if (ReadData(file) is JsonArray values)
                foreach (var item in values)
                    if (item.Text() is string path) seen.Add(path);
            var count = seen.Count;
            var (_, failed) = UpdateConfigs(clean: true, seen);
            if (failed.Count == 0 && seen.Count != count)
                Files.Replace(Path.Combine(options.Data, file), JsonSerializer.SerializeToUtf8Bytes(seen.Order()));
        }
    }
}
