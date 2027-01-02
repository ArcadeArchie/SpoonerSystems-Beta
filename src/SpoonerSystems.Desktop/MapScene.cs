using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace SpoonerSystems.Desktop;

// An orthographic camera keeps long-distance markers at a consistent scale.
// For the close view the camera basis is relative to the rotating body.
internal readonly record struct Camera(Km Right, Km Up, Km Eye)
{
    internal static Camera Orbit(double yaw, double latitude)
    {
        var right = new Km(-Math.Sin(yaw), Math.Cos(yaw), 0);
        var eye = new Km(Math.Cos(yaw)*Math.Cos(latitude), Math.Sin(yaw)*Math.Cos(latitude), Math.Sin(latitude));
        return new(right, eye.Cross(right), eye);
    }
    internal Km Project(Km p) => new(p.Dot(Right), p.Dot(Up), p.Dot(Eye));
    internal Km Normal(double x, double y, double z) => Right * x + Up * y + Eye * z;
}

internal sealed class Globe : IDisposable
{
    private WriteableBitmap? bitmap;
    private string? name;
    private SKColor[]? surface;
    private int width, height;
    private int[] pixels = [];
    private Camera lastCamera;

    internal Bitmap Draw(string id, Camera camera, int size)
    {
        if (id != name)
        {
            name = id;
            surface = null;
            using var stream = typeof(Globe).Assembly.GetManifestResourceStream("surface." + id.ToLowerInvariant());
            if (stream != null)
            {
                using var source = SKBitmap.Decode(stream);
                if (source != null)
                {
                    int max = size <= 64 ? 128 : 2048;
                    using var small = source.Width > max ? source.Resize(new SKImageInfo(max, max/2), SKSamplingOptions.Default) : null;
                    var texture = small ?? source;
                    width = texture.Width;
                    height = texture.Height;
                    surface = texture.Pixels;
                }
            }
            lastCamera = default;
        }
        if (bitmap == null || bitmap.PixelSize.Width != size)
        {
            bitmap?.Dispose();
            bitmap = new(new(size, size), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            pixels = new int[size * size];
            lastCamera = default;
        }
        if (camera == lastCamera) return bitmap;
        lastCamera = camera;
        // Intersect each camera ray with the unit sphere, then sample the
        // equirectangular albedo using the surface normal in body coordinates.
        Parallel.For(0, size, row =>
        {
            var y = 1 - (row + .5) * 2 / size;
            for (int col = 0; col < size; col++)
            {
                var x = (col + .5) * 2 / size - 1;
                double z2 = 1 - x*x - y*y;
                if (z2 < 0) continue;
                var z = Math.Sqrt(z2);
                var p = camera.Normal(x, y, z);
                SKColor c;
                if (surface != null)
                {
                    var u = Math.Atan2(p.Y, p.X) / Math.Tau;
                    var v = .5 - Math.Asin(Math.Clamp(p.Z, -1, 1)) / Math.PI;
                    c = surface[Math.Clamp((int)(v * height), 0, height-1) * width + (int)((u - Math.Floor(u)) * width) % width];
                }
                else
                {
                    // Gas giants have no packaged surface raster.
                    double band = .5 + .26*Math.Sin(62*p.Z + Math.Sin(14*p.X)) + .2*Math.Sin(29*p.Z);
                    c = id == "Stanton2" ? new(205, (byte)(119+62*band), (byte)(113+68*band)) :
                        new((byte)(80+65*band), (byte)(116+48*band), 169);
                }
                double light = .28 + .85*Math.Max(0, -.62*x + .45*y + .64*z);
                double rim = (1-z)*(1-z);
                int r = Math.Min(255, (int)(c.Red*light + rim*32 + 3));
                int g = Math.Min(255, (int)(c.Green*light + rim*102 + 7));
                int b = Math.Min(255, (int)(c.Blue*light + rim*150 + 14));
                pixels[row*size + col] = unchecked((int)0xff000000) | r << 16 | g << 8 | b;
            }
        });
        using var buffer = bitmap.Lock();
        Marshal.Copy(pixels, 0, buffer.Address, pixels.Length);
        return bitmap;
    }

    public void Dispose() { bitmap?.Dispose(); bitmap = null; surface = null; name = null; }
}

public sealed partial class MapScene : Control
{
    private static readonly IBrush Cyan = DashboardTheme.Cyan, Amber = DashboardTheme.Amber,
        White = DashboardTheme.Text, Mint = DashboardTheme.Green, Muted = DashboardTheme.Dim,
        Ink = DashboardTheme.Background, Purple = Brush.Parse("#CFACFF"), LabelFill = Brush.Parse("#D308111A");
    private readonly Pen GridLine = new(DashboardTheme.Line, 1), Course = new(Amber, 2);
    // Match the dashboard's tint and stellar color for each system.
    private sealed record Sky(IBrush Background, IBrush Sun);
    private static Sky SystemSky(string tint, string star)
    {
        var light = Color.Parse(star);
        Color Glow(byte alpha) => Color.FromArgb(alpha, light.R, light.G, light.B);
        return new(new RadialGradientBrush
        {
            GradientStops = [new(Color.Parse(tint), 0), new(Color.Parse("#03070B"), 1)]
        }, new RadialGradientBrush
        {
            GradientStops = [new(Colors.White, 0), new(light, .12), new(Glow(100), .22),
                new(Glow(34), .45), new(Glow(0), 1)]
        });
    }
    private readonly Sky Stanton = SystemSky("#0B2230", "#FFD9A0"),
        Pyro = SystemSky("#2B120B", "#FF7A3A"), Nyx = SystemSky("#121A38", "#A9C8FF");
    private readonly IBrush Atmosphere = new RadialGradientBrush
    {
        GradientStops = [new(Color.Parse("#725FD8F5"), .92), new(Color.Parse("#205FD8F5"), .95),
            new(Color.Parse("#005FD8F5"), 1)]
    };
    private readonly Pen Orbit = new(Brush.Parse("#505FD8F5"), 1);
    private readonly Globe globe = new();
    private readonly GlobeShader globeShader = new();
    private readonly Dictionary<string, Globe> icons = [];
    private readonly List<(Rect Bounds, Site Site)> hits = [];
    private double yaw = -1.32, tilt = .88, zoom = 1;
    private Vector pan;
    private Point? press;
    private Point previous;
    private bool moving, panning;
    private Site? hover;
    private double span;
    private Km center;
    internal string SystemId { get; private set; } = "stanton";
    internal Site? Body { get; private set; }
    internal Site? Selection, Pilot, Target, Origin;
    internal NavigationRoute? Route;
    internal Site[] Pins = [];
    internal bool ShowMinor;
    internal bool AtmosphereEnabled=true, ModelsEnabled=true;
    internal int LoadedModels=>landmarks.Count;
    internal event Action<Site>? Picked;
    internal event Action<Site>? Opened;
    internal double Zoom => zoom;

