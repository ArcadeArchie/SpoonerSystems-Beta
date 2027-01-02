using System.Net.Http.Json;
using System.Text.Json;

namespace SpoonerSystems.Desktop;

public sealed partial class MainWindow
{
    internal async Task<string> LocationCheck() =>
        await RequestLocation() ?? Appearance.Translate("Waiting for coordinates from the game.");

    internal async Task<string?> RequestLocation()
    {
        if (!CanSend || Profile?.Executable is not string exe || !OperatingSystem.IsWindows()) return Appearance.Translate("A local game is required.");
        sendingKeys = true;
        bool first = true;
        try
        {
            var link = await client.GetFromJsonAsync<Link>("api/telemetry/link", Stop);
            if (link?.Host is not ("" or "127.0.0.1" or "localhost" or "::1")) return Appearance.Translate("Location check requires local telemetry.");
            foreach (var key in new[] { "enter", "slash" }.Concat("showlocation".Select(c => c.ToString())).Append("enter"))
            {
                if (Stop.IsCancellationRequested) return Appearance.Translate("Cancelled");
                var error = await Task.Run(() => GameKeyboard.Send(exe, GameKeyboard.Parse(key)!, 30, first));
                if (error != null) return error;
                await Task.Delay(first ? 220 : 20);
                first = false;
            }
            return null;
        }
        catch (Exception ex) when (IsRequestError(ex)) { return Appearance.Translate("Could not verify local telemetry."); }
        finally { sendingKeys = false; }
    }
}

public sealed partial class NavigationView
{
    private bool optimizing;
    private void SetupReporting()
    {
        Site? reviewed = null;
        MissingName.TextChanged += (_, _) => { SubmitPlace.IsVisible = false; PlacePreview.Text = ""; };
        PreviewPlace.Click += (_, _) =>
        {
            reviewed = Scene.Pilot;
            SubmitPlace.IsVisible = reviewed?.Kind == "fix" && !string.IsNullOrWhiteSpace(MissingName.Text);
            PlacePreview.Text = SubmitPlace.IsVisible ? $"{MissingName.Text} · {reviewed!.Context} · {reviewed.Position.X:N3}, {reviewed.Position.Y:N3}, {reviewed.Position.Z:N3} km" : Appearance.Translate("Enter a name and use Location check for a fresh fix.");
        };
        SubmitPlace.Click += async (_, _) =>
        {
            SubmitPlace.IsVisible = false;
            if (reviewed == null || reviewed != Scene.Pilot) { PlacePreview.Text = Appearance.Translate("Location changed. Review again."); return; }
            try { await owner.Preferences.relay.ReportPlace(reviewed, MissingName.Text!.Trim()); PlacePreview.Text = Appearance.Translate("Report submitted."); }
            catch (Exception e) when (NetworkError(e)) { PlacePreview.Text = e.Message; }
        };
    }
    private Site[] partySites = [];
    private string[] partyRecipients = [];
    internal static string[] Recipients(JsonElement doc,string? self,string? memberId) =>
        doc.Rows("members").Where(m=>m.Str("id")!=memberId).Select(m=>m.Str("fid"))
            .Where(id=>id.Length>0 && id!=self).Distinct().ToArray();
    internal static Site? PartyLocation(JsonElement member)
    {
        if (member.Field("off").ValueKind == JsonValueKind.True) return null;
        var state = member.Field("state");
        return state.Rows("loc").Reverse().Select(x => StarAtlas.Resolve(x.ToString().TrimStart('#'), state.Str("sys") is { Length: > 0 } sys ? sys : null))
            .FirstOrDefault(p => p != null);
    }
    internal void SetParty(JsonElement doc)
    {
        var relay=owner.Preferences.relay;
        partyRecipients=Recipients(doc,relay.Self,relay.MemberId);
        SendPartyPoint.IsEnabled=partyRecipients.Length>0;
        SendPartyPoint.Content=Appearance.Translate("Send marker to party")+" ("+partyRecipients.Length+")";
        partySites = doc.Rows("members").Select(m => (member: m, site: PartyLocation(m))).Where(p => p.site != null)
            .Select(p => p.site! with
            {
                Id = "party:" + p.member.Str("id"),
                Name = p.member.Str("name") + " · " + p.site.Name,
                Kind = "party",
                Note = p.member.Field("state").Str("ship") + "   " + p.member.Field("state").Str("shard")
            }).ToArray();
        Scene.Pins = [.. markers, .. missions, .. partySites];
        Scene.InvalidateVisual();
        if (mode == 6) Refresh();
    }
    internal void OpenParty(Site place)
    {
        owner.MapPage.IsVisible = owner.MapPage.IsSelected = true;
        Follow.IsChecked = false;
        Mode.SelectedIndex = 6;
        Select(place); Center(place);
    }
    internal static Site[] Faster(Site origin, Site[] visits, Drive drive, double now)
    {
        var cache = new Dictionary<(string, string), double>();
        double Cost(Site a, Site b)
        {
            if (!cache.TryGetValue((a.Id, b.Id), out var t))
                cache[(a.Id, b.Id)] = t = NavigationRoute.Plot(a, [b], drive, now)?.Seconds ?? double.PositiveInfinity;
            return t;
        }
        double Time(Site[] order) => order.Prepend(origin).Zip(order, Cost).Sum();
        var pool = visits.ToList();
        var result = new List<Site>();
        var here = origin;
        while (pool.Count > 0)
        {
            var next = pool.MinBy(p => Cost(here, p))!;
            pool.Remove(next); result.Add(next); here = next;
        }
        var best = result.ToArray();
        var time = Time(best);
        for (int i = 0; i < best.Length; i++)
            for (int j = i + 1; j < best.Length; j++)
            {
                Array.Reverse(best, i, j - i + 1);
                var candidate = Time(best);
                if (candidate < time) time = candidate;
                else Array.Reverse(best, i, j - i + 1);
            }
        return time < Time(visits) ? best : visits;
    }
    private async Task OptimizeStops()
    {
        if (optimizing || start is not { } origin || stops.Count is < 2 or > 24) return;
        var visits = stops.ToArray();
        var drive = Drive;
        var now = Now;
        Optimize.IsEnabled = false;
        optimizing = true;
        Site[] result;
        try { result = await Task.Run(() => Faster(origin, visits, drive, now)); }
        finally { optimizing = false; }
        if (stops.SequenceEqual(visits) && Drive == drive && start is { } current &&
            NavigationRoute.Plot(current, result, drive, Now) is { } improved && improved.Seconds < (Scene.Route?.Seconds ?? double.PositiveInfinity))
        {
            stops.Clear(); stops.AddRange(result);
            Recalculate();
            Status.Text = Appearance.Translate("Reordered by travel time. Verify pickup and delivery order.");
        }
        else Status.Text = Appearance.Translate("No faster route found for the current stops.");
        Optimize.IsEnabled = stops.Count is >= 2 and <= 24;
    }
}
