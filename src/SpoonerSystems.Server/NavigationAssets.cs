using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal static class NavigationAssets
{
    private static readonly Regex ModelName = new(@"\A[A-Za-z0-9_-]+\.glb\z");

    public static void Map(WebApplication app, RouteGroupBuilder api)
    {
        var options = app.Services.GetRequiredService<ServerOptions>();
        api.MapGet("/shops", (TradeFeeds trade, CancellationToken token) => trade.Shops(token));
        api.MapGet("/mapbuild", (GameFiles files) => MapState(options, files));
        api.MapGet("/models", () => new { models = ModelList(options) });
        app.MapGet("/models/{name}", (string name) => Model(options, name));
        app.MapGet("/models/holo/{name}", (string name) => Model(options, name));
    }

    private static bool Regular(string path) => !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static bool ModelDirectory(string path) =>
        Directory.Exists(path) && Regular(Path.GetDirectoryName(path)!) && Regular(path);

    public static string[] ModelList(ServerOptions options)
    {
        var path = Path.Combine(options.Distribution, "models", "holo");
        try
        {
            if (!ModelDirectory(path)) return [];
            return Directory.EnumerateFiles(path, "*.glb")
                .Where(file => ModelName.IsMatch(Path.GetFileName(file)) && Regular(file))
                .Select(file => Path.GetFileNameWithoutExtension(file)).Order(StringComparer.Ordinal).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static IResult Model(ServerOptions options, string name)
    {
        if (!ModelName.IsMatch(name)) return Results.NotFound();
        var path = Path.Combine(options.Distribution, "models", "holo");
        var file = Path.Combine(path, name);
        try
        {
            if (ModelDirectory(path) && File.Exists(file) && Regular(file))
                return Results.File(file, "model/gltf-binary");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Results.NotFound();
    }

    private static JsonObject? ReadObject(string path)
    {
        try { return JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static object MapState(ServerOptions options, GameFiles files)
    {
        string? map = null, game = null;
        try
        {
            var file = new[] { "app-js", "map-js", "js" }
                .Select(dir => Path.Combine(options.Distribution, "app", dir, "map_data.js"))
                .Prepend(Path.Combine(options.Distribution,"resources","tables","map_data.json")).FirstOrDefault(File.Exists);
            if (file != null)
            {
                using var reader = File.OpenText(file);
                var header = new char[600];
                var match = Regex.Match(new string(header, 0, reader.ReadBlock(header)), @"""build"": *""([\d.]+)""");
                if (match.Success) map = match.Groups[1].Value;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try
        {
            if (files.Builds().TryGetValue("LIVE", out var live) &&
                ReadObject(Path.Combine(live, "build_manifest.id"))?["Data"] is JsonObject data &&
                data["Version"]?.ToString() is string version && Regex.IsMatch(version, @"^\d+(\.\d+)+$"))
                game = version;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var n = ReadObject(Path.Combine(options.Data, "map-news.json"));
        var news = n == null ? null : new
        {
            build = n["build"], added = n["added"] as JsonArray ?? new JsonArray(),
            used = n["used"]?.GetValueKind() switch
            {
                JsonValueKind.True => true,
                JsonValueKind.Number => n["used"]!.GetValue<double>() != 0,
                JsonValueKind.String => n["used"].Text() != "",
                JsonValueKind.Array => n["used"]!.AsArray().Count > 0,
                JsonValueKind.Object => n["used"]!.AsObject().Count > 0,
                _ => false
            }
        };
        return new { map, game, making = false, news };
    }
}
