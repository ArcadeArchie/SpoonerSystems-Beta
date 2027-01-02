using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal static class MapModels
{
    internal static readonly Dictionary<string, string> Paths = [];
    internal static readonly Km[] Genesis;

    static MapModels()
    {
        var table = BundledTables.Read("map_models");
        foreach (var item in table.Field("models").EnumerateObject()) Paths[item.Name] = item.Value.GetString()!;
        Genesis = table.Rows("genesis").Select(x => Km.Read(x).Unit).ToArray();
    }

    internal static async Task<HologramModel?> TryLoad(string name, bool detailed)
    {
        try { return await Task.Run(() => Load(name, detailed)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or System.Text.Json.JsonException
            or InvalidOperationException or ArgumentException or KeyNotFoundException)
        { return null; }
    }

    internal static HologramModel Load(string name, bool detailed)
    {
        var root = DashboardServer.ResourcesFor(DashboardServer.DistributionDirectory);
        var mesh = HologramMesh.Load(Path.Combine(root, "map", name + ".glb"), detailed ? 24000 : 1600);
        return new(name, [new(mesh, Matrix4x4.Identity, Surface.Hull)], []);
    }
}

public sealed partial class MapScene
{
    private readonly Dictionary<(string Name, bool Detailed), Landmark> landmarks = [];
    private readonly HashSet<(string, bool)> missing = [];
    private int frame;
    private readonly HologramRaster raster = new();
    private sealed class Landmark(HologramModel model)
    {
        internal readonly HologramModel Model = model;
        internal WriteableBitmap? Image;
        internal int Used;
        internal (float Yaw, float Pitch) Pose;
    }

    // Only decode models which survive projection and occlusion. Limit work per
    // frame while panning and release bitmaps when the map leaves the window.
    private async Task Decode((string Name, bool Detailed) key, int generation)
    {
        var model = await MapModels.TryLoad(key.Name, key.Detailed);
        decoding.Remove(key);
        if (model == null) missing.Add(key);
        else if (generation == sceneGeneration) landmarks[key] = new(model);
        InvalidateVisual();
    }

    private int sceneGeneration;
    private readonly HashSet<(string, bool)> decoding = [];
    private void ReleaseLandmarks()
    {
        sceneGeneration++;
        foreach (var entry in landmarks.Values) entry.Image?.Dispose();
        landmarks.Clear();
    }

    private bool DrawModel(DrawingContext dc, string name, Point at, double size, double elevation, bool detail)
    {
        var key = (name, detail);
        if (!landmarks.TryGetValue(key, out var entry))
        {
            if (decoding.Count < 3 && !missing.Contains(key) && decoding.Add(key))
                _ = Decode(key, sceneGeneration);
            return false;
        }
        entry.Used = frame;
        int pixels = detail ? 288 : 76;
        // Nearby instances share a pose at low magnification.
        var pose = ((float)Math.Round(yaw, detail ? 2 : 1), detail ? (float)Math.Round(elevation, 2) : .5f);
        if (entry.Image == null || entry.Pose != pose)
        {
            entry.Image ??= new(new PixelSize(pixels, pixels), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            var data = raster.Draw(entry.Model, pixels, pixels, pose.Item1, pose.Item2, 0, 0, 1, 0, 0);
            using var buffer = entry.Image.Lock();
            for (int i = 0; i < pixels; i++) Marshal.Copy(data, i * pixels, buffer.Address + i * buffer.RowBytes, pixels);
            entry.Pose = pose;
        }
        dc.DrawImage(entry.Image, new Rect(at.X - size / 2, at.Y - size / 2, size, size));
        return true;
    }

    private void DrawGenesis(DrawingContext dc, Rect rect, Camera camera, Func<Km, Point> screen, double radius)
    {
        if (Body?.Id != "Nyx1") return;
        var beam = new Pen(DashboardTheme.Cyan, Math.Clamp(radius * .002, 1, 4));
        var glow = new Pen(DashboardTheme.Line, beam.Thickness * 4);
        foreach (var axis in MapModels.Genesis)
        {
            var p = camera.Project(axis);
            if (p.Z < 0 && (1 - p.Z * p.Z) * 1.075 * 1.075 < 1) continue;
            var top = screen(p * (Body.Radius * 1.075));
            var foot = screen(p * Body.Radius);
            var size = Math.Clamp(radius * .035, 7, 130);
            if (!rect.Inflate(size).Intersects(new Rect(foot, top).Normalize().Inflate(1))) continue;
            if (p.Z >= 0)
            {
                dc.DrawLine(glow, foot, top);
                dc.DrawLine(beam, foot, top);
            }
            if (!DrawModel(dc, "terraformer", top, size, Math.Asin(Math.Clamp(p.Z, -1, 1)), size > 58))
                dc.DrawEllipse(Cyan, null, top, 1.8, 1.8);
        }
    }
}

public sealed partial class NavigationView
{
    internal readonly HologramCanvas SiteCanvas = new();
    private int modelRequest;

    private void HideModel()
    {
        if (!ModelViewer.IsVisible) return;
        modelRequest++;
        ModelViewer.IsVisible = false;
        SiteCanvas.SetModel(null);
    }

    private async Task ShowModel()
    {
        if (selected == null) return;
        var name = selected.Id == "Nyx1" ? "terraformer" : MapModels.Paths.GetValueOrDefault(selected.Id);
        if (name == null) return;
        Follow.IsChecked = false;
        var ticket = ++modelRequest;
        ModelViewer.IsVisible = true;
        ModelTitle.Text = Appearance.Translate("Loading model…");
        var title = selected.Id == "Nyx1" ? "Nyx 1 · Terraformer" : selected.Name;
        var model = await MapModels.TryLoad(name, true);
        if (ticket != modelRequest) return;
        ModelTitle.Text = model == null ? Appearance.Translate("Model unavailable") : title;
        SiteCanvas.Reset(false);
        SiteCanvas.SetModel(model);
    }
}
