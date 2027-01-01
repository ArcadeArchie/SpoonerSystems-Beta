using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpoonerSystems.Server;

internal sealed partial class SocialRelay
{
    private static readonly string[] ConfigKeys =
    [
        "spin", "units", "auto", "profile", "lang", "accent", "makerAccent",
        "textSize", "layout", "tabs", "panels", "mfd", "ctrlFavs", "pinned", "lowFly", "rrrCheck", "drawerAuto", "followSeen"
    ];
    private static readonly string[] LiveKeys = ["lowFly", "rrrCheck", "voice", "voiceWas", "voiceOff", "ctrlFavs"];

    private static JsonObject Config(Saves saves, string[] keys)
    {
        var config = saves.Read("config") ?? new();
        foreach (var k in config.Select(pair => pair.Key).Except(keys).ToArray()) config.Remove(k);
        return config;
    }

    public async Task HandleDevice(HttpContext ctx)
    {
        ctx.Response.Headers.XFrameOptions = "DENY";
        ctx.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'; object-src 'none'; base-uri 'self'";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        var req = ctx.Request;
        var path = req.Path.Value ?? "";
        var port = ctx.Connection.LocalPort;
        var limit = path switch
        {
            "/api/look" => 500000, "/pair" or "/api/action" => 200, "/api/bpkeep" => 800, "/api/marks" => 131072, "/api/social" => 4000, _ => 0
        };
        if (ctx.Connection.RemoteIpAddress is not { } ip || !Private(ip) || req.Host.Port != port ||
            req.Host.Host != ctx.Connection.LocalIpAddress?.ToString() ||
            (req.Method != "GET" && (req.Method != "POST" || req.Headers.Origin != "http://" + req.Host ||
                req.ContentLength is not > 0 || req.ContentLength > limit || req.QueryString.HasValue)))
        {
            ctx.Response.StatusCode = 403;
            return;
        }

        var cookie = req.Cookies[$"spooner_device_{port}"];
        var device = Authenticate(cookie, out var enabled);
        IResult result;
        if (!enabled) result = Results.Json(new { error = "not paired" }, statusCode: 401);
        else if (req.Method == "GET" && PublicAsset(path, device != null) is { } asset) result = asset;
        else if (device == null && path != "/pair") result = Results.Json(new { error = "not paired" }, statusCode: 401);
        else if (req.Method == "GET")
        {
            if (path == "/api/stream")
            {
                await Feed(ctx, cookie!);
                return;
            }
            var saves = ctx.RequestServices.GetRequiredService<Saves>();
            result = path switch
            {
                "/" => Results.Redirect("/remote"),
                "/api/look" => ReadLook(),
                "/api/config" => Results.Ok(Config(saves, ConfigKeys)),
                "/api/appver" => Results.Ok(new { v = DashboardAssets.Version(options) }),
                "/api/cargo" => Results.Ok(await ctx.RequestServices.GetRequiredService<TradeFeeds>().Get(false,ctx.RequestAborted)),
                "/api/market" => Results.Ok(await ctx.RequestServices.GetRequiredService<TradeFeeds>().Get(true,ctx.RequestAborted)),
                "/api/shops" => Results.Ok(await ctx.RequestServices.GetRequiredService<TradeFeeds>().Shops(ctx.RequestAborted)),
                "/api/models" => Results.Ok(new { models = NavigationAssets.ModelList(options) }),
                "/api/bpkeep" => Results.Ok(new { s = saves.Read("blueprints-kept") }),
                "/api/marks" => Markers.Response(saves.MarkData()),
                "/api/blueprints/got" => Results.Ok(ctx.RequestServices.GetRequiredService<BlueprintHistory>().Read()),
                "/api/social" => Results.Ok(Poll(device!.Id, int.TryParse(req.Query["have"], out var have) ? have : -1)),
                _ => PrivateAsset(path)
            };
        }
        else
        {
            JsonObject? body;
            try { body = await JsonNode.ParseAsync(req.Body, cancellationToken: ctx.RequestAborted) as JsonObject; }
            catch (JsonException) { body = null; }
            if (body == null) result = Results.BadRequest();
            else if (path == "/pair")
            {
                if (Pair(ctx, body["code"].Text() ?? "") is { } why)
                {
                    await Task.Delay(500, ctx.RequestAborted);
                    result = Results.Json(new { ok = false, why }, statusCode: 403);
                }
                else
                {
                    ctx.RequestServices.GetRequiredService<Dashboard>().Notify();
                    result = Results.Ok(new { ok = true });
                }
            }
            else if (path == "/api/look") result = ChangeLook(device!, body, req.ContentLength!.Value, ctx.RequestServices.GetRequiredService<Dashboard>());
            else if (path == "/api/social") result = Results.Ok(Enqueue(device!, body));
            else if (Ready(device!) is { } denied) result = Results.Ok(denied);
            else if (path == "/api/action") result = await Press(ctx, body, device!);
            else
            {
                var saves = ctx.RequestServices.GetRequiredService<Saves>();
                if (path == "/api/bpkeep") result = saves.ChangeBlueprint(body) ? Results.Ok(new { ok = true }) : InvalidChange();
                else
                {
                    result = saves.EditMarks(body);
                    if (result is IStatusCodeHttpResult { StatusCode: 400 }) result = InvalidChange();
                }
            }
        }
        await result.ExecuteAsync(ctx);
    }

    private async Task Feed(HttpContext ctx, string cookie)
    {
        lock (gate)
        {
            if (feeds >= 16) { ctx.Response.StatusCode = 503; return; }
            feeds++;
        }
        var token = ctx.RequestAborted;
        var dashboard = ctx.RequestServices.GetRequiredService<Dashboard>();
        var saves = ctx.RequestServices.GetRequiredService<Saves>();
        ctx.Response.ContentType = "text/event-stream";
        try
        {
            long seenVersion = -1;
            double beat = 0;
            bool? controls = null;
            while (!token.IsCancellationRequested && Authenticate(cookie, out _) is { } device)
            {
                var version = dashboard.Version;
                if (version != seenVersion || controls != device.Controls)
                {
                    var snapshot = JsonSerializer.SerializeToNode(dashboard.Snapshot(), JsonSerializerOptions.Web)!.AsObject();
                    var fix = snapshot["fix"];
                    foreach (var field in new[] { "devkey", "memory", "locate", "fix", "keybinds", "watched" }) snapshot.Remove(field);
                    snapshot["ctrl"] = device.Controls;
                    snapshot["swap"] = device.Swap;
                    snapshot.Remove("lookIn");
                    snapshot.Remove("webPublisher");
                    snapshot.Remove("paired");
                    if (device.Controls && LookVersion != 0)
                    {
                        snapshot["locate"] = "button";
                        lock (gate)
                            if (locationRequests.TryGetValue(device.Id,out var requested) && Files.Now - requested < 20 &&
                                fix?["t"]?.GetValue<double>() >= requested)
                                snapshot["fix"] = fix;
                    }
                    snapshot["set"] = Config(saves, LiveKeys);
                    lock (gate)
                    {
                        var ago = Files.Now - rrr;
                        snapshot["rrrAgo"] = ago is >= 0 and < 10 ? Math.Round(ago, 1) : null;
                    }
                    await ctx.Response.WriteAsync($"data: {snapshot.ToJsonString()}\n\n", token);
                    beat = Files.Now;
                    seenVersion = version;
                    controls = device.Controls;
                }
                else if (Files.Now - beat > 10)
                {
                    await ctx.Response.WriteAsync(": beat\n\n", token);
                    beat = Files.Now;
                }
                await Task.Delay(100, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { lock (gate) feeds--; }
    }
}
