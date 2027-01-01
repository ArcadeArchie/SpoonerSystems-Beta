using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Hologram_closeups_reduce_pixel_work_only_during_interaction()
    {
        var bounds = new Size(1000, 600);
        Assert.Equal(1, HologramCanvas.Resolution(bounds, 1, true));
        Assert.Equal(.8, HologramCanvas.Resolution(bounds, 2, true));
        Assert.Equal(.65, HologramCanvas.Resolution(bounds, 5, true));
        Assert.Equal(1.2, HologramCanvas.Resolution(bounds, 5, false));
        Assert.Equal(1, HologramCanvas.Resolution(new Size(300, 240), 5, true));
    }

    [Fact]
    public async Task Holograms_match_variants_decode_compressed_hulls_and_render_different_angles()
    {
        var catalog = HologramCatalog.Shared.Value;
        Assert.Equal(185, catalog.Choices.Length);
        var frame = JsonSerializer.Deserialize<Snapshot>("""
            {"live":{"vehicle":{"className":"AEGS_Gladius_Pirate"}}}
            """, Json)!;
        Assert.Equal("aegs_gladius", catalog.Match(frame.Live!.Vehicle));
        Assert.Null(catalog.Match(frame.Live.Vehicle! with { ClassName = "unmapped" }));
        var ship = await catalog.Build(frame, false, "", CancellationToken.None);
        var mesh = Assert.Single(ship.Parts).Mesh;
        Assert.InRange(mesh.Indices.Length, 9000, 3 * 85000);
        var raster = new HologramRaster();
        var front = raster.Draw(ship, 360, 240, 0, .35f, 0, 0, 1, 0, 0).ToArray();
        Assert.True(front.Count(p => p != 0) > 3000);
        Assert.False(front.SequenceEqual(raster.Draw(ship, 360, 240, 1.4f, .35f, 0, 0, 1, 0, 0)));
        Assert.Empty((await catalog.Build(frame, false, "../pilot", CancellationToken.None)).Parts);
    }

    [Fact]
    public void Hologram_bank_uses_short_heading_change_and_levels_on_landing()
    {
        var f = new Flight(100, 10, 10, 30, 1, null, null, null, false);
        var pose = FlightPose.Estimate(f, 359, .2, 0);
        Assert.InRange(pose.Bank, .05f, .2f);
        Assert.True(pose.Pitch > 0);
        Assert.True(FlightPose.Estimate(f with { Heading = 359 }, 1, .2, 0).Bank < 0);
        Assert.Equal(default, FlightPose.Estimate(f with { Landed = true }, 0, .1, .3f));
    }

    [Fact]
    public async Task Pilot_tracks_helmet_pack_weapon_and_injury_changes_without_inventing_missing_gear()
    {
        var catalog = HologramCatalog.Shared.Value;
        var frame = JsonSerializer.Deserialize<Snapshot>("""
            {"kit":{"Armor_Helmet":{"where":"on","mesh":"m_basl_combat_heavy_helmet_01"},
             "backpack":{"mesh":"rrs_combat_light_backpack_01"},"Armor_Torso":{"class":"Unknown","mesh":"../fake"}},
             "loadout":{"slots":[{"item":"behr_rifle_ballistic_01","slot":"wep_stocked_2","held":false}]},
             "injuries":{"armL":1}}
            """, Json)!;
        var model = await catalog.Build(frame, true, "Loadout", CancellationToken.None);
        Assert.Equal(["Unknown"], model.Missing);
        Assert.Single(model.Parts, p => p.Finish == Surface.Injury);
        var stored = Assert.Single(model.Parts, p => p.Finish == Surface.Tool);
        Assert.Equal(2, model.Parts.Count(p => p.Finish == Surface.Armor));
        frame.Loadout!.Slots![0] = frame.Loadout.Slots[0] with { Held = true };
        frame.Kit!["Armor_Helmet"] = frame.Kit["Armor_Helmet"] with { Where = "off" };
        model = await catalog.Build(frame, true, "Loadout", CancellationToken.None);
        var held = Assert.Single(model.Parts, p => p.Finish == Surface.Tool);
        Assert.NotEqual(stored.Pose, held.Pose);
        var palm = (held.Mesh.Mounts["grip"] * held.Pose).Translation;
        Assert.InRange(palm.Y, .86f, .88f);
        Assert.Single(model.Parts, p => p.Finish == Surface.Armor);
        model = await catalog.Build(frame, true, "Skeleton", CancellationToken.None);
        Assert.Equal(5, model.Parts.Count(p => p.Finish == Surface.Bones));
        Assert.Single(model.Parts, p => p.Finish == Surface.Injury);
    }

    [Fact]
    public async Task Native_holograms_follow_telemetry_and_allow_inspection_in_panels_and_mfds()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(async () =>
        {
            var window = new MainWindow(null);
            window.Show();
            HologramView Panel(string name) => ((DashboardPanel)window.Board.Panels[name].Child!).Hologram!;
            try
            {
                window.ShowSnapshot(FlightSample);
                Render(window, "loading-hull");
                var ship = Panel("hull3d");
                await Until(() => ship.Canvas.Ready);
                var compass = Assert.Single(ship.GetVisualDescendants().OfType<Compass>());
                Assert.Equal(ship.Canvas.Bounds.Size, compass.Bounds.Size);
                Assert.True(ship.Canvas.FitDial);
                Assert.Equal(new double?[] { 84, 71, 80, 69 }, compass.ShieldFaces);
                Assert.Equal("DRAK CUTLASS BLACK", ship.Canvas.Model!.Label);
                Render(window, "ship-hologram");
                var pos = ship.Canvas.TranslatePoint(new Point(64,55), window)!.Value;
                window.MouseDown(pos, MouseButton.Left);
                window.MouseMove(pos + new Vector(72,20));
                window.MouseUp(pos + new Vector(72,20), MouseButton.Left);
                await Until(() => ship.Canvas.Ready);
                Render(window, "ship-rotated");
                var edge = ship.Canvas.TranslatePoint(new Point(5, 6), window)!.Value;
                window.MouseWheel(edge, new Vector(0, 3));
                Assert.True(ship.Canvas.Zoom > 1);
                Assert.False(ship.Canvas.Ready);
                await Until(() => ship.Canvas.Ready);
                Assert.Equal(default, ship.Canvas.PanOffset);
                window.MouseWheel(pos, new Vector(0, -2));
                Assert.Equal(default, ship.Canvas.PanOffset);
                ship.Selector.SelectedIndex = 1;
                await Until(() => ship.Canvas.Ready);
                Assert.Equal(1, ship.Canvas.Zoom);
                Assert.Equal("AEGS AVENGER STALKER", ship.Canvas.Model!.Label);
                ship.Selector.SelectedIndex = 0;
                window.GroundPage.IsSelected = true;
                window.ShowSnapshot(SampleFor("Ground"));
                Render(window, "rover-loading");
                await Until(() => ship.Canvas.Ready);
                Assert.Equal("RSI URSA ROVER", ship.Canvas.Model!.Label);
                window.FootPage.IsSelected = true;
                window.ShowSnapshot(SampleFor("On Foot"));
                Render(window,"pilot-loading");
                var pilot = Panel("pilot3d");
                await Until(() => pilot.Canvas.Ready);
                Assert.Empty(pilot.Canvas.Model!.Missing);
                Render(window, "pilot-hologram");
                window.FloatPanel("pilot3d");
                var pop = window.Floating.Single();
                var detail = ((DashboardPanel)pop.Board.Panels["pilot3d"].Child!).Hologram!;
                pop.Width = 560;
                pop.Height = 800;
                Render(pop, "pilot-pop-loading");
                await Until(() => detail.Canvas.Ready);
                Render(pop, "pilot-pop");
                window.MfdPage.IsSelected = true;
                window.SelectScreen(0,"pilot3d");
                Render(window,"mfd-loading");
                var display = Panel("mfd1");
                display.Selector.SelectedIndex = 2;
                await Until(() => display.Canvas.Ready);
                Assert.Equal("Skeleton", display.Canvas.Model!.Label);
                Render(window,"mfd-hologram");
                window.SelectScreen(0,"self");
                Assert.Null(display.Canvas.Model);
            }
            finally { window.Close(); }
            return true;
        }, CancellationToken.None);
    }
}
