using System.Text.Json;
using System.Text.Json.Nodes;
using Grpc.Core;
using Sc.Game.Telemetry.V1;

namespace SpoonerSystems.Server;

internal sealed class GameActions(TelemetryLink link)
{
    internal static readonly HashSet<string> Pressable = Load("pressable");
    internal static readonly HashSet<string> Allowed = Pressable.Union(Load("game_actions_extra")).ToHashSet();

    private static HashSet<string> Load(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "LogData", file + ".json")));
        var actions = doc.RootElement.GetProperty("actions").EnumerateArray().Select(v => v.GetString()!).ToHashSet();
        actions.ExceptWith(["v_self_destruct", "foip_cyclechannel"]);
        return actions;
    }

    public void Map(RouteGroupBuilder api)
    {
        api.MapGet("/actions", (CancellationToken token) => Request(false, null, token));
        api.MapGet("/actions/dash", (CancellationToken token) => Request(true, null, token));
        api.MapMethods("/action", ["POST", "PUT"], (JsonObject body, CancellationToken token) => Request(false, body, token));
    }

    private async Task<IResult> Request(bool dashboard, JsonObject? body, CancellationToken token) =>
        await TryRequest(dashboard, body, token) ?? Denied();

    private static IResult Denied() => Results.Ok(new { ok = false, status = "NOT_LISTED", message = "" });

    // A null result allows the paired-device path to request a known desktop key.
    // Never attempt the key if a game RPC was already sent.
    internal async Task<IResult?> TryRequest(bool dashboard, JsonObject? body, CancellationToken token)
    {
        var name = body?["action"].Text() ?? "";
        if (body != null && !Allowed.Contains(name)) return Denied();
        var session = link.Current();
        if (session != null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, session.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                var response = await session.Client.ListTriggerableActionsAsync(new(), session.Headers, cancellationToken: timeout.Token);
                if (dashboard)
                {
                    var game = Pressable.Intersect(response.Actions.Select(a => a.ActionName)).ToArray();
                    return Results.Ok(new { game, holdable = game.Intersect(response.Actions.Where(a => a.Holdable).Select(a => a.ActionName)) });
                }
                if (body == null)
                {
                    var formatter = new Google.Protobuf.JsonFormatter(Google.Protobuf.JsonFormatter.Settings.Default.WithPreserveProtoFieldNames(true));
                    return Results.Ok(new { ok = true, actions = JsonNode.Parse(formatter.Format(response))?["actions"] ?? new JsonArray() });
                }
                var action = response.Actions.FirstOrDefault(a => a.ActionName == name);
                if (action == null) return null;
                var request = new TriggerGameActionRequest { ActionName = name };
                if (action.Holdable && body["hold"].Number() is long hold and > 0 and <= 10000)
                    request.HoldMs = (uint)hold;
                var result = await session.Client.TriggerGameActionAsync(request, session.Headers, cancellationToken: timeout.Token);
                return Results.Ok(new { ok = result.Status == TriggerGameActionStatus.Ok,
                    status = Telemetry.Label(result.Status)?.ToUpperInvariant(), result.Message });
            }
            catch (Exception e) when (e is RpcException or OperationCanceledException or ObjectDisposedException)
            {
                if (body != null) return Denied();
            }
        }
        if (body != null) return null;
        return dashboard ? Results.Ok(new { game = Array.Empty<string>(), holdable = Array.Empty<string>() })
            : Results.Ok(new { ok = false, error = "the game is not serving telemetry" });
    }
}

