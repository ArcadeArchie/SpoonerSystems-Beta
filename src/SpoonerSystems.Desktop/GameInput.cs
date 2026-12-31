using System.Diagnostics;
using System.Net.Http.Json;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal sealed class GameInput(HttpClient client, Func<string, int[], int, string?> keyboard,
    Func<string, int[], int, string?>? remoteKeyboard = null)
{
    private sealed record Actions(string[] Game, string[] Holdable);
    private sealed record Result(bool Ok, string? Message, string? Status);
    private int busy;
    private long? last;

    internal async Task<string?> Forward(string id, int hold, CancellationToken token)
    {
        if (!DashboardServer.IsDashboardAction(id)) return Appearance.Translate("Action unavailable.");
        if (Interlocked.Exchange(ref busy, 1) != 0) return Appearance.Translate("Another control is in progress.");
        try
        {
            var link = await client.GetFromJsonAsync<Link>("api/telemetry/link", token);
            if (link?.Host is not ("" or "127.0.0.1" or "localhost" or "::1")) return Appearance.Translate("Local game required.");
            var builds = await client.GetFromJsonAsync<DesktopBuild[]>("api/desktop/binds", token);
            var matches = builds?.Where(b => b.Executable != null && b.Actions.Any(a => a.Id == id)).ToArray() ?? [];
            foreach (var profile in matches)
            {
                var binding = profile.Actions.First(a => a.Id == id);
                if (binding.Clash.Length > 0 || GameKeyboard.Parse(binding.Keys) is not { } codes) continue;
                if (matches.Length > 1 && !GameKeyboard.Foreground(profile.Executable!)) continue;
                return await Task.Run(() => (remoteKeyboard ?? keyboard)(profile.Executable!,codes,Math.Clamp(hold,30,600)),token);
            }
            return Appearance.Translate("No unambiguous binding for the active game.");
        }
        finally { Volatile.Write(ref busy,0); }
    }

    public async Task<string> Trigger(DesktopBuild profile, DesktopBinding selected, CancellationToken token)
    {
        if (!DashboardServer.IsDashboardAction(selected.Id)) return Appearance.Translate("Action unavailable.");
        if (Interlocked.Exchange(ref busy, 1) != 0) return Appearance.Translate("Another control is in progress.");
        try
        {
            if (last.HasValue && Stopwatch.GetElapsedTime(last.Value).TotalMilliseconds < 120) return Appearance.Translate("Try again in a moment.");
            last = Stopwatch.GetTimestamp();
            var actions = await client.GetFromJsonAsync<Actions>("api/actions/dash", token);
            if (actions?.Game == null) return Appearance.Translate("Unable to check game actions.");
            int hold = selected.Mode == "hold" ? 600 : 60;
            if (actions.Game.Contains(selected.Id))
            {
                // A failed RPC may already have taken effect. Never retry it as a keystroke.
                using var response = await client.PostAsJsonAsync("api/action",
                    new { action = selected.Id, hold = actions.Holdable.Contains(selected.Id) ? hold : (int?)null }, token);
                response.EnsureSuccessStatusCode();
                var result = await response.Content.ReadFromJsonAsync<Result>(token);
                return result?.Ok == true ? Appearance.Translate("Sent via game telemetry.") :
                    string.IsNullOrWhiteSpace(result?.Message) ? Appearance.Translate("Game declined the action.") : result.Message;
            }

            var link = await client.GetFromJsonAsync<Link>("api/telemetry/link", token);
            if (link?.Host is not ("" or "127.0.0.1" or "localhost" or "::1"))
                return Appearance.Translate("Keyboard fallback is only available for a local game.");
            if (profile.Executable == null) return Appearance.Translate("No local game detected.");
            var builds = await client.GetFromJsonAsync<DesktopBuild[]>("api/desktop/binds", token);
            var build = builds?.FirstOrDefault(b => b.Build == profile.Build && b.Executable == profile.Executable);
            var action = build?.Actions.FirstOrDefault(b => b.Id == selected.Id);
            if (action == null || action.Keys != selected.Keys || action.Mode != selected.Mode || build!.Saved != profile.Saved)
                return Appearance.Translate("Bindings changed. Refresh before sending.");
            if (action.Clash.Length > 0) return Appearance.Translate("Resolve the keyboard conflict first.");
            if (GameKeyboard.Parse(action.Keys) is not { } codes) return Appearance.Translate("No supported keyboard binding.");
            token.ThrowIfCancellationRequested();
            return await Task.Run(() => keyboard(profile.Executable, codes, hold), token) ?? Appearance.Translate("Sent to Star Citizen.");
        }
        finally { Volatile.Write(ref busy, 0); }
    }
}
