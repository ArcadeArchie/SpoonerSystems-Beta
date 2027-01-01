using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpoonerSystems.Server;

internal sealed partial class SocialRelay
{
    private sealed class KeyRequest(string id, object ask, string device, bool location)
    {
        private readonly double at = Files.Now;
        public string Id => id;
        public string Device => device;
        public double? LocationStart => location ? at : null;
        public object Ask => ask;
        public bool Active => Files.Now - at < 2;
        public bool Claimed { get; set; }
        public TaskCompletionSource<IResult> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Dictionary<string,double> locationRequests = [];
    private KeyRequest? pending;

    private void CancelDeviceChanges(string device)
    {
        changes.RemoveAll(c => c.Device == device);
        locationRequests.Remove(device);
        if (pending?.Device != device) return;
        pending.Answer.TrySetResult(Deny("NOT_ALLOWED"));
        pending = null;
    }

    public object? PendingKey
    {
        get { lock (gate) return pending is { Active: true } key ? key.Ask : null; }
    }

    private static IResult Deny(string status, string message = "") => Results.Ok(new { ok = false, status, message });
    private static IResult InvalidChange() => Deny("NOT_LISTED", "that can't be changed from here");

    private object? Ready(Device device)
    {
        if (!device.Controls) return new { ok = false, status = "NOT_ALLOWED", message = "controls are off for this device - allow them in Settings on your PC" };
        lock (gate)
        {
            var now = Files.Now;
            if (!taps.TryGetValue(device.Id, out var recent)) taps[device.Id] = recent = new();
            while (recent.TryPeek(out var at) && now - at >= 1) recent.Dequeue();
            if (recent.Count >= 6) return new { ok = false, status = "TOO_QUICK", message = "too quick - one at a time" };
            recent.Enqueue(now);
            return null;
        }
    }

    private async Task<IResult> Press(HttpContext ctx, JsonObject body, Device device)
    {
        var dashboard = ctx.RequestServices.GetRequiredService<Dashboard>();
        var action = body["action"].Text() ?? "";
        var id = RandomNumberGenerator.GetHexString(12, lowercase: true);
        object ask;
        if (action is "#mark" or "#check" or "#miss")
        {
            if (LookVersion == 0 || dashboard.LinkStatus().Status != "live") return Deny("NO_GAME");
            ask = new { id, action };
        }
        else if (action.StartsWith('@'))
        {
            if (action is not ("@voices" or "@oxygen" or "@incoming" or "@lock" or "@hull" or "@shields" or "@rrr" or "@lowfly")
                || body["on"]?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) return Deny("NOT_LISTED");
            ask = new { id, action, on = body["on"] };
        }
        else
        {
            if (dashboard.LinkStatus().Status != "live") return Deny("NO_GAME", "your PC has no game connected");
            if (!GameActions.Allowed.Contains(action)) return Deny("NOT_LISTED");
            var actions = ctx.RequestServices.GetRequiredService<GameActions>();
            if (await actions.TryRequest(false, body, ctx.RequestAborted) is { } result) return result;
            if (!GameActions.Pressable.Contains(action)) return Deny("NOT_LISTED");
            ask = new { id, action, hold = body["hold"].Number() is long ms and > 0 and <= 1000 ? ms : 60 };
        }
        var key = new KeyRequest(id, ask, device.Id, action.StartsWith('#'));
        lock (gate)
        {
            if (pending is { Active: true }) return Deny("TOO_QUICK", "too quick - one at a time");
            pending = key;
        }
        dashboard.Notify();
        try { return await key.Answer.Task.WaitAsync(TimeSpan.FromSeconds(3), ctx.RequestAborted); }
        catch (TimeoutException) { return Deny("NO_WINDOW", "the dash's window on your PC didn't answer"); }
        finally { lock (gate) if (pending == key) pending = null; }
    }
}
