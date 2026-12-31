using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpoonerSystems.Server
{
    internal sealed record ServerOptions(string Root, string GameRoot, int Port, bool Test, bool ReadLog, int[] TelemetryPorts)
    {
        public string Data => Path.Combine(Root, "data");
        public string Bundled { get; } = Test ? Root : FindDistribution(Root);
        public string? Update { get; } = ReleasePackage.Active(Root);
        public string Distribution => Update ?? Bundled;
        // A shared asset update must not turn a native-only install into a browser host.
        public bool BrowserEnabled => Test || File.Exists(Path.Combine(Bundled,"app","index.html"));
        public string? Release => File.Exists(Path.Combine(Distribution, "VERSION"))
            ? File.ReadAllText(Path.Combine(Distribution, "VERSION")).Trim() : null;

        internal static string FindDistribution(string root)
        {
            if (Environment.GetEnvironmentVariable("SPOONER_DISTRIBUTION") is { Length: > 0 } path)
                return Path.GetFullPath(path);
            foreach (var start in new[] { root, AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                    if (File.Exists(Path.Combine(dir.FullName, "server", "telemetry_schema.bin")) &&
                        (Directory.Exists(Path.Combine(dir.FullName,"resources")) ||
                         File.Exists(Path.Combine(dir.FullName, "app", "index.html"))))
                        return dir.FullName;
            }
            return root;
        }

        public static ServerOptions Load()
        {
            static string? Env(string name) => Environment.GetEnvironmentVariable(name);
            var testRoot = Env("SPOONER_TEST_ROOT");
            var test = testRoot != null;
            var root = Path.GetFullPath(testRoot ?? Env("SPOONER_ROOT") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpoonerSystems.Port"));
            var game = Path.GetFullPath(test ? Path.Combine(root, "game") :
                Env("SC_GAME_ROOT") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Roberts Space Industries", "StarCitizen"));
            var ports = test ? Env("SPOONER_TEST_TELEMETRY_PORT") : Env("SPOONER_TELEMETRY_PORTS") ?? "50051,2942,2943,2944,2945";
            return new(root, game, test ? 0 : ushort.Parse(Env("SPOONER_PORT") ?? "7821"), test,
                test ? Env("SPOONER_TEST_LOG") == "1" : true,
                (ports ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => (int)ushort.Parse(s)).ToArray());
        }
    }

    internal static class Api
    {
        public static IResult Invalid() => Results.BadRequest(new { ok = false, error = "BAD REQUEST" });

        public static void Write(this RouteGroupBuilder api, string path, Func<JsonObject, IResult> handle, long? limit = null)
            => api.WriteAsync(path, (obj, _) => Task.FromResult(handle(obj)), limit);

        public static void WriteAsync(this RouteGroupBuilder api, string path, Func<JsonObject, CancellationToken, Task<IResult>> handle, long? limit = null)
        {
            api.MapMethods(path, ["POST", "PUT"], async (HttpRequest req) =>
            {
                if (limit != null && req.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()
                    is { IsReadOnly: false } feature) feature.MaxRequestBodySize = limit;
                JsonNode? node;
                try { node = await JsonNode.ParseAsync(req.Body, cancellationToken: req.HttpContext.RequestAborted); }
                catch (JsonException) { return Invalid(); }
                return node is JsonObject obj ? await handle(obj, req.HttpContext.RequestAborted) : Invalid();
            });
        }
    }
}
