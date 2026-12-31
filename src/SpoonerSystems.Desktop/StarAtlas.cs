using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop;

// Keep system coordinates in double precision. A float at 50 Gm loses kilometres.
internal readonly record struct Km(double X, double Y, double Z)
{
    internal static Km Read(JsonElement p) => new(p[0].Num(), p[1].Num(), p[2].Num());
    internal double Length => Math.Sqrt(Dot(this));
    internal Km Unit => Length > 0 ? this * (1 / Length) : default;
    internal double Dot(Km b) => X * b.X + Y * b.Y + Z * b.Z;
    internal Km Cross(Km b) => new(Y*b.Z-Z*b.Y, Z*b.X-X*b.Z, X*b.Y-Y*b.X);
    internal Km Turn(double angle) => new(X*Math.Cos(angle)-Y*Math.Sin(angle), X*Math.Sin(angle)+Y*Math.Cos(angle), Z);
    public static Km operator +(Km a, Km b) => new(a.X+b.X, a.Y+b.Y, a.Z+b.Z);
    public static Km operator -(Km a, Km b) => new(a.X-b.X, a.Y-b.Y, a.Z-b.Z);
    public static Km operator *(Km a, double s) => new(a.X*s, a.Y*s, a.Z*s);
    internal static string Distance(double km) => km >= 1e6 ? $"{km/1e6:0.###} Gm" :
        km < 1 ? $"{km*1000:N0} m" : $"{km:N1} km";
}

internal sealed record Drive(string Name, int Size, double Kms, double Spool, double Cool, double A1, double A2)
{
    public override string ToString() => $"S{Size}   ·   {Name}";
    internal double Seconds(double km)
    {
        double accel = (A1 + A2) / 2;
        return Spool + (km < Kms*Kms/accel ? 2*Math.Sqrt(km/accel) : km/Kms + Kms/accel);
    }
}

internal sealed record Spin(double Radius, double Hours, double Phase)
{
    // Body radii, sidereal periods and reference phases in the bundled 0.2.11 map_orbit table.
    internal static Spin Of(string id, double radius) => id switch
    {
        "Pyro1" => new(411.7, 2.42, 342.024),
        "Pyro2" => new(529.5, 3.11, 173.951),
        "Pyro3" => new(413.9, 5.03, 194.822),
        "Pyro4" => new(321.4, 4.09, 198.548),
        "Pyro5" => new(7812.3, 5.1, 255.394),
        "Pyro5a" => new(393.17, 3.44, 335.794),
        "Pyro5b" => new(365.81, 3.42, 315.865),
        "Pyro5c" => new(431, 2.37, 312.525),
        "Pyro5d" => new(392.24, 5.08, 349.722),
        "Pyro5f" => new(452.83, 5.16, 125.782),
        "Pyro6" => new(285, 2.87, 121.41),
        "Stanton1" => new(1e3, 2.48, 27.369),
        "Stanton1a" => new(344.5, 5.51, 293.738),
        "Stanton1b" => new(274, 2.6, 198.981),
        "Stanton1c" => new(340.83, 1.94, 117.217),
        "Stanton1d" => new(325, 4.85, 143.818),
        "Stanton2" => new(7450.01, 5.1, 152.361),
        "Stanton2a" => new(260, 4.45, 300.531),
        "Stanton2b" => new(295, 2.48, 27.369),
        "Stanton2c" => new(313, 1.82, 269.64),
        "Stanton3" => new(800, 3.11, 88.718),
        "Stanton3a" => new(223, 6.43, 85.383),
        "Stanton3b" => new(283, 6.32, 294.841),
        "Stanton4" => new(1e3, 4.12, 131.621),
        "Stanton4a" => new(240, 4.59, 114.335),
        "Stanton4b" => new(337.17, 3.25, 285.42),
        "Stanton4c" => new(213, 4.28, 72.554),
        "Nyx1" => new(1000, 2.48, 126.1993),
        _ => new(radius, 0, 0)
    };

    internal double Angle(string id, double unix)
    {
        if (Hours == 0) return 0;
        var deg = id == "Nyx1" ? Phase + (unix - 1797956859) / (Hours*10) :
            Phase + 90 + (id.StartsWith("Pyro") ? -85.22993 : 0) + (unix - 1577836800) / (Hours*10);
        return (deg % 360) * Math.PI / 180;
    }
}

