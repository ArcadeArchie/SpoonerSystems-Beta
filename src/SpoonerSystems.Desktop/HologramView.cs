using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace SpoonerSystems.Desktop;

internal readonly record struct FlightPose(float Bank, float Pitch)
{
    internal static FlightPose Estimate(Flight? flight, double? previous, double seconds, float lastBank)
    {
        if (flight is not { Speed: > 1, Landed: not true }) return default;
        double climb = Math.Atan2(flight.Vsi ?? 0, flight.Speed.Value);
        double turn = previous.HasValue && flight.Heading.HasValue && seconds is > .001 and < 2
            ? Math.IEEERemainder(flight.Heading.Value - previous.Value, 360) / seconds : 0;
        var target = Math.Clamp(turn * .018, -.55, .55);
        return new((float)(target + (lastBank - target) * Math.Exp(-Math.Max(0, seconds) * 5)),
            (float)Math.Clamp(climb, -.42, .42));
    }
}

internal sealed class HologramView : Grid
{
    internal readonly HologramCanvas Canvas = new();
    internal readonly ComboBox Selector = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12, MinHeight = 28, Padding = new(7,3)
    };
    private readonly TextBlock status = new()
    {
        FontSize = 12, Foreground = DashboardTheme.Cyan, TextAlignment = TextAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };
    private Snapshot latest = new();
    private bool pilot, changing;
    private string? key;
    private CancellationTokenSource? loading;
    private double? previous;
    private long lastTime;
    private FlightPose pose;

    internal HologramView()
    {
        RowDefinitions = new("*,Auto,Auto");
        RowSpacing = 3;
        var reset = new Button { Content = Appearance.Translate("Reset"), FontSize = 12, MinHeight = 28, Padding = new(8,3) };
        reset.Click += (_, _) => Canvas.Reset(pilot);
        var tools = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 5, Children = { Selector, reset } };
        SetColumn(reset, 1);
        SetRow(status, 1);
        SetRow(tools, 2);
        Children.Add(Canvas);
        Children.Add(status);
        Children.Add(tools);
        Selector.SelectionChanged += (_, _) => { if (!changing && Selector.SelectedIndex >= 0) Refresh(); };
        ToolTip.SetTip(Canvas, "Drag to rotate  ·  Shift-drag to pan  ·  Wheel to zoom  ·  Double-click to reset");
        AttachedToVisualTree += (_, _) => { if (IsVisible && Selector.ItemsSource != null) Refresh(); };
        DetachedFromVisualTree += (_, _) => Stop();
    }

    internal void Stop()
    {
        loading?.Cancel();
        loading = null;
        key = null;
        Canvas.SetModel(null);
    }

    internal void Inspect(string id)
    {
        changing = true;
        Selector.ItemsSource = new ShipChoice[] { new(id,id) };
        Selector.SelectedIndex = 0;
        changing = false;
        Refresh();
    }

    internal void Update(bool showPilot, Snapshot frame)
    {
        latest = frame;
        if (Selector.ItemsSource == null || pilot != showPilot)
        {
            pilot = showPilot;
            changing = true;
            Selector.ItemsSource = pilot ? new[] { "Loadout", "Body", "Skeleton" } : new[] { new ShipChoice("", "Follow vehicle") };
            Selector.SelectedIndex = 0;
            changing = false;
            key = null;
        }
        Refresh();
    }

    private void Refresh()
    {
        var choice = Selector.SelectedItem is ShipChoice ship ? ship.Id : Selector.SelectedItem as string ?? "";
        var frame = latest;
        var vehicle = frame.Live?.Vehicle;
        string next = pilot ? "pilot/" + choice + JsonSerializer.Serialize(new { frame.Kit, frame.Injuries,
            Gear = frame.Loadout?.Slots?.Select(s => new { s.Item, s.Slot, s.Held, s.Name }) }) :
            choice == "" ? $"auto/{vehicle?.ClassName}/{vehicle?.Name}" : "manual/" + choice;
        if (key != next)
        {
            Stop();
            key = next;
            previous = null;
            pose = default;
            Canvas.Reset(pilot);
            loading = new();
            Load(frame, choice, loading);
        }
        if (pilot || choice != "") return;
        long now = Stopwatch.GetTimestamp();
        var flight = vehicle?.Flight;
        pose = FlightPose.Estimate(flight, previous, Stopwatch.GetElapsedTime(lastTime, now).TotalSeconds, pose.Bank);
        previous = flight?.Heading;
        lastTime = now;
        Canvas.Attitude(pose);
    }

    private async void Load(Snapshot frame, string choice, CancellationTokenSource request)
    {
        status.Text = Appearance.Translate("Loading model…");
        ToolTip.SetTip(status, null);
        try
        {
            var catalog = await Task.Run(() => HologramCatalog.Shared.Value, request.Token);
            if (request.IsCancellationRequested) return;
            if (!pilot && Selector.IsVisible && Selector.ItemCount == 1 && catalog.Choices.Length != 0)
            {
                changing = true;
                Selector.ItemsSource = (ShipChoice[])[new("", "Follow vehicle"), ..catalog.Choices];
                Selector.SelectedIndex = 0;
                changing = false;
            }
            var model = await catalog.Build(frame, pilot, choice, request.Token);
            if (request.IsCancellationRequested) return;
            string injury = pilot && frame.Injuries is { Count: > 0 } wounds ?
                wounds.Count == 1 ? "   ·   1 injury" : $"   ·   {wounds.Count} injuries" : "";
            status.Text = model.Label + injury + (model.Missing.Length == 0 ? "" : $"   ·   {model.Missing.Length} {Appearance.Translate("unavailable")}");
            ToolTip.SetTip(status, string.Join(Environment.NewLine, new[] { model.Label }.Concat(model.Missing)));
            Canvas.SetModel(model.Parts.Length > 0 ? model : null);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or KeyNotFoundException or DllNotFoundException or TypeInitializationException or OverflowException)
        {
            if (request.IsCancellationRequested) return;
            status.Text = Appearance.Translate("Model unavailable");
            ToolTip.SetTip(status, ex.Message);
        }
        finally
        {
            if (loading == request) loading = null;
            request.Dispose();
        }
    }
}

