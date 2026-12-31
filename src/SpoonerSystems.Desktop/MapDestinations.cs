using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop;

internal sealed record SavedPoint(string Id, string B, double[] V, double T, string? Name, string? Note, int? C = null)
{
    internal static SavedPoint Create(Site site, double now, string name, string note)
    {
        var p = site.Local ? site.Position.Turn(StarAtlas.Angle(site.Frame, now)) : site.Position;
        return new(Guid.NewGuid().ToString("N"), site.Frame, [p.X,p.Y,p.Z], now, name, note, 1);
    }

    internal Site? Convert()
    {
        if (V is not { Length: 3 } || string.IsNullOrEmpty(B) || string.IsNullOrEmpty(Id)) return null;
        var pos = new Km(V[0], V[1], V[2]);
        var frame = B;
        var body = StarAtlas.Resolve(B);
        if (body is { IsBody: true })
        {
            frame = body.Id;
            if (frame == "Nyx1" && C != 1) pos += new Km(.780237, -4.530833, 0);
            pos = pos.Turn(-StarAtlas.Angle(frame, T > 1e11 ? T / 1000 : T));
        }
        else if (!StarAtlas.Systems.Contains(frame)) return null;
        return new("mark:" + Id, string.IsNullOrWhiteSpace(Name) ? "Saved marker" : Name, "marker",
            body?.SystemId ?? frame, frame, pos, Note: Note ?? "");
    }
}

internal sealed record MarkerList(string K, long V, string Go, SavedPoint[] Marks, bool Ok);
internal sealed record MapRow(Site Site, string Title, string Detail);
internal sealed record Waypoint(string Name, Site? Place);

internal static class MapDestinations
{
    internal static Waypoint[] ForMission(Mission job, string? system)
    {
        var points = new List<Waypoint>();
        int index = 0;
        foreach (var pin in (job.Pins ?? []).OrderBy(p => p.Do == "pick" ? 0 : p.Do == "drop" ? 2 : 1))
        {
            index++;
            var label = $"{(pin.Do == "pick" ? "Pickup" : pin.Do == "drop" ? "Delivery" : "Objective")} {index}";
            var id = $"mission:{job.Mid}:{index}";
            Site? site = null;
            if (pin.Km is [var x, var y, var z] && StarAtlas.Resolve(pin.B) is { IsBody: true } body)
            {
                var pos = new Km(x,y,z);
                site = new(id, label, "mission", body.SystemId, body.Id, pos, Note: pin.Say ?? job.Title);
            }
            else if (pin.Gm is [var gx, var gy, var gz])
            {
                var pos = new Km(gx,gy,gz)*1e6;
                var closest = StarAtlas.Places.Where(s => !s.Local).MinBy(s => (s.Position-pos).Length)!;
                if ((closest.Position-pos).Length < 50) site = closest;
                else if (system != null)
                    site = new(id, label, "mission", system, system, pos, Note: $"Assumed {StarAtlas.Title(system)}   ·   {job.Title}");
            }
            points.Add(new(label, site));
        }
        if (points.Count > 0) return points.ToArray();

        // Fall back to explicit names in objectives when a contract provides no pins.
        foreach (var step in job.Objectives ?? [])
        {
            foreach (Match match in Regex.Matches(step,
                @"\b(?:from|at|to|near|reach|visit|enter|above|surrounding)\s+(.+?)(?=\s+and\s+(?:deliver|bring|take)\b|\s+to\s+|[:·]|$)",
                RegexOptions.IgnoreCase))
            {
                var name = match.Groups[1].Value.Trim().TrimEnd('.');
                var place = StarAtlas.Resolve(name, system);
                if (place == null && name.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
                    place = StarAtlas.Resolve(name[4..], system);
                if (place == null && Regex.Match(name, @"^(.+?)\s+(?:on|in)\s+(.+)$", RegexOptions.IgnoreCase) is { Success: true } parent)
                {
                    var context = StarAtlas.Resolve(parent.Groups[2].Value, system);
                    var child = StarAtlas.Resolve(parent.Groups[1].Value, context?.SystemId ?? system);
                    if (child != null && child.Body == context?.Id) place = child;
                }
                points.Add(new(name, place));
            }
        }
        return points.ToArray();
    }
}