internal sealed record Site(string Id, string Name, string Kind, string SystemId, string Frame, Km Position,
    string Services = "", string To = "", double Radius = 0, bool Minor = false, string Note = "")
{
    internal bool IsBody => Kind is "planet" or "moon";
    internal bool Local => Frame != SystemId;
    internal string Body => IsBody ? Id : Local ? Frame : "";
    internal string Context => Local ? StarAtlas.Index[Frame].Name : StarAtlas.Title(SystemId);
    internal string Label => Kind == "lz" ? "Landing zone" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Kind);
    internal string Search { get; } = StarAtlas.Key($"{Name} {Id} {Kind} {Services} {Note}");
    public override string ToString() => Name;

    internal Km Global(double unix) => Local ? StarAtlas.Index[Frame].Position + Position.Turn(StarAtlas.Angle(Frame, unix)) : Position;
    internal double DistanceTo(Site other, double unix) => SystemId == other.SystemId ?
        (Global(unix) - other.Global(unix)).Length : double.PositiveInfinity;
    internal string Coordinates => !Local ? "" :
        $"{Math.Asin(Math.Clamp(Position.Unit.Z, -1, 1))*180/Math.PI:0.000}° lat   ·   {Math.Atan2(Position.Y, Position.X)*180/Math.PI:0.000}° lon";

    internal string CourseTo(Site other)
    {
        if (!Local || Frame != other.Frame || !other.Local) return "";
        var here = Position.Unit;
        var there = other.Position.Unit;
        var east = new Km(-here.Y, here.X, 0).Unit;
        var north = here.Cross(east);
        var surface = Math.Acos(Math.Clamp(here.Dot(there), -1, 1)) * StarAtlas.Index[Frame].Radius;
        if (east.Length == 0 || surface < .001) return "";
        var heading = Math.Atan2(there.Dot(east), there.Dot(north)) * 180/Math.PI;
        return $"{(int)Math.Round(heading + 360) % 360:000}°   ·   {Km.Distance(surface)} surface";
    }
}

internal static class StarAtlas
{
    internal static readonly string[] Systems = ["stanton", "pyro", "nyx"];
    internal static readonly string[] Services = ["fuel", "garage", "clinic", "refinery", "guns", "armor", "parts", "clothes",
        "food", "trade", "rent", "ships", "hospital", "dock", "load"];
    internal static readonly string[] ServiceNames = ["Fuel & repair", "Garage", "Medical", "Refinery", "Weapons", "Armor", "Ship parts",
        "Clothes", "Food", "Cargo trade", "Ship rental", "Ship sales", "Hospital", "Docking", "Loading dock"];
    internal static readonly Drive[] Drives;
    internal static readonly Site[] Places, Bodies;
    internal static readonly Dictionary<string, Site> Index;
    private static readonly Dictionary<string, List<Site>> names = [];
    private static readonly Dictionary<string, Spin> spins = [];
    internal static readonly Km[] Axes = [new(0,0,1), new(0,0,-1), new(0,1,0), new(0,-1,0), new(1,0,0), new(-1,0,0)];

