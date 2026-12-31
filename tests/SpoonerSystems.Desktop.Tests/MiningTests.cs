using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Mining_tables_resolve_shared_signatures_grades_mixed_clusters_and_locations()
    {
        Assert.Equal(26, MiningCatalog.Ores.Length);
        Assert.Equal(13, MiningCatalog.Minerals.Length);
        Assert.Equal(14, LaserSolver.Heads.Length);
        Assert.Equal(29, LaserSolver.Modules.Length);
        Assert.Equal(6, LaserSolver.Gadgets.Length);
        Assert.Equal(15.5, LaserSolver.Modules[0].Res);
        Assert.Equal(["itype", "panel", "roc"], MiningCatalog.Identify(4000, ScanZone.Anywhere).Select(x => x.Deposit.Key));
        Assert.Equal(["itype", "panel"], MiningCatalog.Identify(4000, ScanZone.Space).Select(x => x.Deposit.Key));
        Assert.Equal("roc", Assert.Single(MiningCatalog.Identify(4000, ScanZone.Surface)).Deposit.Key);
        Assert.DoesNotContain(MiningCatalog.Identify(3170 * 13, ScanZone.Anywhere), m => m.Deposit.Key == "quantainium");
        Assert.Contains("Quantainium + 1 × Stileron", MiningCatalog.Alternatives(6355, ScanZone.Surface));
        Assert.Contains("Quantainium", MiningCatalog.ForMaterial("Quantanium (Raw)")!.Name);
        Assert.Equal("hand_carinitepure", MiningCatalog.ForMaterial("Carinite (Pure)")!.Key);
        Assert.Equal(1, MiningCatalog.Grade(MiningCatalog.ForMaterial("Iron")!, 521));
        foreach (var ore in MiningCatalog.All)
        {
            Assert.NotEmpty(MiningCatalog.Composition(ore, true));
            Assert.NotEmpty(MiningCatalog.Composition(ore, false));
            if (ore.Ship) Assert.NotEmpty(MiningCatalog.Quality(ore));
        }
    }

    // Expected throttles from app/app-js/break_sums.js in 0.2.11.
    [Theory]
    [InlineData(0, 5049, 27, "Can break", 65.13788098693759)]
    [InlineData(0, 100, 20, "Short bursts", 5)]
    [InlineData(1, 18000, 0, "Needs 2 lasers", 62.06896551724138)]
    [InlineData(1, 32000, 0, "All 3 lasers", 73.5632183908046)]
    [InlineData(1, 42000, 0, "All 3 lasers", 96.55172413793103)]
    [InlineData(2, 2500, 30, "Can break", 20.51282051282051)]
    [InlineData(3, 5049, 27, "Can break", 48.38814016172507)]
    public void Stock_mining_lasers_match_reference(int index, int mass, int res, string verdict, double throttle)
    {
        var ship = MiningShip.Ships[index];
        var answer = LaserSolver.Solve(ship, ship.Fit(), mass, res, false, null);
        Assert.Equal(verdict, answer.Verdict);
        Assert.Equal(throttle, answer.Setting!.Value, 8);
    }

    [Fact]
    public void Laser_fits_limit_slots_remove_applied_resistance_and_exclude_disabled_seats()
    {
        var ship = MiningShip.Ships[0];
        var fit = ship.Fit([new("Helix I", ["Brandt", "Rieger-C3", "Vaux"])]);
        Assert.Equal(2, fit[0].Modules.Length);
        var gadget = LaserSolver.Gadgets.Single(g => g.Name == "Sabir");
        var result = LaserSolver.Solve(ship, fit, 13000, 35, true, gadget);
        Assert.Equal(50, result.Resistance, 8);
        Assert.Equal(48.03182108146647, result.Setting!.Value, 8);
        var active = LaserSolver.Solve(ship, ship.Fit([new("Arbor MH1", ["Surge"])]), 9000, 40, false, null);
        Assert.Equal("Only just", active.Verdict);
        Assert.Equal(91.24920156948626, active.Setting!.Value, 8);
        Assert.Contains("OptiMax", LaserSolver.Solve(ship, ship.Fit(), 9000, 20, false, null).Advice);
        ship = MiningShip.Ships[1];
        var mole = ship.Fit();
        mole[0] = mole[0] with { Enabled = false };
        Assert.Equal("Can't break", LaserSolver.Solve(ship, mole, 32000, 0, false, null).Verdict);
        Assert.Equal("No lasers", LaserSolver.Solve(ship, mole.Select(m => m with { Enabled = false }).ToArray(),
            32000, 0, false, null).Verdict);
    }

    [Fact]
    public void Refinery_completions_reconcile_by_station_due_time_and_count_without_replaying()
    {
        RefineryOrder Order(long due) => new(Guid.NewGuid(), RefineryStation.Known[0], "Gold", "", "", 900, due);
        var start = new RefineryBook { Since = 900, Orders = [Order(1200), Order(2500), Order(999)] };
        var book = start.Advance(1000, null, null);
        Assert.Single(book.Orders, o => o.Ready);
        RefineryEvent[] events = [new(1001, "ARC L1", 3), new(870, "Levski", 4)];
        var changed = book.Advance(1002, events, "Stanton");
        Assert.Equal(3, changed.Orders.Count(o => o.Ready));
        Assert.Equal(2500, Assert.Single(changed.Orders, o => !o.Ready).Due);
        Assert.Equal(1, Assert.Single(changed.Orders, o => o.FromLog).Count);
        var collected = changed with { Orders = [] };
        Assert.Same(collected, collected.Advance(1003, events, "Stanton"));
        Assert.Equal("Pyro", RefineryStation.FromLog("Stanton Gateway", "Pyro").SystemName);
        Assert.Equal("Nyx", RefineryStation.FromLog("Stanton Gateway", "Nyx").SystemName);
    }

    [Fact]
    public async Task Refinery_finishes_while_another_tab_is_open_without_game_telemetry()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var dir = Directory.CreateTempSubdirectory("RefineryTimer-");
        try
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var path = Path.Combine(dir.FullName, "desktop.json");
            await session.Dispatch(async () =>
            {
                var due = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 2;
                var order = new RefineryOrder(Guid.NewGuid(), RefineryStation.Known[0], "Gold", "", "", now, due);
                WindowSettings.SaveJson(Path.ChangeExtension(path, "refinery.json"), new RefineryBook { Orders = [order] });
                var window = new MainWindow(path);
                window.Show();
                try
                {
                    Assert.True(window.FlightPage.IsSelected);
                    await Until(() => window.Mining.Refinery.ReadyCount == 1);
                    Assert.Contains("Refinery ready", window.Status.Text);
                    Assert.Equal("Mining (1)", window.MiningPage.Header);
                    Assert.Equal(due, ((RefineryOrder)window.Mining.Refinery.Orders.SelectedItem!).Completed);
                }
                finally { window.Close(); }
                return true;
            }, CancellationToken.None);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Mining_scans_loadouts_hold_and_refinery_survive_restart_and_log_replay()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var dir = Directory.CreateTempSubdirectory("SpoonerMining-");
        try
        {
            string path = Path.Combine(dir.FullName, "desktop.json");
            await session.Dispatch(async () =>
            {
                var window = new MainWindow(path);
                window.Show();
                var mining = window.Mining;
                long stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3;
                var snapshot = JsonSerializer.Deserialize<Snapshot>($$"""
                    {"refined":[{"t":{{stamp}},"at":"Levski","n":1}]}
                    """, Json)!;
                try
                {
                    window.MiningPage.IsSelected = true;
                    mining.Rs.Text = "6340";
                    await Until(() => mining.Title.Text == "Quantainium" && mining.Summary.Text!.Contains("exact"));
                    Click(mining.Star);
                    Render(window, "mining");
                    Assert.True(mining.Query.Bounds.Top >= mining.Filter.Bounds.Bottom);
                    Click(mining.LaserTab);
                    mining.Break.Ship.SelectedIndex = 1;
                    mining.Break.Mass.Text = "18000";
                    mining.Break.Resistance.Text = "0";
                    await Until(() => mining.Break.Verdict.Text == "Needs 2 lasers");
                    Render(window, "break");
                    Click(mining.RockTab);
                    var rock = mining.Rock;
                    rock.Ore.SelectedItem = "Iron";
                    rock.Quality.SelectedIndex = 2;
                    rock.Volume.Text = "10,5";
                    rock.Share.Text = "50";
                    Click(rock.Add);
                    Assert.Single(rock.Rocks.Children);
                    rock.Share.Text = "51";
                    Click(rock.Add);
                    Assert.Single(rock.Rocks.Children);
                    var load = rock.Rocks.GetVisualDescendants().OfType<Button>().Single(b => b.Content?.ToString() == "Load");
                    Click(load);
                    Assert.Single(rock.Hold.Children);
                    rock.Amount.Text = "33";
                    Click(rock.Load);
                    Assert.Contains("fits", rock.Hint.Text);
                    Render(window, "hold");
                    Click(rock.Refine);
                    var refinery = mining.Refinery;
                    Assert.Contains("Iron", refinery.Ores.Text);
                    Assert.Contains("Q521", refinery.Ores.Text);
                    refinery.Station.SelectedItem = RefineryStation.Known.Single(s => s.Name == "Levski");
                    refinery.Method.SelectedIndex = 7;
                    refinery.Minutes.Text = "8";
                    Click(refinery.Save);
                    var job = Assert.IsType<RefineryOrder>(refinery.Orders.SelectedItem);
                    refinery.Note.Text = "Collect later";
                    Click(refinery.Save);
                    Assert.Equal(job.Due, ((RefineryOrder)refinery.Orders.SelectedItem!).Due);
                    window.Width = window.MinWidth;
                    window.Height = window.MinHeight;
                    Render(window, "refinery-small");
                    window.FlightPage.IsSelected = true;
                    window.ShowSnapshot(snapshot);
                    Assert.Equal(1, refinery.ReadyCount);
                    Assert.Equal("0", refinery.Minutes.Text);
                    Assert.Contains("Levski", window.Status.Text);
                    window.MiningPage.IsSelected = true;
                    Render(window, "refinery-ready");
                    Click(refinery.MapStation);
                    Assert.True(window.MapPage.IsSelected);
                    Assert.Equal("Nyx_Levski", window.Navigation.Scene.Selection?.Id);
                }
                finally { window.Close(); }
                var reopened = new MainWindow(path);
                reopened.Show();
                try
                {
                    reopened.MiningPage.IsSelected = true;
                    var view = reopened.Mining;
                    Assert.Equal(1, view.Break.Ship.SelectedIndex);
                    Assert.Single(view.Rock.Hold.Children);
                    Assert.Equal("Collect later", view.Refinery.Note.Text);
                    Assert.Equal(1, view.Refinery.ReadyCount);
                    Click(view.Refinery.Remove);
                    reopened.ShowSnapshot(snapshot);
                    Assert.Equal(0, view.Refinery.ReadyCount);
                    Click(view.Refinery.Undo);
                    Assert.Equal(1, view.Refinery.ReadyCount);
                }
                finally { reopened.Close(); }
                return true;
            }, CancellationToken.None);
        }
        finally { dir.Delete(true); }
    }
}