internal sealed class HologramCanvas : Control
{
    private readonly HologramRaster raster = new();
    private readonly DispatcherTimer zoomIdle = new() { Interval = TimeSpan.FromMilliseconds(150) };
    internal Dictionary<string,Action> Pins { get; }=new();
    private readonly Dictionary<string,Point> projectedPins=new();
    private WriteableBitmap? bitmap;
    private Point? drag;
    private bool pan, pilot, rendering, dirty;
    private float yaw, elevation, zoom = 1, offsetX, offsetY;
    private FlightPose pose;
    internal HologramModel? Model { get; private set; }
    internal bool Ready => bitmap != null && !rendering && !zoomIdle.IsEnabled;
    internal float Zoom => zoom;
    internal Vector PanOffset => new(offsetX, offsetY);
    internal bool FitDial
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (value) offsetX = offsetY = 0;
            ToolTip.SetTip(this, value
                ? "Drag to rotate  ·  Wheel to zoom about center  ·  Double-click to reset"
                : "Drag to rotate  ·  Shift-drag to pan  ·  Wheel to zoom  ·  Double-click to reset");
            Redraw();
            InvalidateVisual();
        }
    }

    internal HologramCanvas()
    {
        ClipToBounds = true;
        SizeChanged += (_, _) => Redraw();
        AttachedToVisualTree += (_, _) => Redraw();
        zoomIdle.Tick += (_, _) => { zoomIdle.Stop(); Redraw(); };
        DetachedFromVisualTree += (_, _) => { zoomIdle.Stop(); Release(); };
    }

    private void Release()
    {
        bitmap?.Dispose();
        bitmap = null;
    }

    internal void SetModel(HologramModel? model)
    {
        zoomIdle.Stop();
        Model = model;
        projectedPins.Clear();
        Release();
        InvalidateVisual();
        Redraw();
    }

    internal void Reset(bool isPilot)
    {
        zoomIdle.Stop();
        pilot = isPilot;
        yaw = pilot ? -.36f : -.68f;
        elevation = pilot ? .04f : .45f;
        zoom = 1;
        offsetX = offsetY = 0;
        if (pilot || Model == null) pose = default;
        Redraw();
    }

    internal void Attitude(FlightPose next)
    {
        if (Math.Abs(next.Bank - pose.Bank) + Math.Abs(next.Pitch - pose.Pitch) < .005f) return;
        pose = next;
        Redraw();
    }

    // Limit pixel work while the user moves a magnified model. Keep the
    // overlay and hit targets in logical coordinates at every resolution.
    internal static double Resolution(Size bounds, float zoom, bool interacting)
    {
        double longest = Math.Max(1, Math.Max(bounds.Width, bounds.Height));
        if (!interacting) return Math.Min(1.65, 1200 / longest);
        double scale = zoom >= 3 ? .65 : zoom >= 1.5 ? .8 : 1;
        double floor = Math.Sqrt(160000 / Math.Max(1, bounds.Width * bounds.Height));
        double limit = Math.Min(1, 1200 / longest);
        return Math.Min(limit, Math.Max(limit * scale, floor));
    }

    // Only one frame can be outstanding. Fast pointer and telemetry events
    // replace the pending view without queueing obsolete raster jobs.
    private async void Redraw()
    {
        if (rendering) { dirty = true; return; }
        if (Model == null || Bounds.Width < 4 || Bounds.Height < 4 || TopLevel.GetTopLevel(this) == null) return;
        rendering = true;
        try
        {
            do
            {
                dirty = false;
                var model = Model;
                if (model == null || TopLevel.GetTopLevel(this) == null) break;
                double resolution = Resolution(Bounds.Size, zoom, drag != null || zoomIdle.IsEnabled);
                var size = new PixelSize(Math.Max(1,(int)(Bounds.Width*resolution)), Math.Max(1,(int)(Bounds.Height*resolution)));
                var view = (yaw, elevation, pose, zoom, offsetX, offsetY);
                raster.FitDial = FitDial;
                var pixels = await Task.Run(() => raster.Draw(model, size.Width, size.Height, view.yaw, view.elevation,
                    view.pose.Bank, view.pose.Pitch, view.zoom, view.offsetX, view.offsetY));
                if (model != Model || TopLevel.GetTopLevel(this) == null) continue;
                if (bitmap?.PixelSize != size)
                {
                    Release();
                    bitmap = new(size, new(96,96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                }
                projectedPins.Clear();
                foreach(var key in Pins.Keys)
                    if(model.Parts[0].Mesh.Mounts.TryGetValue(key,out var mount))
                    {
                        var p=System.Numerics.Vector3.Transform(mount.Translation,raster.Projection);
                        projectedPins[key]=new(p.X*Bounds.Width/size.Width,p.Y*Bounds.Height/size.Height);
                    }
                using (var buffer = bitmap.Lock())
                {
                    if (buffer.RowBytes == size.Width * 4) Marshal.Copy(pixels, 0, buffer.Address, pixels.Length);
                    else for (int i = 0; i < size.Height; i++)
                        Marshal.Copy(pixels, i * size.Width, buffer.Address + i * buffer.RowBytes, size.Width);
                }
                InvalidateVisual();
            } while (dirty);
        }
        finally { rendering = false; }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        foreach(var (key,point) in projectedPins)
            if(((Avalonia.Vector)(point-e.GetPosition(this))).Length<=10 && Pins.TryGetValue(key,out var click))
            { e.Handled=true; click(); return; }
        if (e.ClickCount == 2) Reset(pilot);
        else
        {
            drag = e.GetPosition(this);
            pan = !FitDial && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            e.Pointer.Capture(this);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (drag == null) return;
        var p = e.GetPosition(this);
        var delta = p - drag.Value;
        drag = p;
        if (pan)
        {
            offsetX += (float)(delta.X / Math.Max(1, Bounds.Width));
            offsetY += (float)(delta.Y / Math.Max(1, Bounds.Height));
        }
        else
        {
            yaw += (float)delta.X * .012f;
            elevation = Math.Clamp(elevation + (float)delta.Y * .012f, -1.57f, 1.57f);
        }
        Redraw();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (drag != null) e.Pointer.Capture(null);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        drag = null;
        Redraw();
    }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        float old = zoom;
        zoom = Math.Clamp(zoom * (float)Math.Pow(1.16,e.Delta.Y), .45f, 6);
        e.Handled = true;
        if (zoom == old) return;
        zoomIdle.Stop();
        zoomIdle.Start();
        if (FitDial) offsetX = offsetY = 0;
        else
        {
            var p = e.GetPosition(this);
            offsetX += (float)(p.X / Bounds.Width - .5 - offsetX) * (1-zoom/old);
            offsetY += (float)(p.Y / Bounds.Height - .5 - offsetY) * (1-zoom/old);
        }
        Redraw();
    }

    private readonly IBrush background = Brush.Parse("#061321");
    private readonly Pen gridLine = new(Brush.Parse("#112C40"));
    private readonly Pen ring = new(Brush.Parse("#24607C"));
    public override void Render(DrawingContext dc)
    {
        var rect = new Rect(Bounds.Size);
        dc.DrawRectangle(background,null,rect,6,6);
        var c = rect.Center;
        for (double i = 0; i < c.X; i += 28)
        {
            dc.DrawLine(gridLine, new(c.X+i,0), new(c.X+i,rect.Height));
            if (i > 0) dc.DrawLine(gridLine, new(c.X-i,0), new(c.X-i,rect.Height));
        }
        for (double i = 0; i < c.Y; i += 28)
        {
            dc.DrawLine(gridLine, new(0,c.Y+i), new(rect.Width,c.Y+i));
            if (i > 0) dc.DrawLine(gridLine, new(0,c.Y-i), new(rect.Width,c.Y-i));
        }
        double radius = pilot ? Math.Min(c.X*.72,c.Y*.62) : Math.Min(c.X*.86,c.Y*1.35);
        if (!FitDial) dc.DrawEllipse(null, ring, new Point(c.X, c.Y*(pilot ? 1.89 : 1.22)), radius, radius*(pilot ? .13 : .27));
        if (bitmap != null) dc.DrawImage(bitmap, rect);
        foreach(var point in projectedPins.Values)
            dc.DrawEllipse(DashboardTheme.Cyan,new Pen(background,2),point,6,6);
    }
}
