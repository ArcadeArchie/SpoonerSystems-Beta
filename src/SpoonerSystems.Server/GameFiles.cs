using System.Text;

namespace SpoonerSystems.Server;

internal sealed partial class GameFiles(ServerOptions options)
{
    private readonly Lock gate = new();
    private readonly string keep = Path.Combine(options.Data, "keybinds");
    private readonly string lists = !options.Test && Environment.GetEnvironmentVariable("SC_KEYBIND_DATA") is string listDir
        ? Path.GetFullPath(listDir) : Path.Combine(options.Test || Directory.Exists(Path.Combine(options.Root, "keybinds"))
            ? options.Root : options.Update != null && Directory.Exists(Path.Combine(options.Update, "keybinds"))
                ? options.Update : AppContext.BaseDirectory, "keybinds");
    private bool CanEdit => options.Test || Environment.GetEnvironmentVariable("SPOONER_ALLOW_GAME_WRITES") == "1";

    public void Map(RouteGroupBuilder api)
    {
        api.MapGet("/paths", Paths);
        api.MapMethods("/telemetry/enable", ["POST", "PUT"], () => EditTelemetry(clean: false));
        api.MapMethods("/telemetry/old-lines", ["POST", "PUT"], () => EditTelemetry(clean: true));
        api.MapGet("/keybinds/{operation}", (string operation, string? build) => ReadKeys(operation, build ?? ""));
        foreach (var operation in new[] { "set", "restore", "import", "install", "profile", "export", "folder" })
            api.Write("/keybinds/" + operation, request => EditKeys(operation, request),
                operation is "profile" or "install" or "import" ? 6 * 1024 * 1024 : null);
        api.MapGet("/binds", Effective);
        api.MapGet("/desktop/binds", DesktopBindings);
        api.MapGet("/binds/assign", () => Assign(false));
        api.MapMethods("/binds/assign", ["POST", "PUT"], () => Assign(true));
    }

    private static readonly string BindingsRelative = Path.Combine("user", "client", "0", "Profiles", "default", "actionmaps.xml");
    private static string Bindings(string dir) => Path.Combine(dir, BindingsRelative);
    private string? ListName(string build) => new[] { build, "PTU", "LIVE" }
        .FirstOrDefault(name => File.Exists(Path.Combine(lists, name + ".json")));

    public object Stamps(bool gameRunning) => new
    {
        files = Builds().ToDictionary(pair => pair.Key, pair =>
            File.Exists(Bindings(pair.Value)) ? Files.Timestamp(Bindings(pair.Value)) : (double?)null),
        game = gameRunning, unlocked = Unlocked
    };

    private IResult ReadKeys(string operation, string build)
    {
        if (!Builds().TryGetValue(build, out var dir)) return Results.NotFound(new { error = $"no game build called {build}" });
        lock (gate)
        {
            var name = ListName(build);
            var list = name == null ? null : Path.Combine(lists, name + ".json");
            return operation switch
            {
                "user" => Results.Ok(User(build, Bindings(dir))),
                "list" when list != null => Results.File(list, "application/json"),
                "list" => Results.NotFound(new { error = "no keybind list" }),
                "profiles" => Results.Ok(Profiles.Read(dir, build, list)),
                _ => Results.NotFound()
            };
        }
    }

    private object User(string build, string path)
    {
        var raw = File.Exists(path) ? File.ReadAllBytes(path) : [];
        var first = Path.Combine(keep, build, "as-found.xml");
        if (raw.Length > 0 && !File.Exists(first))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(first)!);
            Files.Replace(first, raw);
        }
        return new { build, list = ListName(build), running = GameRunning(), xml = Encoding.UTF8.GetString(raw),
            saved = File.Exists(path) ? Files.Timestamp(path) : (double?)null,
            asFound = File.Exists(first) ? Files.Timestamp(first) : (double?)null };
    }

    private string? ListPath(string build) => ListName(build) is string name ? Path.Combine(lists, name + ".json") : null;
}
