using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    private static Snapshot InstrumentFrame() => JsonSerializer.Deserialize<Snapshot>("""
        {
          "live": {
            "actor":{"name":"Pilot","locomotion":"on_foot","location":["Stanton","Daymar"],"crimestat":0,
              "vitals":{"oxygen":{"cur":40,"max":80},"health":{"cur":80,"max":100},"bodyTemp":{"cur":310.15,"max":320},
              "pressure":101.325,"heartRate":80,"thirst":{"cur":0,"max":100},"intox":0},
              "env":{"breathable":false,"temp":-12.5,"radiation":0}},
            "vehicle":{"name":"Test Rover","type":"ground","mode":"scm","health":0.92,
              "ann":{"pwr":"nominal","misl":"major_flashing","hit":"minor_on"},
              "power":{"engines":true,"shield_generators":false},"shields":{"level":44,"faces":[0,0.5,75,1]},
              "flight":{"speed":15,"heading":92,"radarAlt":0,"altEst":70,"g":{"cur":1.2,"max":3},
              "more":{"stability":true},"coupled":false,"vsi":-8.5,"boost":{"engaged":true,"reserves":0.7}},
              "qt":{"dest":"Orbital station","dist":83000,"eta":76,"spool":0.25,"calib":0.5}},
            "weapons":{"preset":2,"presetName":"Alpha","cm":{"decoy":3,"noise":0},"list":[
                {"name":"Repeater","ready":true,"powered":true,"inPreset":true}],
                "settings":{"staggered_fire":true,"fallback_convergence_distance":500}}
          },
          "kit":{"Armor_Helmet":{"class":"Helmet","where":"hook"}},
          "loadout":{"slots":[{"held":true,"name":"Rifle","parts":[{"name":"Scope"}]}]},
          "events":[{"t":1730000000,"type":"vehicle_destroyed","name":"Mock","reason":"Collision"}],
          "ships":{"Example":["Fighter",5,1]},"injuries":{"leg":2}
        }
        """, Json)!;

    [Fact]
    public void Instruments_normalize_units_and_clear_absent_data_without_losing_zeroes()
    {
        var data = new Readings(InstrumentFrame());
        string Value(string screen, string label) => data.Instrument(screen).Lines.First(r => r.Label == label).Value;
        Assert.Equal(54, data.Kph);
        Assert.Equal(0, data.Clearance);
        Assert.Equal([0d, 50d, 75d, 100d], data.Faces);
        Assert.Equal("1.00 atm", Value("environment", "Pressure"));
        Assert.Equal("37.0 °C", Value("vitals", "Body temp"));
        Assert.Equal("0%", Value("vitals", "Hydration"));
        Assert.Equal("50%", Value("vitals", "Oxygen"));
        Assert.Equal("0", Value("weapons", "NOISE"));
        Assert.Equal("ON", Value("config", "Stagger fire"));
        Assert.Equal("00:01:16", Value("quantum", "ETA"));
        Assert.Equal("83 km", Value("quantum", "Distance"));
        Assert.Contains("HELMET OFF", data.SuitStatus.Text);
        Assert.Equal(Tone.Danger, data.Warning?.Tone);
        Assert.Equal("Rifle", data.Instrument("kit").Headline);
        Assert.Equal("Scope", Value("kit", "Attachment"));
        var offline = new Readings(new());
        Assert.Null(offline.Warning);
        Assert.Equal("—", offline.Instrument("drive").Headline);
        Assert.Empty(offline.Faces);
        Assert.DoesNotContain("NOMINAL", offline.SuitStatus.Text);
    }

    [Fact]
    public async Task Auto_page_follows_telemetry_changes_and_respects_manual_navigation()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            var window = new MainWindow(null);
            window.Show();
            try
            {
                var sample = InstrumentFrame();
                var live = sample.Live!;
                var rover = sample with { Live = live with { Actor = live.Actor! with { Locomotion = "seated" } } };
                var ship = rover with { Live = rover.Live! with { Vehicle = live.Vehicle! with { Type = "spaceship" } } };
                window.ShowSnapshot(sample);
                Assert.True(window.FlightPage.IsSelected);
                window.Follow.IsChecked = true;
                Click(window.Follow);
                Assert.True(window.FootPage.IsSelected);
                window.ShowSnapshot(rover);
                Assert.True(window.GroundPage.IsSelected);
                window.ShowSnapshot(ship);
                Assert.True(window.FlightPage.IsSelected);
                window.FootPage.IsSelected = true;
                window.ShowSnapshot(ship);
                Assert.True(window.FootPage.IsSelected);
                Click(window.EditLayout);
                window.ShowSnapshot(rover);
                Assert.True(window.FootPage.IsSelected);
                Click(window.CancelLayout);
                window.MfdPage.IsSelected = true;
                window.ShowSnapshot(rover);
                Assert.True(window.MfdPage.IsSelected);
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                Render(window, "mfd-minimum");
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Dashboard_pages_switch_with_telemetry_and_remember_mfd_slots()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("InstrumentTests-");
        try
        {
            await session.Dispatch(() =>
            {
                string path = Path.Combine(temp.FullName, "desktop.json");
                var window = new MainWindow(path);
                window.Show();
                try
                {
                    window.ShowSnapshot(FlightSample);
                    Render(window, "flight-deck");
                    window.FootPage.IsSelected = true;
                    window.ShowSnapshot(SampleFor("On Foot"));
                    Render(window, "foot");
                    Assert.True(window.Board.Panels["vitals"].IsVisible);
                    Assert.Equal("Demo pilot", window.VesselName.Text);
                    window.GroundPage.IsSelected = true;
                    window.ShowSnapshot(SampleFor("Ground"));
                    Render(window, "ground");
                    Assert.Equal("RSI Ursa Rover", window.VesselName.Text);
                    Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "63 km/h");
                    window.MfdPage.IsSelected = true;
                    window.ShowSnapshot(new());
                    Render(window, "mfd");
                    var first = (DashboardPanel)window.Board.Panels["mfd1"].Child!;
                    Assert.Equal("self", first.Screen);
                    Assert.All(window.Board.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is string), b => Assert.False(b.IsEnabled));
                    window.FloatPanel("mfd1");
                    var pop = window.Floating.Single().Board;
                    first.Picker!.SelectedIndex = 5;
                    Assert.Equal("shields", first.Screen);
                    Assert.Equal("shields", ((DashboardPanel)pop.Panels["mfd1"].Child!).Screen);
                    window.ShowSnapshot(InstrumentFrame());
                    Render(window, "mfd-live");
                    Assert.Equal("LIVE", window.SignalText.Text);
                    Assert.Contains("MISL", window.FlightHint.Text);
                    Assert.Contains(first.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "44%");
                    foreach (var name in DashboardPanel.Screens.Keys)
                    {
                        window.SelectScreen(1, name);
                        Assert.Equal(name, ((DashboardPanel)window.Board.Panels["mfd2"].Child!).Screen);
                    }
                    window.SelectScreen(1, "comms");
                    window.SelectScreen(2, "pilot3d");
                    window.Width = 930;
                    window.Height = 970;
                    Render(window, "mfd-square");
                    Assert.Equal(6, Grid.GetColumnSpan(window.Board.Panels["mfd1"]));
                    window.FootPage.IsSelected = true;
                    Assert.Contains("HELMET OFF", window.FlightHint.Text);
                    Click(window.EditLayout);
                    Click(window.HidePanel);
                    Click(window.SaveLayout);
                    Assert.False(window.Board.Panels["vitals"].IsVisible);
                    window.ShowSnapshot(new());
                    Assert.Equal("STANDBY", window.SignalText.Text);
                    Assert.DoesNotContain("HELMET OFF", window.FlightHint.Text);
                }
                finally { window.Close(); }
                var restored = new MainWindow(path);
                restored.Show();
                try
                {
                    restored.MfdPage.IsSelected = true;
                    Assert.Equal("shields", restored.MfdSlots[0]);
                    Assert.Equal("comms", restored.MfdSlots[1]);
                    Assert.Equal("pilot3d", restored.MfdSlots[2]);
                    restored.Width = 930;
                    restored.Height = 970;
                    restored.FootPage.IsSelected = true;
                    Render(restored, "foot-restored");
                    Assert.False(restored.Board.Panels["vitals"].IsVisible);
                }
                finally { restored.Close(); }
            }, CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }
}