    public MapScene()
    {
        ClipToBounds = true;
        Focusable = true;
        SystemView(AllSystems);
    }

    internal void SystemView(string system)
    {
        Body = null;
        SystemId = system;
        center = default;
        span = system switch { AllSystems => 14, "stanton" => 53e6, "nyx" => 54e6, _ => 61e6 };
        yaw = system == AllSystems ? -Math.PI / 2 : -1.32;
        tilt = .88;
        zoom = 1;
        pan = default;
        InvalidateVisual();
    }

    internal void FocusSite(Site site)
    {
        SystemView(site.SystemId);
        if (site.Body != "")
        {
            Body = StarAtlas.Index[site.Body];
            span = Body.Radius * 1.65;
            if (site.Local)
            {
                yaw = Math.Atan2(site.Position.Y, site.Position.X);
                tilt = Math.Asin(Math.Clamp(site.Position.Unit.Z, -1, 1));
                span = Math.Max(span, site.Position.Length * 1.15);
            }
            else { yaw = -.75; tilt = .35; }
        }
        else { center = site.Position; zoom = 3; }
        InvalidateVisual();
    }

    internal void Magnify(double factor, Point? anchor = null)
    {
        double next = Math.Clamp(zoom * factor, .3, SystemId == AllSystems ? 6 : Body == null ? 2500 : 20);
        var mid = new Rect(Bounds.Size).Center;
        Vector delta = anchor.GetValueOrDefault(mid) - mid;
        pan = delta + (pan - delta) * (next / zoom);
        zoom = next;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        Magnify(Math.Pow(1.22, e.Delta.Y), e.GetPosition(this));
        e.Handled = true;
    }

