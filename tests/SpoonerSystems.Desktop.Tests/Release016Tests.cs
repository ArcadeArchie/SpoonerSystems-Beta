using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using System.Text.Json;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Live_clock_ignores_disconnects_and_suspend_gaps()
    {
        var clock = new Playtime();
        clock.Tick(true, 10);
        clock.Tick(true, 1010);
        clock.Tick(false, 2000);
        clock.Tick(true, 5000);
        clock.Tick(true, 17000);
        clock.Tick(true, 17500);
        Assert.Equal(1500, clock.Milliseconds);
    }

    [Fact]
    public void Quality_combines_effects_within_each_material_range()
    {
        var data = JsonSerializer.Deserialize<JsonElement>("""
            {"p":[{"fx":[["Shield","x",0,1000,1.0,1.2],["Heat","+",500,1000,2,4]]},
                  {"fx":[["Shield","x",500,1000,1.1,1.4],["Heat","+",500,1000,3,6]]}]}
            """);
        Assert.Equal("Shield  0%", BlueprintCatalog.QualityEffects(data, 0));
        Assert.Equal("Shield  +21%   ·   Heat  +5", BlueprintCatalog.QualityEffects(data, 500));
        Assert.False(DesktopSettings.OperationTime("2026-02-29 12:00", out _));
        Assert.True(DesktopSettings.OperationTime("2028-02-29 12:00", out _));
    }

    [Fact]
    public async Task Device_edits_native_board_and_keeps_a_recoverable_copy()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpDevice-");
        try
        {
            await session.Dispatch(() =>
            {
                var window = new MainWindow(Path.Combine(temp.FullName, "desktop.json"));
                window.Show();
                try
                {
                    JsonElement State() => JsonSerializer.SerializeToElement(window.DeviceState(new(), 0), Json);
                    var board = State().Field("desktop");
                    var before = board.Field("board").Deserialize<BoardLayout>(Json)!;
                    var next = before with { Tiles = before.Tiles.AsEnumerable().Reverse().ToList() };
                    void Change(BoardLayout value) => window.ApplyDeviceChange(JsonSerializer.SerializeToElement(
                        new { board = new { key = board.Str("key"), before, next = value } }, Json));
                    Change(next);
                    Assert.Equal(next.Tiles[0].Id, State().Field("desktop").Field("board").Field("tiles")[0].Str("id"));
                    Change(new([new("keys", 12)]));
                    Assert.Equal(next.Tiles.Count, State().Field("desktop").Field("board").Field("tiles").GetArrayLength());
                    window.RestoreDeviceLayouts();
                    Assert.Equal(before.Tiles[0].Id, State().Field("desktop").Field("board").Field("tiles")[0].Str("id"));
                    window.ApplyDeviceChange(JsonSerializer.Deserialize<JsonElement>("""
                        {"k":"psa.flight.ctrlFavs","p":[[[],"arr",["v_self_destruct"],["v_lights"],[],"hash"]]}
                        """));
                    var favs = State().Field("k").Str("psa.flight.ctrlFavs");
                    Assert.DoesNotContain("v_self_destruct", favs);
                    Assert.DoesNotContain("v_lights", favs);
                    window.ApplyDeviceChange(JsonSerializer.Deserialize<JsonElement>("""{"page":"foot"}"""));
                    Assert.True(window.FootPage.IsSelected);
                    Assert.Equal("foot", State().Str("page"));
                    window.ApplyDeviceChange(JsonSerializer.Deserialize<JsonElement>("""{"page":"blueprints"}"""));
                    Assert.True(window.BlueprintPage.IsSelected);
                    Assert.Equal("blueprints", State().Str("page"));
                }
                finally { window.Close(); }
            }, CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task Wheel_landing_drawer_and_settings_search_are_reachable()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(async () =>
        {
            var window = new MainWindow(null);
            window.Show();
            try
            {
                Assert.True(window.OpenWheel.IsVisible);
                Click(window.OpenWheel);
                Assert.True(window.WheelLayer.IsVisible);
                Assert.True(window.Radial.Children.Count > 1);
                Render(window, "ship-wheel");
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Assert.False(window.WheelLayer.IsVisible);
                window.ShowSnapshot(new(Live: Frame("""{"vehicle":{"flight":{"gear":"retracted"}}}""")));
                window.ShowSnapshot(new(Live: Frame("""{"vehicle":{"flight":{"gear":"deploying","radarAlt":31}}}""")));
                Assert.True(window.LandingDrawer.IsHitTestVisible);
                window.FootPage.IsSelected = true;
                Assert.False(window.LandingDrawer.IsHitTestVisible);
                Click(window.OpenWheel);
                Assert.True(window.Radial.Children.Count > 1);
                window.SystemsPage.IsSelected = true;
                window.FindSetting.Text = "Lite mode";
                await Until(() => window.SettingMatches.Children.OfType<Button>().Any());
                Click(window.SettingMatches.Children.OfType<Button>().First());
                await Until(() => !window.SettingMatches.IsVisible);
                Assert.False(window.WheelLayer.IsVisible);
                window.KeysPage.IsSelected = true;
                Click(window.FindInput);
                window.KeyPressQwerty(PhysicalKey.U, RawInputModifiers.None);
                Assert.Equal("u", window.Search.Text);
                Assert.False(window.ApplyKey.IsEnabled);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }
}
