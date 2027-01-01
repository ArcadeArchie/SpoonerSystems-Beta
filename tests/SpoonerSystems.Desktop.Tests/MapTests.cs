using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using SkiaSharp;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    private const double Epoch = 1797956859;
    private static Site At(string name) => StarAtlas.Resolve(name)!;
    [Fact]
    public void Map_terrain_changes_lighting_at_the_same_surface_coordinate()
    {
        using var globe = new GlobeShader();
        using var stream = typeof(MapScene).Assembly.GetManifestResourceStream("surface.stanton1")!;
        using var texture = SKBitmap.Decode(stream);
        int x = texture.Width * 3 / 4, y = texture.Height / 2;
        var camera = Camera.Orbit(((x + .5) / texture.Width - 1) * Math.Tau,
            (.5 - (y + .5) / texture.Height) * Math.PI);
        using var bitmap = new SKBitmap(1,1);
        using var canvas = new SKCanvas(bitmap);
        using var shader = globe.Create("Stanton1", camera, new Point(.5,.5), 512);
        Assert.NotNull(shader);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawPaint(paint);
        var flatRed = texture.GetPixel(x,y).Red * (.28 + .85 * .64) + 3;
        Assert.True(Math.Abs(bitmap.GetPixel(0,0).Red - flatRed) > 3);
    }

    [Fact]
    public async Task Map_sun_changes_from_warm_to_cool_across_systems()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            var scene = new MapScene();
            var window = new Window { Width = 800, Height = 560, Content = scene };
            window.Show();
            try
            {
                SKColor Sun(string system)
                {
                    scene.SystemView(system);
                    Render(window, "map-" + system);
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    using var stream = new MemoryStream();
                    frame.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    using var image = SKBitmap.Decode(stream.ToArray());
                    return image.GetPixel(image.Width / 2 + 5, image.Height / 2);
                }

                Render(window, "map-systems");
                var stanton = Sun("stanton");
                var pyro = Sun("pyro");
                var nyx = Sun("nyx");
                Assert.True(pyro.Red > pyro.Green && pyro.Green < stanton.Green);
                Assert.True(stanton.Red > stanton.Blue);
                Assert.True(nyx.Blue > nyx.Red);
                scene.FocusSite(At("Lorville"));
                Render(window, "map-hurston");
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }


    [Fact]
    public void Map_shader_keeps_the_correct_surface_for_each_queued_frame()
    {
        using var globe = new GlobeShader();
        // ArcCorp has no height map, so its center light is independent of terrain.
        using var stream = typeof(MapScene).Assembly.GetManifestResourceStream("surface.stanton3")!;
        using var texture = SKBitmap.Decode(stream);
        // Aim the center ray at a texel center in the wrapped half of the image.
        int x = texture.Width * 3 / 4, y = texture.Height / 2;
        var camera = Camera.Orbit(((x + .5) / texture.Width - 1) * Math.Tau,
            (.5 - (y + .5) / texture.Height) * Math.PI);
        var center = new Point(32.5, 32.5);
        using var planet = globe.Create("Stanton3", camera, center, 32);
        using var giant = globe.Create("Stanton2", camera, center, 32);
        Assert.NotNull(planet);
        Assert.NotNull(giant);
        using var bitmap = new SKBitmap(65, 65);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { Shader = planet };
        canvas.DrawPaint(paint);
        var expected = texture.GetPixel(x, y);
        var actual = bitmap.GetPixel(32, 32);
        const double light = .28 + .85 * .64;
        Assert.InRange(Math.Abs(actual.Red - (expected.Red * light + 3)), 0, 2);
        Assert.InRange(Math.Abs(actual.Green - (expected.Green * light + 7)), 0, 2);
        Assert.InRange(Math.Abs(actual.Blue - (expected.Blue * light + 14)), 0, 2);
        paint.Shader = giant;
        canvas.DrawPaint(paint);
        Assert.InRange(Math.Abs(bitmap.GetPixel(32, 32).Red - (205 * light + 3)), 0, 2);
    }

    [Fact]
    public async Task Map_keeps_the_same_surface_detail_when_a_drag_ends()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            var scene = new MapScene();
            var window = new Window { Width = 640, Height = 480, Content = scene };
            window.Show();
            try
            {
                scene.FocusSite(At("Lorville"));
                scene.Magnify(4);
                byte[] Frame()
                {
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    using var stream = new MemoryStream();
                    frame.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    return stream.ToArray();
                }

                var before = Frame();
                var end = new Point(420, 200);
                window.MouseDown(new Point(320, 240), MouseButton.Left);
                window.MouseMove(end);
                var dragging = Frame();
                window.MouseUp(end, MouseButton.Left);
                Assert.NotEqual(before, dragging);
                Assert.Equal(dragging, Frame());
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public void Map_loads_all_systems_resolves_hierarchies_and_distinguishes_ambiguous_names()
    {
        Assert.Equal(1553 + 29 * 6, StarAtlas.Places.Length);
        Assert.Equal(55, StarAtlas.Drives.Length);
        Assert.Equal(29, StarAtlas.Bodies.Length);
        Assert.All(StarAtlas.Places, p => Assert.True(p.Global(Epoch).Length > 0));
        Assert.Null(StarAtlas.Resolve("Stanton Gateway"));
        Assert.Equal("nyx", StarAtlas.Resolve("Stanton Gateway", "nyx")!.SystemId);
        Assert.Equal("RR_ARC_L1", At("ARC-L1").Id);
        Assert.Equal("Stanton1", At("Lorville - TDD").Body);
        Assert.Equal("Nyx_Levski", At("place:Levski").Id);
        Assert.All(RefineryStation.Known, station =>
        {
            var system = StarAtlas.SystemOf(station.SystemName);
            Assert.Equal(system, StarAtlas.Resolve(station.Name, system)?.SystemId);
        });
        var game = JsonSerializer.Deserialize<Snapshot>("""
            {"live":{"actor":{"location":["Stanton","Hurston","Lorville","Inside hangar"]}}}
            """, Json)!;
        Assert.Equal("Lorville", StarAtlas.Locate(game, Epoch)!.Name);
        var p = At("Lorville").Global(Epoch) * 1000;
        var fix = game with { Fix = new(p.X, p.Y, p.Z, Epoch) };
        var location = StarAtlas.Locate(fix, Epoch)!;
        Assert.Equal("fix", location.Id);
        Assert.True((location.Position - At("Lorville").Position).Length < .000001);
        Assert.Equal("Lorville", StarAtlas.Locate(fix, Epoch + 100)!.Name);
        Assert.Equal("Lorville", StarAtlas.Locate(fix with { Hop = new("Area18", 1, Epoch+1) }, Epoch+2)!.Name);
        Assert.Null(StarAtlas.Locate(new(Fix: fix.Fix), Epoch));
    }

    [Fact]
    public void Map_camera_and_saved_markers_preserve_three_dimensional_surface_coordinates()
    {
        var camera = Camera.Orbit(.3, -.65);
        var p = new Km(23.4321, -177.221, 280.9);
        var q = camera.Project(p);
        Assert.True((p - camera.Normal(q.X, q.Y, q.Z)).Length < 1e-8);
        foreach (var name in new[] { "Lorville", "Area18", "Amity Gables", "Levski" })
        {
            var site = At(name);
            var point = SavedPoint.Create(site, Epoch, "Mine", "Test");
            var result = point.Convert()!;
            Assert.True((result.Position - site.Position).Length < .000001);
            Assert.True(result.DistanceTo(site, Epoch+3600) < .000001);
        }
    }

    [Fact]
    public void Map_routes_avoid_body_intersections_and_traverse_matching_gates_in_order()
    {
        var drive = StarAtlas.Drives[0];
        var course = NavigationRoute.Plot(At("Lorville"), [At("Area18"), At("Levski"), At("Checkmate")], drive, Epoch)!;
        Assert.NotNull(course);
        Assert.Equal(["nyx","pyro"], course.Legs.Where(l => l.Mode == "Gate").Select(l => l.To.SystemId));
        Assert.Equal("Checkmate", course.Legs.Last().To.Name);
        Assert.True(course.Seconds > 180);
        Assert.All(course.Legs.Where(l => l.Mode != "Gate"), leg =>
        {
            foreach (var planet in StarAtlas.Bodies.Where(p => p.SystemId == leg.From.SystemId))
                Assert.True(NavigationRoute.Clearance(leg.Start, leg.End, planet.Position) >= planet.Radius - .001, planet.Id);
        });
        var side = At("Stanton1_OM1");
        var opposite = At("Stanton1_OM2");
        var around = NavigationRoute.Plot(side, [opposite], drive, Epoch)!;
        Assert.Equal(2, around.Legs.Length);
        Assert.Equal("orbital", around.Legs[0].To.Kind);
        Assert.Equal(2 * drive.Seconds(around.Distance / 2) + drive.Cool, around.Seconds, 5);
        var nearby = side with { Id = "nearby", Position = side.Position + new Km(0,0,9) };
        Assert.Equal("Fly", Assert.Single(NavigationRoute.Plot(side, [nearby], drive, Epoch)!.Legs).Mode);
    }

    [Fact]
    public void Map_objectives_use_pin_coordinates_or_explicit_locations_and_keep_manifest_order()
    {
        var job = new Mission("a","Shipment",null,null,null,["Collect 8 SCU of Iron from Lorville", "Deliver 8 SCU of Iron to Area18"]);
        Assert.Equal(["Lorville","Area18"], MapDestinations.ForMission(job,null).Select(x => x.Place!.Name));
        var combined = job with { Objectives = ["Collect from Lorville on Hurston and deliver to August Dunlow Spaceport."] };
        Assert.Equal(["Lorville","Orison"], MapDestinations.ForMission(combined,null).Select(x => x.Place!.Name));
        var pins = MapDestinations.ForMission(job with { Pins = [
            new("Stanton1", [500,600,700], null, "drop", "d", null),
            new("Stanton3", [0,0,801], null, "pick", "p", null)] }, null);
        Assert.Equal("Stanton3", pins.First().Place!.Frame);
        var manifest = new Manifest { Capacity = 5, Loads = [new("Iron","Lorville","Area18",8)] };
        Assert.Equal(["Lorville","Area18","Lorville","Area18"], manifest.Visits().Select(x => x.Location));
    }

    [Fact]
    public async Task Map_renders_orbit_and_surface_views_and_shares_marker_changes()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var dir = Directory.CreateTempSubdirectory("SpoonerMap-");
        string[] names = ["SPOONER_TEST_ROOT", "SPOONER_TEST_LOG", "SPOONER_TEST_TELEMETRY_PORT", "SPOONER_TEST_SOCIAL_PORT"];
        var original = names.ToDictionary(x => x, Environment.GetEnvironmentVariable);
        var host = new DesktopHost();
        try
        {
            foreach (var name in names) Environment.SetEnvironmentVariable(name, null);
            Environment.SetEnvironmentVariable("SPOONER_TEST_ROOT", dir.FullName);
            var url = await host.StartAsync();
            await session.Dispatch(async () =>
            {
                var window = new MainWindow(Path.Combine(dir.FullName,"desktop.json"));
                window.Show();
                var run = window.ConnectAsync(Task.FromResult(url));
                try
                {
                    await Until(() => window.Save.IsEnabled);
                    window.MapPage.IsSelected = true;
                    var map = window.Navigation;
                    Render(window, "system-map");
                    Assert.Equal(MapScene.AllSystems, map.Scene.SystemId);
                    var size = map.Scene.Bounds.Size;
                    var factor = Math.Min(size.Width, size.Height) * .46 / 14;
                    var star = map.Scene.TranslatePoint(new Point(size.Width/2 - 9*factor, size.Height/2 + 3*Math.Sin(.88)*factor), window)!.Value;
                    window.MouseDown(star, MouseButton.Left);
                    window.MouseUp(star, MouseButton.Left);
                    Assert.Equal("stanton", map.Scene.SystemId);
                    Click(map.Overview);
                    Assert.Equal(MapScene.AllSystems, map.Scene.SystemId);
                    Assert.True(map.List.ItemCount > 20);
                    map.Query.Text = "Lorville";
                    await Until(() => map.List.ItemCount == 1);
                    map.List.SelectedIndex = 0;
                    Assert.Equal("Stanton1", map.Scene.Body?.Id);
                    Click(map.Start);
                    Render(window, "globe");
                    var center = new Rect(map.Scene.Bounds.Size).Center;
                    var surface = map.Scene.SurfacePoint(center)!;
                    Assert.True((surface.Position.Unit - At("Lorville").Position.Unit).Length < 1e-8);
                    Assert.Null(map.Scene.SurfacePoint(new Point(1,1)));
                    var pos = map.Scene.TranslatePoint(new Point(120,130), window)!.Value;
                    window.MouseDown(pos, MouseButton.Left);
                    window.MouseMove(pos + new Vector(120, -40));
                    window.MouseUp(pos + new Vector(120, -40), MouseButton.Left);
                    Click(map.Plus);
                    Assert.True(map.Scene.Zoom > 1);
                    Render(window, "rotated");
                    Assert.True((surface.Position - map.Scene.SurfacePoint(center)!.Position).Length > 100);
                    map.Mode.SelectedIndex = 3;
                    await Until(() => map.Mark.IsEnabled);
                    map.MarkerName.Text = "Delivery pad";
                    map.Note.Text = "Test";
                    Click(map.Mark);
                    await Until(() => map.Mode.SelectedIndex == 2 && map.List.ItemCount == 1);
                    var doc = await window.Feeds.GetFromJsonAsync<MarkerList>("api/marks");
                    Assert.Equal("Delivery pad", Assert.Single(doc!.Marks).Name);
                    map.Mode.SelectedIndex = 3;
                    map.MarkerName.Text = "Updated";
                    map.Update(new Snapshot(), force: true);
                    await Until(() => map.Mark.IsEnabled);
                    Assert.Equal("Updated", map.MarkerName.Text);
                    Click(map.Mark);
                    await Until(() => map.Mode.SelectedIndex == 2 && map.Title.Text == "Updated");
                    map.Mode.SelectedIndex = 3;
                    Click(map.Guide);
                    await Until(() => map.GuideTarget?.Name == "Updated");
                    window.FlightPage.IsSelected = true;
                    window.ShowSnapshot(new(Place:new("Lorville","Stanton",null,null)));
                    Assert.Equal("Updated",window.overlay.Route?.Card.Title);
                    window.MapPage.IsSelected = true;
                    await Until(() => map.Mark.IsEnabled);
                    map.Mode.SelectedIndex = 3;
                    Click(map.Guide);
                    await Until(() => map.GuideTarget == null);
                    Click(map.Delete);
                    await Until(() => map.Mode.SelectedIndex == 2 && map.List.ItemCount == 0);
                    map.Query.Text = "Levski";
                    await Until(() => map.Mode.SelectedIndex == 0 && map.List.ItemCount == 1);
                    map.List.SelectedIndex = 0;
                    Click(map.Plot);
                    Assert.Contains(map.Scene.Route!.Legs, l => l.Mode == "Gate");
                    Render(window, "map-course");
                    window.Width = window.MinWidth;
                    window.Height = window.MinHeight;
                    Render(window, "map-small");
                    Assert.True(map.Hints.Bounds.Left >= map.Status.Bounds.Right);
                    var gate = Array.FindIndex(map.Scene.Route.Legs, leg => leg.Mode == "Gate");
                    map.List.SelectedIndex = gate;
                    Assert.Equal("nyx", map.Scene.SystemId);
                    Assert.Equal(gate, map.List.SelectedIndex);
                    map.Update(new Snapshot(), force: true);
                    Assert.Equal(gate, map.List.SelectedIndex);
                    Click(map.Back);
                    Assert.Null(map.Scene.Route);
                }
                finally { window.Close(); }
                await run.WaitAsync(TimeSpan.FromSeconds(4));
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            await host.DisposeAsync();
            foreach (var (name, value) in original) Environment.SetEnvironmentVariable(name, value);
            dir.Delete(true);
        }
    }
}
