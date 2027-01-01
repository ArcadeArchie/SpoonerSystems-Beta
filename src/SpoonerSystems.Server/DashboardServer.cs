using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpoonerSystems.Server;

public static class DashboardServer
{
    public static string DistributionDirectory => ServerOptions.Load().Distribution;
    public static bool BrowserEnabled => ServerOptions.Load().BrowserEnabled;

    // Signed upstream updates still ship resources under the original app tree.
    public static string ResourcesFor(string distribution)
    {
        var resources = Path.Combine(distribution,"resources");
        return Directory.Exists(resources) ? resources : Path.Combine(distribution,"app");
    }

    public static bool IsDashboardAction(string action) => GameActions.Pressable.Contains(action);
    public static IEnumerable<string> DeckActions => GameActions.Allowed.Order(StringComparer.Ordinal);

    // The desktop takes a free loopback port unless an explicit port was requested.
    public static WebApplication CreateForDesktop(Action<JsonElement>? notify = null)
    {
        var options = ServerOptions.Load();
        if (Environment.GetEnvironmentVariable("SPOONER_PORT") == null)
            options = options with { Port = 0 };
        return Create([], options, notify);
    }

    public static Uri LocalAddress(WebApplication app)
    {
        var devicePort = SocialRelay.Endpoint(app.Services.GetRequiredService<ServerOptions>())?.Port;
        return app.Urls.Select(url => new Uri(url)).Single(url => url.Port != devicePort);
    }

    private static bool IsLocal(string host) => host.ToLowerInvariant() is "localhost" or "127.0.0.1" or "[::1]" or "::1";

    internal static WebApplication Create(string[] args, ServerOptions options, Action<JsonElement>? notify = null)
    {
        var deviceEndpoint = SocialRelay.Endpoint(options);
        var social = new SocialRelay(options);
        Directory.CreateDirectory(options.Data);
        var builder = WebApplication.CreateSlimBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, options.Port);
            if (deviceEndpoint != null) k.Listen(deviceEndpoint);
            k.Limits.MaxRequestBodySize = 1024 * 1024;
        });
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(social);
        builder.Services.AddSingleton<GameFiles>();
        if (!options.Test) builder.Services.AddHostedService<GameDiscoveryWorker>();
        builder.Services.AddSingleton<NavigationFix>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<NavigationFix>());
        builder.Services.AddSingleton<PerformanceMonitor>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<PerformanceMonitor>());
        builder.Services.AddHostedService<BindingAssignment>();
        builder.Services.AddSingleton<LogCatalog>();
        builder.Services.AddSingleton<LogData>();
        builder.Services.AddSingleton<BlueprintHistory>();
        builder.Services.AddSingleton<Saves>();
        builder.Services.AddSingleton<Reports>();
        builder.Services.AddSingleton<MaintenanceHttp>();
        builder.Services.AddSingleton<Updates>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Updates>());
        builder.Services.AddSingleton<Dashboard>();
        builder.Services.AddSingleton<PcUsage>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<PcUsage>());
        builder.Services.AddSingleton<TradeFeeds>();
        if (!options.Test) builder.Services.AddHostedService<TradeRefresh>();
        builder.Services.AddSingleton<TelemetryLink>();
        builder.Services.AddSingleton<LandingData>();
        builder.Services.AddSingleton<GameActions>();
        if (options.TelemetryPorts.Length != 0) builder.Services.AddHostedService<TelemetryReader>();
        if (options.ReadLog) builder.Services.AddHostedService<GameLogReader>();

        var app = builder.Build();
        var dashboard = app.Services.GetRequiredService<Dashboard>();
        app.Services.GetRequiredService<PerformanceMonitor>().Published += dashboard.Notify;
        app.Services.GetRequiredService<NavigationFix>().Published += dashboard.Notify;
        app.Use(async (context, next) =>
        {
            var req = context.Request;
            var headers = req.Headers;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'self'; object-src 'none'; base-uri 'self'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            if (deviceEndpoint?.Port == context.Connection.LocalPort)
            {
                await social.HandleDevice(context);
                return;
            }
            var localOrigin = !headers.TryGetValue("Origin", out var value) ||
                (Uri.TryCreate(value, UriKind.Absolute, out var origin) && IsLocal(origin.Host) &&
                 origin.Scheme == "http" && origin.Port == context.Connection.LocalPort);
            if (!IsLocal(req.Host.Host) || context.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip) ||
                ((!HttpMethods.IsGet(req.Method) || req.Path.StartsWithSegments("/api/market") ||
                   req.Path.StartsWithSegments("/api/shops") || req.Path.StartsWithSegments("/api/remote") ||
                   req.Path.StartsWithSegments("/api/look") || req.Path.StartsWithSegments("/api/who") || req.Path.StartsWithSegments("/api/desktop") ||
                   req.Path.StartsWithSegments("/api/report") || req.Path.StartsWithSegments("/api/update") ||
                   req.Path.StartsWithSegments("/api/cargo") || req.Path.StartsWithSegments("/api/social")) &&
                 (!localOrigin || headers["Sec-Fetch-Site"] == "cross-site")))
            {
                context.Response.StatusCode = 403;
                return;
            }
            await next();
        });
        var api = app.MapGroup("/api");
        app.Services.GetRequiredService<Reports>().Map(api, app.Lifetime);
        app.Services.GetRequiredService<Updates>().Map(api);
        NavigationAssets.Map(app, api);
        social.Map(api, app.Services);
        api.MapGet("/social", () => social.Dashboard(null));
        api.Write("/social", social.Dashboard);
        api.MapMethods("/debug/shot", ["POST", "PUT"], async (HttpRequest request) =>
        {
            if (request.ContentLength is not (> 0 and <= 12_000_000)) return Results.StatusCode(413);
            var limit = request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = 12_000_000;
            var bytes = new byte[request.ContentLength.Value];
            await request.Body.ReadExactlyAsync(bytes, request.HttpContext.RequestAborted);
            if (!bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return Results.BadRequest();
            Files.Replace(Path.Combine(options.Data, "viewer-shot.png"), bytes);
            return Results.Ok(new { ok = true, bytes = bytes.Length });
        });
        api.MapGet("/market", (TradeFeeds trade, CancellationToken token) => trade.Get(true, token));
        api.MapGet("/cargo", (TradeFeeds trade, CancellationToken token) => trade.Get(false, token));
        api.MapGet("/state", (Dashboard state) => state.Snapshot());
        api.MapGet("/blueprints/got", (BlueprintHistory history) => history.Read());
        api.Write("/contracts/remove", dashboard.RemoveContract);
        api.MapGet("/stream", (Dashboard state, HttpContext ctx) => state.Stream(ctx));
        if (notify != null)
            api.MapPost("/desktop/overlay", (HttpRequest request, JsonElement message) =>
            {
                if (request.ContentLength is not (> 0 and <= 4096) || message.ValueKind != JsonValueKind.Object)
                    return Results.BadRequest();
                notify(message.Clone());
                return Results.NoContent();
            });
        DashboardAssets.Map(app, api, options, notify != null);
        app.Services.GetRequiredService<Saves>().Map(api);
        app.Services.GetRequiredService<GameFiles>().Map(api);
        app.Services.GetRequiredService<TelemetryLink>().Map(api);
        app.Services.GetRequiredService<GameActions>().Map(api);
        return app;
    }
}
