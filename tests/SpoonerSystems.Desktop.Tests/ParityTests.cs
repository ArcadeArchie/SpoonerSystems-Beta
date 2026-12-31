using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using SpoonerSystems.Server;
namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public async Task Chart_editor_moves_a_member_by_selecting_two_cards()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            var window = new MainWindow(null);
            var org = System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                members = new[] { new { fid = "a", name = "Alpha" }, new { fid = "b", name = "Bravo" } },
                chart = new { at = 1 }
            });
            var editor = window.Preferences.ChartEditor(org);
            editor.IsExpanded = true;
            var host = new Window { Width = 900, Height = 620, Content = editor };
            host.Show();
            try
            {
                Render(host, "org-cards");
                Button Node(string name) => host.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Parent is Canvas && b.Content is TextBlock t && t.Text == name);
                Click(Node("Bravo"));
                var pick = host.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Content as string == "Pick new leader");
                pick.IsChecked = true;
                Click(Node("Alpha"));
                Render(host, "org-moved");
                Assert.False(pick.IsChecked);
                Assert.True(Canvas.GetTop(Node("Bravo")) > Canvas.GetTop(Node("Alpha")));
                Assert.Contains(host.GetVisualDescendants(), x => x is Avalonia.Controls.Shapes.Line);
            }
            finally { host.Close(); window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public void Diagram_centers_parents_and_keeps_disconnected_members_visible()
    {
        var parents = new Dictionary<string, string>
        {
            ["a"] = "leader",
            ["b"] = "leader",
            ["child"] = "a",
            ["report"] = "orphan",
            ["orphan"] = "missing",
            ["cycle"] = "back",
            ["back"] = "cycle"
        };
        var points = DesktopSettings.ChartLayout(["leader", .. parents.Keys], parents);
        Assert.True(points["report"].Y > points["orphan"].Y);
        Assert.Equal(8, points.Values.Distinct().Count());
        Assert.Equal((points["a"].X + points["b"].X) / 2, points["leader"].X);
        Assert.True(points["child"].Y > points["a"].Y);
        Assert.True(points["a"].Y > points["leader"].Y);
    }

    [Fact]
    public void Party_pins_require_an_online_member_with_a_known_location()
    {
        var online = System.Text.Json.JsonSerializer.SerializeToElement(new { state = new { loc = new[] { "Hurston" }, sys = "stanton" } });
        var offline = System.Text.Json.JsonSerializer.SerializeToElement(new { off = true, state = new { loc = new[] { "Hurston" } } });
        Assert.Equal("Hurston", NavigationView.PartyLocation(online)?.Name);
        Assert.Null(NavigationView.PartyLocation(offline));
    }

    [Fact]
    public void Four_fits_preserve_original_and_share_salvage_ports()
    {
        const string id = "drak_vulture";
        var data = new Dictionary<string, string>();
        var fits = new ShipFits(data);
        var slot = ShipLab.Ships.Field(id).Rows("slots").First(s => s.Str("kind") == "shead");
        var port = ShipFits.Ports(slot, ShipLab.Items.Field(slot.Str("id"))).First();
        var mod = port.Options.First(m => m.Id != "" && m.Id != port.Stock);
        fits.Put(id, 2, port.Key, mod.Id);
        fits.Activate(id, 2);
        Assert.Equal(2, new ShipFits(data).Active(id));
        Assert.Contains(mod.Label, fits.Stats(id, 2).Shopping);
        fits.Clear(id, 0);
        Assert.Equal(mod.Id, fits.Get(id, 2, port.Key));
        Assert.True(fits.Stats("aegs_avenger_stalker", -1).Burst > 0);
        Assert.Equal("aegs_gladius", ShipFits.Target(["Salvage the Gladius at Hurston"]));
        Assert.Null(ShipFits.Target(["Transport a Gladius"]));
        Assert.Null(ShipFits.Target(["Transport salvage to a Gladius"]));
    }

    [Fact]
    public void Deck_keeps_game_only_emotes_separate_from_keyboard_controls()
    {
        Assert.Contains("emote_wave", DashboardServer.DeckActions);
        Assert.False(DashboardServer.IsDashboardAction("emote_wave"));
        Assert.True(MainWindow.InDeck("emote_wave", "Greet"));
        Assert.False(MainWindow.InDeck("emote_wave", "Ship"));
        Assert.False(MainWindow.InDeck("v_salvage_focus_fracture", "Left · scrape"));
        Assert.True(MainWindow.InDeck("v_salvage_focus_fracture", "Pilot · fracture"));
    }
    [Fact]
    public void Session_history_excludes_gaps_and_tracks_low_server_fps()
    {
        var history = new SessionHistory();
        history.Sample(8, 10);
        history.Sample(6, 11);
        history.Sample(null, 12);
        history.Sample(16, 30);
        Assert.Equal(2, history.Slow);
        Assert.Equal(10, history.Average);
        Assert.Equal(6, history.Minimum);
        Assert.Equal(600, HistoryGraph.Limit);
    }

    [Fact]
    public void Chart_moves_cannot_create_cycles()
    {
        var parents = new Dictionary<string, string> { { "a", "b" }, { "b", "c" } };
        Assert.False(DesktopSettings.ValidParent(parents, "c", "a"));
        Assert.False(DesktopSettings.ValidParent(parents, "a", "a"));
        Assert.True(DesktopSettings.ValidParent(parents, "a", "c"));
    }

    [Fact]
    public void Optimization_preserves_all_visits_and_does_not_increase_time()
    {
        var origin = At("Hurston");
        var visits = new[] { At("ArcCorp"), At("microTech"), At("Crusader") };
        var drive = StarAtlas.Drives[0];
        var result = NavigationView.Faster(origin, visits, drive, Epoch);
        Assert.Equal(visits.OrderBy(s => s.Id), result.OrderBy(s => s.Id));
        Assert.True(NavigationRoute.Plot(origin, result, drive, Epoch)!.Seconds <= NavigationRoute.Plot(origin, visits, drive, Epoch)!.Seconds);
    }

    [Fact]
    public async Task Ship_hardpoints_have_projectable_model_coordinates()
    {
        var model = await HologramCatalog.Shared.Value.Build(new(), false, "aegs_gladius", CancellationToken.None);
        Assert.Contains("gun_nose", model.Parts[0].Mesh.Mounts.Keys);
    }

    [Fact]
    public void Native_labels_cover_each_supported_locale()
    {
        foreach (var lang in Appearance.Languages.Skip(1))
        {
            var words = Appearance.Words(DashboardServer.DistributionDirectory, lang);
            foreach (var label in new[] { "Hangar", "Deck", "Set active", "Optimize", "Performance", "Shopping list", "Edit reporting structure", "Pick new leader", "Save chart", "Zoom", "Review location", "Fit 4", "Follow salvage contract", "Inspect ship", "Emotes", "Left · scrape", "Set start", "Import code", "Report selected location", "Refresh every minute this session", "Search all systems, moons and locations" })
                Assert.False(string.IsNullOrWhiteSpace(words[label]));
        }
    }

    [Fact]
    public async Task Salvage_uses_active_fit_and_changes_survive_reopening_hangar()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var dir = Directory.CreateTempSubdirectory("FitTest-");
        try
        {
            await session.Dispatch(() =>
            {
                var path = Path.Combine(dir.FullName, "desktop.json");
                var w = new MainWindow(path);
                w.Show();
                try
                {
                    w.HangarPage.IsSelected = true;
                    Render(w, "hangar-active");
                    var combos = w.GetVisualDescendants().OfType<ComboBox>().ToArray();
                    var ships = combos.First(c => c.ItemCount == 240);
                    ships.SelectedItem = ships.Items.OfType<ShipChoice>().Single(c => c.Id == "drak_vulture");
                    combos.First(c => c.ItemsSource == ShipFits.Names).SelectedIndex = 2;
                    Click(w.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Set active"));
                    w.SalvagePage.IsSelected = true;
                    Render(w, "salvage-active");
                    var picker = w.GetVisualDescendants().OfType<ComboBox>().First(c => c.ItemCount == 6);
                    picker.SelectedItem = picker.Items.OfType<ShipChoice>().Single(c => c.Id == "drak_vulture");
                    Render(w, "salvage-vulture");
                    Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Fit 3") == true);
                    var mod = w.GetVisualDescendants().OfType<ComboBox>().First(c => c.SelectedItem is ShipChoice s && s.Id.StartsWith("salvage_modifier"));
                    mod.SelectedItem = mod.Items.OfType<ShipChoice>().Single(c => c.Id == "salvage_modifier_scraper_large");
                    w.HangarPage.IsSelected = true;
                    Render(w, "hangar-return");
                    var fits = new ShipFits(w.ReadDesk<Dictionary<string, string>>("hangar"));
                    Assert.Equal(2, fits.Active("drak_vulture"));
                    Assert.Contains("Trawler Scraper Module", fits.Stats("drak_vulture", 2).Shopping);
                }
                finally { w.Close(); }
            }, CancellationToken.None);
        }
        finally { dir.Delete(true); }
    }
}