    private Site? Hit(Point point) => hits.LastOrDefault(x => x.Bounds.Contains(point)).Site;

    internal Site? SurfacePoint(Point point)
    {
        if (Body == null) return null;
        var mid = new Rect(Bounds.Size).Center + pan;
        var radius = Math.Min(Bounds.Width, Bounds.Height) * .46 * zoom * Body.Radius / span;
        if (radius <= 0) return null;
        var x = (point.X - mid.X) / radius;
        var y = (mid.Y - point.Y) / radius;
        var z2 = 1 - x*x - y*y;
        if (z2 < 0) return null;
        var normal = Camera.Orbit(yaw, tilt).Normal(x, y, Math.Sqrt(z2));
        return new("point:" + Guid.NewGuid().ToString("N"), "Surface point", "point",
            Body.SystemId, Body.Id, normal * Body.Radius, Note: "Selected on the reference sphere");
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var props = e.GetCurrentPoint(this).Properties;
        panning = props.IsRightButtonPressed || props.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        moving = false;
        previous = e.GetPosition(this);
        press = previous;
        e.Pointer.Capture(this);
        if (!panning && e.ClickCount == 2 && Hit(previous) is { } site)
        {
            // Opening a globe changes what lies beneath the pointer before release.
            press = null;
            Opened?.Invoke(site);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        if (press == null)
        {
            var hit = Hit(p);
            if (hit != hover) { hover = hit; InvalidateVisual(); }
            return;
        }
        if (!moving && ((Vector)(p - press.Value)).Length < 4) return;
        moving = true;
        var d = p - previous;
        previous = p;
        if (panning) pan += d;
        else
        {
            yaw -= d.X * .008 / Math.Max(1, Math.Sqrt(zoom));
            tilt = Math.Clamp(tilt + d.Y * .008 / Math.Max(1, Math.Sqrt(zoom)), -Math.PI / 2, Math.PI / 2);
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var point = e.GetPosition(this);
        var chosen = !moving && !panning && press != null ? systemHits.LastOrDefault(h => h.Bounds.Contains(point)).Id : null;
        var hit = !moving && !panning && press != null ? Hit(point) ?? SurfacePoint(point) : null;
        press = null;
        moving = false;
        e.Pointer.Capture(null);
        if (chosen != null) SystemPicked?.Invoke(chosen);
        if (hit != null) Picked?.Invoke(hit);
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { press = null; moving = false; InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { hover = null; InvalidateVisual(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ReleaseLandmarks();
        globe.Dispose();
        globeShader.Dispose();
        foreach (var icon in icons.Values) icon.Dispose();
        icons.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    private static FormattedText Text(string text, IBrush color, double size = 12) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(DashboardTheme.Body), size, color);

    public override void Render(DrawingContext dc)
    {
        var rect = new Rect(Bounds.Size);
        if (rect.Width < 20 || rect.Height < 20) return;
        frame++;
        if(landmarks.Count>40)
            foreach(var pair in landmarks.Where(p=>p.Value.Used<frame-1).ToArray())
            {
                pair.Value.Image?.Dispose();
                landmarks.Remove(pair.Key);
            }
        var sky = SkyFor(SystemId);
        dc.FillRectangle(sky.Background, rect);
        var stars = new Random(72);
        for (int i = 0; i < 460; i++)
        {
            double r = i%8 == 0 ? .9 : .5;
            dc.DrawEllipse(i%8 == 0 ? Muted : GridLine.Brush, null, new(stars.NextDouble()*rect.Width, stars.NextDouble()*rect.Height), r, r);
        }
        var camera = Camera.Orbit(yaw, tilt);
        double scale = Math.Min(rect.Width, rect.Height) * .46 * zoom / span;
        var origin = rect.Center + pan;
        Point Screen(Km p) => origin + new Vector(p.X*scale, -p.Y*scale);
        Point Project(Km p) => Screen(camera.Project(p - center));
        hits.Clear();
        var labels = new List<Rect>();
        systemHits.Clear();
        if (SystemId == AllSystems) { DrawSystems(dc, Project, scale); return; }
        var radius = (Body?.Radius ?? 0)*scale;
        if (Body != null)
        {
            var bounds = new Rect(origin.X-radius, origin.Y-radius, 2*radius, 2*radius);
            dc.DrawEllipse(Atmosphere, null, origin, radius * 1.08, radius * 1.08);
            if (globeShader.Create(Body.Id, camera, origin, radius,AtmosphereEnabled) is { } shader)
                dc.Custom(new GlobeDraw(bounds, shader));
            else
            {
                var density = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
                var pixels = (int)Math.Clamp(Math.Ceiling(radius * 2 * density), 256, 1536);
                dc.DrawImage(globe.Draw(Body.Id, camera, pixels), bounds);
            }
        }
        else
        {
            DrawBelts(dc, rect, Project, labels);
            foreach (var planet in StarAtlas.Bodies.Where(p => p.SystemId == SystemId && p.Kind == "planet"))
            {
                var range = planet.Position.Length;
                var last = Project(new(range,0,0));
                for (int i = 1; i <= 144; i++)
                {
                    var step = Math.Tau*i/144;
                    var next = Project(new(Math.Cos(step)*range, Math.Sin(step)*range, 0));
                    dc.DrawLine(Orbit, last, next);
                    last = next;
                }
            }
            var sun = Project(default);
            dc.DrawEllipse(sky.Sun, null, sun, 44, 44);
        }

        if(ModelsEnabled) DrawGenesis(dc,rect,camera,Screen,radius);
        if (Body == null) labels.Add(new Rect(Project(default), new Size()).Inflate(13));
        double unix = Route?.At ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Km Frame(Km p) => Body == null ? p : (p - Body.Position).Turn(-StarAtlas.Angle(Body.Id, unix));
        bool Visible(Km p) => Body == null || p.Z >= 0 || p.X*p.X + p.Y*p.Y > Body.Radius * Body.Radius;
        var routePoints = new List<Site>();
        if (Route != null)
        foreach (var l in Route.Legs)
        {
            routePoints.Add(l.From);
            routePoints.Add(l.To);
            if (l.Mode == "Gate" || l.From.SystemId != SystemId) continue;
            var a = camera.Project(Frame(l.Start) - center);
            var b = camera.Project(Frame(l.End) - center);
            if (Body != null && l.From.Body != Body.Id && l.To.Body != Body.Id) continue;
            if (Body != null)
            {
                var length = (a-b).Length;
                if (length > Body.Radius * 8)
                {
                    if (l.From.Body == Body.Id) b = a + (b-a).Unit * (Body.Radius*8);
                    else a = b + (a-b).Unit * (Body.Radius*8);
                }
            }
            var last = a;
            for (int i = 1; i <= 48; i++)
            {
                var next = a + (b-a)*(i/48d);
                if (Visible(last) && Visible(next)) dc.DrawLine(Course, Screen(last), Screen(next));
                last = next;
            }
        }

        var routeIds = routePoints.Select(p => p.Id).ToHashSet();
        int Priority(Site s) => s.Id == hover?.Id ? 9 : s.Id == Selection?.Id ? 8 : s.Id == Pilot?.Id ? 7 :
            s.Id == Target?.Id ? 6 : s.Id == Origin?.Id || routeIds.Contains(s.Id) ? 5 :
            s.Kind switch { "marker" or "mission" => 4, "planet" or "gate" => 3, "lz" or "orbital" => 2, _ => 1 };
        var points = StarAtlas.Places.Concat(Pins).Concat(routePoints)
            .Concat(new[] { Pilot, Target, Origin, Selection }.OfType<Site>())
            .Where(s => s.SystemId == SystemId && (Body == null ? !s.Local && (zoom >= 3 || s.Kind != "moon") || Priority(s) >= 4 :
                s.Frame == Body.Id)).DistinctBy(s => s.Id)
            .Select(s => (Site:s, Rank:Priority(s), P:camera.Project((Body == null ? s.Global(unix) : s.Position) - center)))
            .Where(x => Visible(x.P) && rect.Inflate(10).Contains(Screen(x.P)) &&
                (x.Rank >= 4 || ShowMinor || !x.Site.Minor || Body != null && zoom > 3))
            .OrderBy(x => x.Rank).ThenBy(x => x.P.Z).ToArray();
        var drawn = new Dictionary<string,double>();
        if(ModelsEnabled) foreach (var (site,rank,pos) in points.Reverse())
        {
            if(drawn.Count>=16 || (rank<7 && zoom<(Body==null?8:2.5)) ||
                !MapModels.Paths.TryGetValue(site.Id,out var model)) continue;
            var p=Screen(pos);
            double size=rank>=7 ? Math.Clamp(76+zoom*7,84,230) : Math.Clamp(zoom*5,18,70);
            var box=new Rect(p,new Size()).Inflate(size*.44);
            if(labels.Any(r=>r.Intersects(box)) && rank<7) continue;
            if(!DrawModel(dc,model,p,size,site.Local ? Math.Asin(Math.Clamp(pos.Unit.Z,-1,1)) : tilt,rank>=7)) continue;
            drawn[site.Id]=size;
            labels.Add(box);
            hits.Add((box,site));
        }
        foreach (var (site, rank, pos) in points)
        {
            var p = Screen(pos);
            var color = site.Id == Pilot?.Id ? Mint : site.Id == Target?.Id ? Purple : rank >= 5 ? Amber :
                site.Kind switch { "marker" or "mission" => Purple, "gate" or "lz" => Cyan, "orbital" => Amber, _ => Muted };
            double size = site.IsBody ? Math.Clamp(Math.Sqrt(site.Radius)/3, 5, 15) : rank >= 4 ? 4 : site.Kind == "gate" ? 4 : 2.4;
            if(drawn.ContainsKey(site.Id)) continue;
            if (site.IsBody)
            {
                if (!icons.TryGetValue(site.Id, out var icon)) icons[site.Id] = icon = new Globe();
                dc.DrawImage(icon.Draw(site.Id, Camera.Orbit(-.75, .35), 48), new Rect(p.X-size, p.Y-size, 2*size, 2*size));
                dc.DrawEllipse(null, new Pen(Muted, .8), p, size, size);
                labels.Add(new Rect(p, new Size()).Inflate(size));
            }
            else if (site.Kind is "gate" or "orbital")
                dc.DrawEllipse(Ink, new Pen(color, 1.6), p, size, size);
            else dc.DrawEllipse(color, null, p, size, size);
            if (rank >= 5) dc.DrawEllipse(null, new Pen(color, 1.5), p, size+5, size+5);
            hits.Add((new Rect(p, new Size()).Inflate(Math.Max(6, size)), site));
        }
        foreach (var (site, rank, pos) in points.Reverse())
        {
            if (rank == 1 && (Body == null ? zoom < 1.6 : zoom < 1.15)) continue;
            if (labels.Count >= 30) break;
            var point = Screen(pos);
            string prefix = site.Id == Pilot?.Id ? "YOU   " : site.Id == Target?.Id ? "QT   " : "";
            var caption = Text(prefix + site.Name, rank >= 5 ? Amber : rank >= 3 ? White : Cyan, rank >= 3 ? 13 : 11);
            var w = caption.Width + 10;
            var h = caption.Height + 4;
            var offset = drawn.TryGetValue(site.Id,out var diameter) ? diameter*.5+3 : site.IsBody ? 18 : 9;
            foreach (var delta in new[] { new Vector(offset,-h/2), new Vector(-offset-w,-h/2), new Vector(-w/2,-offset-h), new Vector(-w/2,offset) })
            {
                var region = new Rect(point + delta, new Size(w,h));
                if (!rect.Contains(region) || labels.Any(r => r.Intersects(region))) continue;
                labels.Add(region);
                dc.DrawRectangle(LabelFill, null, region, 4, 4);
                dc.DrawText(caption, region.TopLeft + new Vector(5,2));
                hits.Insert(0, (region,site));
                break;
            }
        }
        var tick = Math.Pow(10, Math.Floor(Math.Log10(110 / scale)));
        if (tick*scale < 40) tick *= 3;
        var basePoint = new Point(15, rect.Height - 14);
        dc.DrawLine(new Pen(Cyan, 2), basePoint, basePoint + new Vector(tick*scale,0));
        dc.DrawText(Text(Km.Distance(tick), Cyan, 11), basePoint - new Vector(0,20));
        dc.DrawText(Text((Body?.Name ?? StarAtlas.Title(SystemId)).ToUpperInvariant() + $"   /   {zoom:0.##}×", Cyan), new Point(14,12));
    }
}
