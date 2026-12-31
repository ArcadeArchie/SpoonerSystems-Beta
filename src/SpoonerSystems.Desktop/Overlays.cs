using System.Drawing;
using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal sealed record OverlayOptions
{
    public bool Notices { get; init; } = true;
    public bool Mining { get; init; } = true;
    public bool Guide { get; init; } = true;
    public bool Spot { get; init; }
    public bool Inputs { get; init; }
    public bool Always { get; init; }
    public bool Service { get; init; }
    public int Size { get; init; } = 1;
    public int ScanSize { get; init; } = 1;
    public int InputSize { get; init; } = 1;
    public int ScanX { get; init; } = 50;
    public int ScanY { get; init; } = 8;
    public int InputX { get; init; } = 50;
    public int InputY { get; init; } = 88;
    public int ScanBackground { get; init; } = 95;
    public int InputBackground { get; init; } = 55;
}

// A recent ATC contact while landed supersedes the fallback at takeoff.
internal sealed class ServiceReminder
{
    private long lastContact;
    private double armistice = double.NegativeInfinity;
    private double? stopped;
    private bool shown;
    private string? ship;

    internal bool Update(Snapshot frame, double now)
    {
        if (frame.Live?.Actor?.Armistice == true) armistice = now;
        var vehicle = frame.Live?.Vehicle;
        if (ship != vehicle?.ClassName || vehicle is not { Type:"spaceship", Flight.Landed:not null })
        {
            stopped = null;
            ship = vehicle?.ClassName;
        }
        if (vehicle is not { Type:"spaceship", Flight.Landed:bool landed }) return false;
        var atc = frame.AtcAt ?? 0;
        bool contact = atc > lastContact && now-atc is >= 0 and < 20;
        lastContact = Math.Max(atc,lastContact);
        if (!landed)
        {
            bool remind = !shown && stopped is double start && now-start >= 5 && armistice >= start-600;
            stopped = null;
            return remind;
        }
        if (stopped == null) { stopped = now; shown = false; }
        if (!contact || shown) return false;
        shown = true;
        return true;
    }
}

internal enum Layer { Notice, Scan, Guide, Inputs, Pin }
internal record Card(string Label, string Title, string Detail, string Extra = "", int Accent = 0x62daf7,
    double? Angle = null, FlightInputs? Controls = null);
internal record Placard(Layer Layer, Card Card, Rectangle Bounds, float Scale, int Background, byte Opacity);
internal record Guidance(Card Card, double? Elevation = null, double Pitch = 0)
{
    internal static Guidance? From(Site? here, Site? target, Flight? flight, double now, bool fresh)
    {
        if (target == null || here == null) return null;
        if (target.SystemId != here.SystemId)
            return new(new Card("MARKER   /   CHANGE SYSTEM", target.Name, target.Context + "   ·   " + StarAtlas.Title(target.SystemId)));
        var delta = target.Global(now) - here.Global(now);
        var distance = Km.Distance(delta.Length);
        if (!fresh || here.Kind != "fix" || !here.Local || target.Frame != here.Frame)
            return new(new Card("MARKER   /   " + target.Context.ToUpperInvariant(), target.Name,
                $"{distance}   ·   " + (fresh && here.Kind == "fix" ? "Direct distance" : "Approximate · refresh position")));
        var up = here.Position.Unit;
        var east = new Km(-up.Y,up.X,0).Unit;
        var north = up.Cross(east);
        var to = target.Position - here.Position;
        if (to.Length < .005) return new(new Card("MARKER   /   ARRIVED", target.Name, distance));
        if (east.Length == 0) return new(new Card("MARKER", target.Name, distance));
        var heading = (Math.Atan2(to.Dot(east),to.Dot(north))*180/Math.PI + 360) % 360;
        double? turn = flight?.Heading is double h ? Math.IEEERemainder(heading-h,360) : null;
        string steer = turn is not double a ? "" : Math.Abs(a) < 2 ? "   ·   Ahead" :
            $"   ·   {(a > 0 ? "Right" : "Left")} {Math.Abs(a):0}°";
        var elevation = Math.Asin(Math.Clamp(to.Unit.Dot(up),-1,1))*180/Math.PI;
        // Telemetry has no camera attitude. Approximate pitch with the flight path.
        double pitch = flight is { Speed: > 5, Vsi: double climb }
            ? Math.Asin(Math.Clamp(climb / flight.Speed.Value,-1,1))*180/Math.PI : 0;
        return new(new Card("MARKER   /   " + target.Context.ToUpperInvariant(),target.Name,
            $"{distance}   ·   {Math.Round(heading)%360:000}°{steer}",Angle: turn), elevation, pitch);
    }