    static StarAtlas()
    {
        var data = BundledTables.Read("map_data").Field("MAP");
        Drives = data.Field("drives").Deserialize<Drive[]>(JsonSerializerOptions.Web)!;
        var places = new List<Site>();
        foreach (var row in data.Rows("places"))
        {
            var id = row.Str("id");
            string system = row.Str("sys"), kind = row.Str("kind");
            var local = row.Field("km").ValueKind == JsonValueKind.Array;
            var pos = local ? Km.Read(row.Field("km")) : Center(id, Km.Read(row.Field("gm")));
            var spin = Spin.Of(id, row.Field("r").Num());
            if (kind is "moon" or "planet") spins[id] = spin;
            var site = new Site(id, row.Str("name"), kind, system, local ? row.Str("parent") : system, pos,
                (row.Str("sv") + " " + row.Str("seen")).Trim(), row.Str("to"), spin.Radius,
                row.Field("hid").Num() > 0 || row.Field("rock").Num() > 0 || row.Field("comm").Num() > 0,
                string.Join("   ·   ", new[] { row.Str("what"), row.Str("by"), row.Field("unsure").Num() > 0 ? "Approximate" : "" }.Where(s => s != "")));
            places.Add(site);
            Alias(site.Name, site);
            Alias(site.Id, site);
            foreach (var lid in row.Rows("lid")) Alias(lid.ToString(), site);
            if (site.Name.EndsWith(" Station")) Alias(site.Name[..^8], site);
            if (Regex.Match(site.Name, @"^(?:HUR|ARC|CRU|MIC)-L\d") is { Success: true } match) Alias(match.Value, site);
            if (kind == "gate") Alias(site.To + " jump point", site);
            if (kind == "gate") Alias(system + " - " + site.To + " jump point", site);
        }
        Bodies = places.Where(p => p.IsBody).ToArray();
        foreach (var body in Bodies)
        {
            var orbit = body.Id == "Stanton2" ? 10651 : body.Radius * 1.4266 + 10.2;
            for (int i = 0; i < 6; i++)
                places.Add(new($"{body.Id}_OM{i+1}", $"OM-{i+1}", "orbital", body.SystemId, body.Id, Axes[i] * orbit));
        }
        Places = places.ToArray();
        Index = Places.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, id) in new Dictionary<string, string>
        {
            ["Lorville City"] = "Stanton1_Lorville", ["Teasa Spaceport"] = "Stanton1_Lorville",
            ["August Dunlow Spaceport"] = "Stanton2_Orison", ["Nyx - Castra jump point"] = "RR_JP_NyxCastra",
            ["Pyro II"] = "Pyro2", ["Pyro III"] = "Pyro3", ["Pyro VI"] = "Pyro6",
            ["Riker Memorial Spaceport"] = "Stanton3_Area18", ["NB Int. Spaceport"] = "Stanton4_NewBabbage",
            ["Green Imperial Housing Exchange"] = "GrimHEX", ["Grimhex OC"] = "GrimHEX",
            ["Levski All"] = "Nyx_Levski", ["Orison Loc"] = "Stanton2_Orison", ["NewBabbage Loc"] = "Stanton4_NewBabbage",
            ["Area18 City ObjectContainer"] = "Stanton3_Area18", ["ObjectContainer Lorville City"] = "Stanton1_Lorville"
        }) if (Index.TryGetValue(id, out var site)) Alias(key, site);
    }

    // Same station corrections as map_route. The catalogue otherwise places these at their Lagrange centres.
    private static Km Center(string id, Km gm) => id switch
    {
        "RR_CRU_L1" => new Km(-17.068735906, -2.399476549, -19812e-9) * 1e6,
        "RR_ARC_L1" => new Km(16.72922008, -19.94204777, .00223971) * 1e6,
        "RR_ARC_L2" => new Km(20.451005736, -24.368052951, -29408e-8) * 1e6,
        "RR_ARC_L3" => new Km(-25.045525306, 14.463256007, -.001891157) * 1e6,
        "RR_ARC_L4" => new Km(28.476141153, 5.018902262, 960509e-9) * 1e6,
        "RR_ARC_L5" => new Km(-9.895751735, -27.175155364, 881759e-9) * 1e6,
        "Nyx1" => new(6469339.219763, -3794425.469167, 0),
        _ => gm * 1e6
    };

    internal static double Angle(string body, double unix) => spins[body].Angle(body, unix);
    internal static string Title(string id) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id);
    internal static string Key(string value) => string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    internal static string? SystemOf(string? name)
    {
        var k = Key(name ?? "");
        return Systems.FirstOrDefault(s => k == s || k == s + "system" || k == s + "solarsystem");
    }
    private static void Alias(string label, Site place)
    {
        string key = Key(label);
        if (!names.TryGetValue(key, out var choices)) names[key] = choices = [];
        if (!choices.Contains(place)) choices.Add(place);
    }

    internal static Site? Resolve(string? label, string? system = null)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        if (label.StartsWith("place:", StringComparison.OrdinalIgnoreCase)) label = label[6..];
        if (Index.TryGetValue(label, out var direct)) return direct;
        var key = Key(label);
        if (names.TryGetValue(key, out var choices))
        {
            if (choices.Count == 1) return choices[0];
            var matches = choices.Where(p => p.SystemId == system).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
        // Market terminals often append a trade desk or city after a dash.
        foreach (var part in label.Split(" - ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (part != label && Resolve(part, system) is { } place) return place;
        return null;
    }

    internal static Site? Locate(Snapshot state, double now)
    {
        var actor = state.Live?.Actor;
        var labels = actor?.Location ?? [];
        var ids = actor?.PlaceIds ?? [];
        var sys = labels.Concat(ids).Select(SystemOf).FirstOrDefault(s => s != null) ?? SystemOf(state.Place?.System);
        Site? match = null;
        for (int i = Math.Max(ids.Length, labels.Length) - 1; i >= 0 && match == null; i--)
            match = Resolve(ids.ElementAtOrDefault(i), sys) ?? Resolve(labels.ElementAtOrDefault(i), sys);
        if (labels.Length + ids.Length == 0)
            match = Resolve(state.Place?.Id, sys) ?? Resolve(state.Place?.Name, sys) ?? Resolve(state.LocAs, sys) ?? Resolve(state.Loc?.ToString(), sys);
        sys = match?.SystemId ?? sys;
        if (sys == null || state.Fix is not { } fix || now - fix.T is < -5 or > 90 || fix.T < state.Hop?.T) return match;
        var km = new Km(fix.X, fix.Y, fix.Z) * .001;
        if (km.Length > 500e6 || km.Length < 1000) return match;
        var parent = Bodies.Where(p => p.SystemId == sys).MinBy(p => (p.Position - km).Length)!;
        var offset = km - parent.Position;
        if (offset.Length < 4 * parent.Radius && offset.Length > .8 * parent.Radius)
            return new("fix", "Location fix", "fix", sys, parent.Id, offset.Turn(-Angle(parent.Id, fix.T)));
        return new("fix", "Location fix", "fix", sys, sys, km);
    }
}
