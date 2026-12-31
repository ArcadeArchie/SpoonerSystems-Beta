namespace SpoonerSystems.Desktop;

internal sealed record Leg3D(Site From, Site To, Km Start, Km End, string Mode, double Seconds)
{
    internal double Length => Mode == "Gate" ? 0 : (End - Start).Length;
    public string Title => $"{Mode}   ·   {To.Name}";
    public string Detail => $"{From.Name}   /   {(Mode == "Gate" ? To.Context : Km.Distance(Length))}   ·   {NavigationRoute.Duration(Seconds)}";
}

internal sealed record NavigationRoute(Leg3D[] Legs, double At)
{
    internal double Distance => Legs.Sum(l => l.Length);
    internal double Seconds => Legs.Sum(l => l.Seconds);
    internal static string Duration(double seconds) => seconds >= 3600 ? $"{(int)seconds / 3600}h {(int)seconds / 60 % 60}m" :
        seconds >= 60 ? $"{(int)seconds / 60}m {(int)seconds % 60:00}s" : $"{seconds:0}s";

    internal static NavigationRoute? Plot(Site start, IEnumerable<Site> stops, Drive drive, double at)
    {
        var legs = new List<Leg3D>();
        bool AddSystem(Site a, Site b)
        {
            if (a.Id == b.Id) return true;
            var path = Path(a, b, at);
            if (path == null) return false;
            for (int i = 1; i < path.Length; i++)
            {
                var (from, x) = path[i-1];
                var (to, y) = path[i];
                var km = (y - x).Length;
                bool fly = km < 150 || from.Id == "climb:" + to.Id || to.Id == "climb:" + from.Id;
                double seconds = fly ? Math.Max(20, km / .9) :
                    drive.Seconds(km) + (legs.LastOrDefault()?.Mode == "QT" ? drive.Cool : 0);
                legs.Add(new(from, to, x, y, fly ? "Fly" : "QT", seconds));
            }
            return true;
        }

        foreach (var target in stops)
        {
            if (start.SystemId != target.SystemId)
            {
                var exit = StarAtlas.Places.FirstOrDefault(p => p.SystemId == start.SystemId && p.To == target.SystemId);
                var entry = StarAtlas.Places.FirstOrDefault(p => p.SystemId == target.SystemId && p.To == start.SystemId);
                if (exit == null || entry == null || !AddSystem(start, exit)) return null;
                legs.Add(new(exit, entry, exit.Position, entry.Position, "Gate", 90));
                start = entry;
            }
            if (!AddSystem(start, target)) return null;
            start = target;
        }
        return new(legs.ToArray(), at);
    }

    internal static double Clearance(Km a, Km b, Km center)
    {
        var v = b - a;
        var t = Math.Clamp((center - a).Dot(v) / Math.Max(1e-12, v.Dot(v)), 0, 1);
        return (a + v * t - center).Length;
    }

    private static (Site Site, Km Point)[]? Path(Site a, Site b, double at)
    {
        var bodies = StarAtlas.Bodies.Where(p => p.SystemId == a.SystemId).ToArray();
        // A named planet denotes its approach, never a jump into the core.
        Km Endpoint(Site endpoint, Site other)
        {
            var p = endpoint.Global(at);
            if (endpoint.IsBody) return p + (other.Global(at) - p).Unit * (endpoint.Radius * 1.5);
            if (endpoint.Local)
            {
                var body = StarAtlas.Index[endpoint.Frame];
                if (endpoint.Position.Length < body.Radius)
                    return body.Position + (p - body.Position).Unit * body.Radius;
            }
            return p;
        }
        var start = Endpoint(a, b);
        var end = Endpoint(b, a);
        var sun = a.SystemId == "stanton" ? 700000 : 600000;
        bool Clear(Km x, Km y)
        {
            if (Clearance(x, y, default) < sun) return false;
            foreach (var planet in bodies)
                if (Clearance(x, y, planet.Position) < planet.Radius - .001) return false;
            return true;
        }
        if (Clear(start, end)) return [(a, start), (b, end)];

        // Visibility graph over orbital markers and system waypoints. The
        // small radial climb covers surface sites between three OM horizons.
        var candidates = new List<(Site Site, Km Point)> { (a, start), (b, end) };
        foreach (var planet in bodies)
        {
            if (planet.Id != a.Body && planet.Id != b.Body && Clearance(start, end, planet.Position) > planet.Radius * 2) continue;
            for (int n = 1; n <= 6; n++)
            {
                var om = StarAtlas.Index[$"{planet.Id}_OM{n}"];
                if (om.Id != a.Id && om.Id != b.Id) candidates.Add((om, om.Global(at)));
            }
        }
        if (Clearance(start, end, default) < sun * 1.1)
            foreach (var waypoint in StarAtlas.Places.Where(s => s.SystemId == a.SystemId && !s.Local && !s.Minor &&
                s.Kind is "station" or "gate" && s.Id != a.Id && s.Id != b.Id))
                candidates.Add((waypoint, waypoint.Position));
        foreach (var site in new[] { a, b })
        {
            if (!site.Local) continue;
            var planet = StarAtlas.Index[site.Frame];
            if (site.Position.Length > planet.Radius * 1.05) continue;
            var climb = new Site("climb:" + site.Id, "Above " + site.Name, "climb", site.SystemId, site.Frame,
                site.Position.Unit * (planet.Radius * 1.055));
            candidates.Add((climb, climb.Global(at)));
        }
        var best = Enumerable.Repeat(double.PositiveInfinity, candidates.Count).ToArray();
        var prev = new int[candidates.Count];
        var queue = new PriorityQueue<int, double>();
        best[0] = 0;
        queue.Enqueue(0, 0);
        while (queue.TryDequeue(out var i, out var cost))
        {
            if (cost > best[i]) continue;
            if (i == 1)
            {
                var path = new List<(Site, Km)>();
                for (; i != 0; i = prev[i]) path.Add(candidates[i]);
                path.Add(candidates[0]);
                path.Reverse();
                return path.ToArray();
            }
            for (int j = 1; j < candidates.Count; j++)
            {
                var x = candidates[i].Point;
                var y = candidates[j].Point;
                var left = candidates[i].Site;
                var right = candidates[j].Site;
                // A manual climb is a fallback, never an intermediate QT destination.
                if (right.Kind == "climb" && right.Id == "climb:" + a.Id && i != 0 ||
                    left.Kind == "climb" && left.Id == "climb:" + b.Id && j != 1) continue;
                double next = cost + (x-y).Length + (right.Kind == "climb" ? 100000 : 1);
                if (next >= best[j] || !Clear(x, y)) continue;
                best[j] = next;
                prev[j] = i;
                queue.Enqueue(j, next);
            }
        }
        return null;
    }
}