    internal Point? Project(Rectangle area, double fov)
    {
        if (Card.Angle is not double angle || Math.Abs(angle) > 85 || Elevation is not double elevation) return null;
        const double rad = Math.PI / 180;
        double a = angle*rad, e = elevation*rad, p = Pitch*rad;
        var focal = area.Height / 2d / Math.Tan(Math.Clamp(fov,40,140)*rad/2);
        double x = Math.Cos(e)*Math.Sin(a), y = Math.Sin(e)*Math.Cos(p)-Math.Cos(e)*Math.Cos(a)*Math.Sin(p);
        double z = Math.Cos(e)*Math.Cos(a)*Math.Cos(p)+Math.Sin(e)*Math.Sin(p);
        if (z < .12) return null;
        double sx = area.Width/2d + focal*x/z, sy = area.Height/2d - focal*y/z;
        if (sx < 0 || sx > area.Width || !double.IsFinite(sx+sy)) return null;
        return new(area.Left+(int)sx,area.Top+(int)Math.Clamp(sy,area.Height*.09,area.Height*.93));
    }
}

internal sealed class Overlays
{
    private record Alert(string Id, Card Card, long Start, long End);
    private readonly Dictionary<Layer,Alert> alerts = [];
    internal OverlayOptions Options { get; set; } = new();
    internal Guidance? Route { get; set; }
    internal FlightInputs? Inputs { get; set; }
    internal long PreviewUntil { get; set; }
    internal bool Active => alerts.Count > 0 || Route != null || Inputs != null || PreviewUntil > Environment.TickCount64;
    internal void Clear(Layer layer) => alerts.Remove(layer);
    internal void Show(Layer layer, Card card, int ms, string id = "", long? at = null)
    {
        var now = at ?? Environment.TickCount64;
        long start = alerts.TryGetValue(layer,out var old) && old.Card == card && old.End > now ? old.Start : now;
        alerts[layer] = new(id,card,start,now+ms);
    }

    internal void Social(JsonElement msg, long now)
    {
        if (!Options.Notices || msg.ValueKind != JsonValueKind.Object) return;
        string Field(string key, int max)
        {
            var s = msg.Str(key).ReplaceLineEndings(" ").Trim();
            return s[..Math.Min(max,s.Length)];
        }
        var id = Field("id",64);
        if (id == "") return;
        if (Field("type",16) == "overlay-done")
        {
            if (alerts.GetValueOrDefault(Layer.Notice)?.Id == id) Clear(Layer.Notice);
            return;
        }
        string title = Field("title",40), name = Field("name",32), what = Field("what",80);
        if (Field("type",16) != "overlay" || title == "" || name == "" && what == "") return;
        int color = Field("kind",20) switch { "medical" => 0xff7581, "fight" => 0xffad55, _ => 0x62daf7 };
        var secs = msg.Field("secs").Num();
        Show(Layer.Notice,new(title.ToUpperInvariant()+(Field("origin",12)=="native" ? "   /   SOCIAL" : "   /   WEB DASHBOARD"), name,what, Field("place",90),color),
            (int)(1000*Math.Clamp(secs <= 0 ? 20 : secs,3,60)),id,now);
    }

