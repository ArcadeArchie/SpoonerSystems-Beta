using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Organization_reporting_includes_branches_and_ignores_absent_members()
    {
        using var doc = JsonDocument.Parse("""
            {"chart":{"br":[{"id":"b","name":"Mining"}],"par":{"b":"a","c":"b","d":"unknown"}},
             "members":[{"fid":"a","name":"Lead"},{"fid":"c","name":"Pilot"},{"fid":"d","name":"New"}]}
            """);
        Assert.Equal(["Mining   →   Lead","Pilot   →   Mining"],DesktopSettings.ReportingLines(doc.RootElement));
    }

    [Fact]
    public void Boost_warns_on_low_and_depletion_and_rearms_after_recovery()
    {
        var monitor = new VoiceAlerts();
        var options = new VoiceOptions { Enabled = true };
        string? Check(int reserve, int now, string name = "A") => monitor.Tick(
            Frame($$"""{"vehicle":{"name":"{{name}}","flight":{"boost":{"reserves":{{reserve}} } } } }"""),
            options, now, false, null);
        Assert.Null(Check(0,1));
        Assert.Null(Check(45,2));
        Assert.Null(Check(25,3));
        Assert.Equal("boost",Check(24,4));
        Assert.Null(Check(2,5));
        Assert.Equal("boostout",Check(0,6));
        Assert.Null(Check(15,7));
        Assert.Null(Check(20,16));
        Assert.Null(Check(41,17));
        Assert.Equal("boost",Check(20,18));
        Assert.Null(Check(0,19,"B"));
        foreach (var pack in VoicePlayer.Packs)
        foreach (var clip in new[] {"boost","boostout"})
            Assert.True(File.Exists(VoicePlayer.Clip(new VoiceOptions {Pack = pack},clip)));
    }

    [Fact]
    public void Hangar_slots_and_salvage_limits_follow_the_bundled_tables()
    {
        Assert.Equal(240,ShipLab.Ships.EnumerateObject().Count());
        var ship = ShipLab.Ships.Field("aegs_avenger_stalker");
        foreach (var slot in ship.Rows("slots"))
            Assert.Contains(ShipLab.Compatible(slot),c => c.Id == slot.Str("id"));
        var rig = ShipLab.Rigs["drak_vulture"];
        var small = ShipLab.Yield(rig,ShipLab.Wrecks.Field("aegs_avenger_stalker"));
        Assert.True(small.Fits);
        Assert.Equal(613.9 * .00277,small.Rmc,6);
        Assert.Equal(861.7 * .0027 * 1.4,small.High,6);
        var large = ShipLab.Yield(rig,ShipLab.Wrecks.Field("aegs_hammerhead"));
        Assert.False(large.Fits);
        Assert.Equal(0,large.High);
        Assert.True(large.Rmc > 0);
        foreach (var action in ShipLab.Salvage.Field("keys").EnumerateObject())
            Assert.True(DashboardServer.IsDashboardAction(action.Name),action.Name);
    }

    [Fact]
    public async Task Native_ship_tabs_open_at_minimum_width()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            var w = new MainWindow(null);
            w.Show();
            try
            {
                w.Width = w.MinWidth;
                foreach (var tab in new[] {w.HangarPage,w.SalvagePage,w.DeckPage})
                {
                    tab.IsSelected = true;
                    Render(w,tab.Name!);
                    Assert.IsAssignableFrom<Control>(tab.Content);
                    Assert.NotEmpty(w.GetVisualDescendants().OfType<TextBlock>());
                }
                w.SystemsPage.IsSelected = true;
                w.SetLite(true);
                w.HangarPage.IsSelected = true;
                Render(w,"Hangar-lite");
                Assert.DoesNotContain(w.GetVisualDescendants().OfType<HologramView>(), h => h.IsVisible);
            }
            finally { w.Close(); }
        },CancellationToken.None);
    }
}
