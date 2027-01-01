using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace SpoonerSystems.Desktop;

public sealed partial class MapScene
{
    internal const string AllSystems = "verse";
    internal event Action<string>? SystemPicked;
    private readonly List<(Rect Bounds, string Id)> systemHits = [];

    // Dashboard overview coordinates are schematic, unrelated to travel distances.
    private sealed record SystemNode(string Id, Km Center, double[] Rings);
    private Sky SkyFor(string id) => id switch { "pyro" => Pyro, "nyx" => Nyx, _ => Stanton };
    private static readonly SystemNode[] Nodes =
    [
        new("stanton", new(-9,-3,0), [1.3,1.9,2.6,3.4]),
        new("pyro", new(9,-4,1), [1,1.5,2.1,2.9,3.5]),
        new("nyx", new(1.5,10,-.5), [1.7,2.4,3.2])
    ];

    private void DrawSystems(DrawingContext dc, Func<Km, Point> project, double scale)
    {
        foreach (var a in Nodes)
        foreach (var b in Nodes)
        {
            if (string.CompareOrdinal(a.Id,b.Id) >= 0) continue;
            bool routed = Route?.Legs.Any(l => l.Mode == "Gate" &&
                (l.From.SystemId == a.Id && l.To.SystemId == b.Id ||
                 l.From.SystemId == b.Id && l.To.SystemId == a.Id)) == true;
            dc.DrawLine(routed ? Course : new Pen(Muted, 1, DashStyle.Dash), project(a.Center), project(b.Center));
        }

        foreach (var node in Nodes)
        {
            var p = project(node.Center);
            for (int i = 0; i < node.Rings.Length; i++)
            {
                double r = node.Rings[i];
                Point OnRing(double angle) => project(node.Center + new Km(r*Math.Cos(angle), r*Math.Sin(angle), 0));
                var last = OnRing(0);
                for (int j = 1; j <= 64; j++)
                {
                    var next = OnRing(j*Math.Tau/64);
                    dc.DrawLine(Orbit, last, next);
                    last = next;
                }
                dc.DrawEllipse(Cyan, null, OnRing(i*2.2 + node.Id.Length), 2, 2);
            }
            double glow = Math.Clamp(3.2*scale, 32, 155);
            dc.DrawEllipse(SkyFor(node.Id).Sun, null, p, glow, glow);
            var name = Text(StarAtlas.Title(node.Id).ToUpperInvariant(), Pilot?.SystemId == node.Id ? Mint : White, 15);
            var label = new Rect(p.X-name.Width/2-9, p.Y+Math.Min(3*scale,78), name.Width+18, name.Height+8);
            dc.DrawRectangle(LabelFill, Orbit, label, 4, 4);
            dc.DrawText(name, label.TopLeft + new Vector(9,4));
            systemHits.Add((new Rect(p, new Size()).Inflate(Math.Max(22,scale*2)), node.Id));
            systemHits.Add((label,node.Id));
        }
        dc.DrawText(Text("ALL SYSTEMS", Cyan), new Point(14,12));
    }

    private sealed record Belt(string System, string Name, Km Anchor, Km[] Rocks);
    private static readonly Belt[] Belts =
    [
        MakeBelt("stanton", "Aaron Halo", 20.3, .35, 250),
        MakeBelt("nyx", "Glaciem Ring", 15, .5, 250),
        MakeBelt("nyx", "Keeger Belt", 48, .7, 70)
    ];

    private static Belt MakeBelt(string system, string name, double radius, double spread, int degrees)
    {
        // The dashboard scales a million kilometres to .42 scene units.
        var random = new Random((int)(radius*10));
        Km Polar(double r, double angle, double z) => new(1e6*r*Math.Cos(angle), -1e6*r*Math.Sin(angle), 1e6*z);
        var rocks = new Km[2600];
        for (int i = 0; i < rocks.Length; i++)
            rocks[i] = Polar(radius + (random.NextDouble()+random.NextDouble()-1)*spread/.42,
                random.NextDouble()*Math.Tau, (random.NextDouble()-.5)*.35/.42);
        return new(system, name, Polar(radius, degrees*Math.PI/180, 0), rocks);
    }

    private void DrawBelts(DrawingContext dc, Rect rect, Func<Km, Point> project, List<Rect> labels)
    {
        foreach (var belt in Belts)
        {
            if (belt.System != SystemId) continue;
            var points = new SKPoint[belt.Rocks.Length];
            for (int i = 0; i < points.Length; i++)
            {
                var point = project(belt.Rocks[i]);
                points[i] = new((float)point.X, (float)point.Y);
            }
            dc.Custom(new BeltDraw(rect, points, (float)Math.Clamp(1.4*Math.Sqrt(zoom), 1, 4)));
            var anchor = project(belt.Anchor);
            var title = Text(belt.Name, Muted, 12);
            var label = new Rect(anchor.X-title.Width/2-4, anchor.Y-10, title.Width+8, title.Height+4);
            if (!rect.Contains(label) || labels.Any(r => r.Intersects(label))) continue;
            labels.Add(label);
            dc.DrawRectangle(LabelFill, null, label, 3, 3);
            dc.DrawText(title, label.TopLeft + new Vector(4,2));
        }
    }

    private sealed class BeltDraw(Rect bounds, SKPoint[] points, float size) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }
        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature) return;
            using var lease = feature.Lease();
            using var paint = new SKPaint { Color = new SKColor(157,180,189,(byte)(115*lease.CurrentOpacity)),
                StrokeWidth = size, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
            lease.SkCanvas.DrawPoints(SKPointMode.Points, points, paint);
        }
    }
}