    internal List<Placard> Compose(Rectangle area, long now, double fov = 90)
    {
        var result = new List<Placard>();
        var o = Options;
        foreach (var key in alerts.Keys.ToArray()) if (now >= alerts[key].End) alerts.Remove(key);
        if (area.Width < 320 || area.Height < 200) return result;
        void Add(Layer layer, Card card, int width, int height, int size, int bg, int x, int? y, double opacity = 1, Point? pin = null)
        {
            float s = Math.Min(Math.Min(area.Width/(width+20f),area.Height/height),
                Math.Clamp(area.Height/1080f,.8f,2.5f)*(size == 0 ? .8f : size == 2 ? 1.3f : 1f));
            int w = (int)Math.Ceiling(width*s), h = (int)Math.Ceiling(height*s);
            int left = (pin?.X ?? area.Left + (int)(area.Width*(x/100d))) - w/2;
            int top = pin?.Y-h ?? (y.HasValue ? area.Top+(int)(area.Height*(y.Value/100d))-h/2 : area.Top+(int)(28*s));
            var box = new Rectangle(Math.Clamp(left,area.Left,area.Right-w), Math.Clamp(top,area.Top,area.Bottom-h),w,h);
            foreach (var other in result.OrderBy(p=>p.Bounds.Top))
            {
                if (!other.Bounds.IntersectsWith(box)) continue;
                if (pin != null) return;
                box.Y = other.Bounds.Bottom + (int)(9*s);
            }
            if (!area.Contains(box)) return;
            result.Add(new(layer,card,box,s,bg,(byte)Math.Clamp(opacity*255,0,255)));
        }

        if (now < PreviewUntil)
        {
            Add(Layer.Notice,new("REFINERY   /   READY","Levski","1 order ready for collection",Accent:0x72e7ae),540,102,o.Size,92,50,null);
            Add(Layer.Scan,new("MINING SCAN   /   9,555 RS","Stileron","3 rocks   ·   Legendary",Accent:0xffbc68),370,94,o.ScanSize,o.ScanBackground,o.ScanX,o.ScanY);
            Add(Layer.Guide,new("MARKER   /   DAYMAR","South ridge","1.8 km   ·   062°   ·   Right 25°",Angle:25),430,94,o.Size,90,50,null);
            Add(Layer.Inputs,new("","","",Controls:new(.4,.8,-.25,.25,-.6,.15,true)),520,84,o.InputSize,o.InputBackground,o.InputX,o.InputY);
            Add(Layer.Pin,new("","1.8 km",""),112,78,o.Size,0,0,null,pin:new(area.Left+area.Width*2/3,area.Top+area.Height*2/3));
            return result;
        }
        double Fade(Alert a, double tail) => Math.Min((now-a.Start)/150d,(a.End-now)/tail);
        if (o.Notices && alerts.TryGetValue(Layer.Notice,out var banner))
            Add(Layer.Notice,banner.Card,570,banner.Card.Extra == "" ? 102 : 132,o.Size,92,50,null,Fade(banner,3000));
        if (o.Mining && alerts.TryGetValue(Layer.Scan,out var scan))
            Add(Layer.Scan,scan.Card,390,94,o.ScanSize,o.ScanBackground,o.ScanX,o.ScanY,Fade(scan,250));
        if (o.Guide && Route != null) Add(Layer.Guide,Route.Card,440,94,o.Size,90,50,null);
        if (o.Inputs && Inputs != null)
            Add(Layer.Inputs,new("","","",Controls:Inputs),520,84,o.InputSize,o.InputBackground,o.InputX,o.InputY);
        if (o.Guide && Route?.Project(area,fov) is Point point)
            Add(Layer.Pin,new("",Route.Card.Detail.Split('·')[0].Trim(),""),112,78,o.Size,0,0,null,pin:point);
        return result;
    }
}

