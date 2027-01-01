using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using System.Text.Json;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Display_target_accounts_for_per_monitor_scaling_and_negative_coordinates()
    {
        var area = new PixelRect(-1920, -180, 1920, 1080);
        var centered = WindowSettings.CenterOn(area, 1.5, new Size(800, 600));
        Assert.Equal(-1560, centered.X);
        Assert.Equal(-90, centered.Y);
        var bounded = WindowSettings.CenterOn(area, 1.5, new Size(2400, 1400));
        Assert.Equal(-1920, bounded.X);
        Assert.Equal(-180, bounded.Y);
        Assert.Equal(1280, bounded.Width);
        Assert.Equal(720, bounded.Height);
    }

    [Fact]
    public void Legacy_boards_migrate_and_bad_profiles_do_not_hide_good_profiles()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """[{"Id":"keys","Width":12},{"Id":"nav","Width":8}]""");
            var legacy = DashboardLayout.Load(path)["Flight.Screen"];
            Assert.True(legacy.Fill);
            Assert.Equal(2, legacy.Tiles[0].Rows);
            Assert.Equal("Default", legacy.Tiles[1].Accent);
            File.WriteAllText(path, """
                {"Custom.Tall":{"Tiles":[{"Id":"nav","Width":6,"X":10}]},
                 "Custom.Screen":{"Tiles":[{"Id":"heading","Width":4,"Height":7,"Accent":"Rose"}]},
                 "Flight.Screen":{"Tiles":[null]},
                 "Flight.Wide":{"Tiles":[{"Id":"nav","Width":7},{"Id":"nav","Width":6}]},
                 "Flight.Tall":{"Tiles":"oops"}}
                """);
            var saved = Assert.Single(DashboardLayout.Load(path));
            Assert.Equal("Custom.Screen", saved.Key);
            Assert.Equal(7, saved.Value.Tiles[0].Rows);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Merge_heading_once_without_moving_a_manual_ship_or_removing_a_restored_dial()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                {"Flight.Screen":{"Fill":false,"Tiles":[{"Id":"heading","Width":3},{"Id":"hull3d","Width":3,"X":3,"Y":1}]}}
                """);
            var layouts = DashboardLayout.Load(path);
            var flight = layouts["Flight.Screen"];
            Assert.Equal(new Tile("hull3d", 3, X: 3, Y: 1), Assert.Single(flight.Tiles));
            flight.Tiles.Add(new("heading", 3));
            WindowSettings.SaveJson(path, layouts);
            Assert.Equal(flight.Tiles, DashboardLayout.Load(path)["Flight.Screen"].Tiles);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Right_click_targets_the_panel_in_normal_and_edit_mode_and_cancel_restores_it()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            var window = new MainWindow(null);
            window.Show();
            try
            {
                var panel = window.Board.ResourcesPanel;
                void Choose(string command)
                {
                    Render(window, "context-menu");
                    var point = panel.TranslatePoint(new Point(42, 42), window)!.Value;
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    var menu = window.Board.Children.OfType<Border>().Select(b => b.ContextMenu).Single(m => m?.IsOpen == true)!;
                    var item = menu.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == command);
                    menu.Close();
                    item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                }
                Choose("Wider");
                Assert.Equal(4, Grid.GetColumnSpan(panel));
                Choose("Hide panel");
                Assert.False(panel.IsVisible);
                Click(window.CancelLayout);
                Assert.True(panel.IsVisible);
                Assert.Equal(3, Grid.GetColumnSpan(panel));
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public void Fill_uses_free_cells_without_moving_an_edge_across_a_neighbor()
    {
        var filled = DashboardLayout.FillSpace([new("data", 4), new("heading", 4, X: 8), new("nav", 12, Y: 5)]);
        Assert.Equal(12, filled[0].Width + filled[1].Width);
        Assert.Equal(filled[0].Width, filled[1].X);
        Assert.Equal(6, filled[0].Rows + filled[2].Rows);
        Assert.Equal(filled, DashboardLayout.FillSpace(filled));
    }

    [Fact]
    public void Shapes_and_packing_stay_in_bounds_with_no_intersections()
    {
        Assert.Equal("Wide", DashboardLayout.Shape(2400, 1000));
        Assert.Equal("Screen", DashboardLayout.Shape(1250, 1000));
        Assert.Equal("Square", DashboardLayout.Shape(800, 1000));
        Assert.Equal("Tall", DashboardLayout.Shape(799, 1000));
        var random = new Random(11);
        for (int i = 0; i < 80; i++)
        {
            var tiles = DashboardLayout.Names.Keys.Select(id =>
            {
                int w = random.Next(DashboardLayout.Minimum(id), 13);
                return new Tile(id, w, random.Next(13), random.Next(13 - w), random.Next(97));
            }).ToList();
            var cells = DashboardLayout.Pack(tiles, i % 2 == 0, i % tiles.Count);
            for (int j = 0; j < cells.Length; j++)
            {
                var cell = cells[j];
                Assert.InRange(cell.Column, 0, 12 - cell.Tile.Width);
                Assert.InRange(cell.Row, 0, DashboardLayout.MaxRow);
                Assert.DoesNotContain(cells.Take(j), cell.Overlaps);
            }
        }
    }

    [Fact]
    public async Task Dropping_threats_below_weapons_keeps_the_contract_sidebar_in_place()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerSidebar-");
        try
        {
            await session.Dispatch(() =>
            {
                var path = Path.Combine(temp.FullName, "desktop.json");
                var board = new BoardLayout([new("threat", 4), new("weapons", 4), new("jobs", 4, 8), new("shields", 4)]);
                WindowSettings.SaveJson(Path.ChangeExtension(path, "layout.json"),
                    new Dictionary<string, BoardLayout> { ["Flight.Screen"] = board });
                var window = new MainWindow(path) { Width = 1280, Height = 800 };
                window.Show();
                try
                {
                    Render(window, "sidebar");
                    Click(window.EditLayout);
                    Render(window, "sidebar-edit");
                    Assert.True(window.FillGaps.IsChecked);
                    var panels = window.Board.Panels;
                    var threat = panels["threat"];
                    var origin = threat.TranslatePoint(new Point(42, 42), window)!.Value;
                    var gap = panels["shields"].TranslatePoint(new Point(threat.Bounds.Width * 1.5, 65), window)!.Value;
                    window.MouseDown(origin, MouseButton.Left);
                    window.MouseMove(gap);
                    window.MouseUp(gap, MouseButton.Left);
                    Assert.False(window.FillGaps.IsChecked);
                    Click(window.SaveLayout);
                    Assert.Equal((4, 4), (Grid.GetColumn(threat), Grid.GetRow(threat)));
                    Assert.Equal((4, 0), (Grid.GetColumn(panels["weapons"]), Grid.GetRow(panels["weapons"])));
                    Assert.Equal((8, 0, 8), (Grid.GetColumn(panels["jobs"]), Grid.GetRow(panels["jobs"]), Grid.GetRowSpan(panels["jobs"])));
                }
                finally { window.Close(); }
            }, CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task Free_placement_resize_and_tint_survive_shape_changes_and_reset_all_can_be_cancelled()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerProfiles-");
        try
        {
            await session.Dispatch(() =>
            {
                var path = Path.Combine(temp.FullName, "desktop.json");
                var window = new MainWindow(path);
                window.Show();
                try
                {
                    window.CustomPage.IsSelected = true;
                    Render(window, "custom");
                    Assert.Same(window.CustomSlot, window.Workspace.Parent);
                    Assert.True(window.Board.ContractPanel.IsVisible);
                    Click(window.EditLayout);
                    window.FillGaps.IsChecked = false;
                    Click(window.FillGaps);
                    window.AccentPicker.SelectedItem = "Amber";
                    Render(window, "manual");
                    var perf = window.Board.Performance;
                    void Drag(Point p, Vector offset)
                    {
                        var origin = perf.TranslatePoint(p, window)!.Value;
                        window.MouseDown(origin, MouseButton.Left);
                        window.MouseMove(origin + offset);
                        window.MouseUp(origin + offset, MouseButton.Left);
                    }
                    Drag(new Point(perf.Bounds.Width - 10, perf.Bounds.Height - 10), new Vector(-175, 70));
                    Assert.Equal(4, Grid.GetColumnSpan(perf));
                    Assert.Equal(5, Grid.GetRowSpan(perf));
                    Render(window, "resized");
                    Drag(new Point(42, 42), new Vector(95, 0));
                    Assert.Equal(1, Grid.GetColumn(perf));
                    window.Width = 930;
                    window.Height = 970;
                    Render(window, "square-edit");
                    Assert.Contains("Screen", window.LayoutHint.Text);
                    Click(window.SaveLayout);
                    Assert.Equal(6, Grid.GetColumnSpan(perf));
                    window.Height = 620;
                    Render(window, "custom-small");
                    Assert.Equal(1, Grid.GetColumn(perf));
                    Assert.Equal(5, Grid.GetRowSpan(perf));
                    Assert.Equal(Color.Parse("#F3BE72"), ((ISolidColorBrush)perf.BorderBrush!).Color);
                    window.FlightPage.IsSelected = true;
                    Render(window, "flight-return");
                    Assert.False(perf.IsVisible);
                    Assert.True(window.Board.Instruments.IsVisible);
                    Click(window.EditLayout);
                    Click(window.ResetAll);
                    Click(window.CancelLayout);
                    window.CustomPage.IsSelected = true;
                    Assert.Equal(1, Grid.GetColumn(perf));
                    Click(window.EditLayout);
                    Click(window.ResetAll);
                    Click(window.SaveLayout);
                    Assert.Equal(0, Grid.GetColumn(perf));
                    Assert.Equal(4, Grid.GetRowSpan(perf));
                }
                finally { window.Close(); }
            }, CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task Named_custom_pages_keep_their_own_panels_across_rename_and_restart()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerPages-");
        try
        {
            await session.Dispatch(() =>
            {
                var path = Path.Combine(temp.FullName, "desktop.json");
                var window = new MainWindow(path);
                window.Show();
                try
                {
                    window.CustomPage.IsSelected = true;
                    Click(window.NewPage);
                    window.PageName.Text = "Hauling";
                    Click(window.ApplyPage);
                    Click(window.EditLayout);
                    Click(window.HidePanel);
                    Click(window.SaveLayout);
                    Assert.False(window.Board.Performance.IsVisible);
                    Click(window.NewPage);
                    window.PageName.Text = "hauling";
                    Click(window.ApplyPage);
                    Assert.True(window.PageError.IsVisible);
                    Click(window.CancelPage);
                    Click(window.ManagePage);
                    window.PageName.Text = "Cargo.2";
                    window.Width = 930;
                    window.Height = 620;
                    Render(window, "rename");
                    Click(window.ApplyPage);
                    Assert.Equal("Cargo.2", window.PagePicker.SelectedItem);
                    window.PagePicker.SelectedIndex = 0;
                    Assert.True(window.Board.Performance.IsVisible);
                }
                finally { window.Close(); }
                var restarted = new MainWindow(path);
                restarted.Show();
                try
                {
                    restarted.CustomPage.IsSelected = true;
                    restarted.PagePicker.SelectedIndex = 1;
                    Assert.Equal("Cargo.2", restarted.PagePicker.SelectedItem);
                    Assert.False(restarted.Board.Performance.IsVisible);
                    Click(restarted.ManagePage);
                    Click(restarted.DeletePage);
                    Click(restarted.CancelPage);
                    Assert.Equal(2, restarted.PagePicker.ItemCount);
                    Click(restarted.ManagePage);
                    Click(restarted.DeletePage);
                    Click(restarted.ApplyPage);
                    Assert.Equal(1, restarted.PagePicker.ItemCount);
                    Assert.True(restarted.Board.Performance.IsVisible);
                }
                finally { restarted.Close(); }
            }, CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task Floating_panels_share_live_readings_and_restore_the_group_and_pin()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerPopouts-");
        try
        {
            await session.Dispatch(() =>
            {
                var path = Path.Combine(temp.FullName, "desktop.json");
                var window = new MainWindow(path);
                window.Show();
                try
                {
                    Render(window, "before-popout");
                    var panel = window.Board.Instruments;
                    var menu = panel.ContextMenu!;
                    var point = panel.TranslatePoint(new Point(42, 42), window)!.Value;
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    Assert.True(menu.IsOpen);
                    var popOut = menu.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == "Pop out Flight data");
                    menu.Close();
                    popOut.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                    var popped = Assert.Single(window.Floating);
                    window.FloatPanel("heading", popped);
                    window.FloatPanel("keys", popped);
                    popped.Width = 1150;
                    popped.Topmost = true;
                    Assert.False(popped.Board.Shortcuts.IsEnabled);
                    window.ShowSnapshot(FlightSample);
                    Render(popped, "popout");
                    Assert.Equal("186", popped.Board.Speed.Text);
                    window.ShowSnapshot(JsonSerializer.Deserialize<Snapshot>("""
                        {"live":{"vehicle":{"flight":{"speed":328,"heading":170}}}}
                        """, Json)!);
                    Render(popped, "popout-live");
                    Assert.Equal("328", popped.Board.Speed.Text);
                    Assert.Equal(170, popped.Board.HeadingDial.Heading);
                    Assert.True(popped.Board.Shortcuts.IsEnabled);
                    Click(window.EditLayout);
                    Assert.False(popped.Board.Shortcuts.IsEnabled);
                    window.FloatPanel("heading");
                    Assert.Equal(2, window.Floating.Count);
                    window.FloatPanel("heading", popped);
                    Assert.Single(window.Floating);
                }
                finally { window.Close(); }
                Assert.Empty(window.Floating);
                var reopened = new MainWindow(path);
                reopened.Show();
                try
                {
                    var restored = Assert.Single(reopened.Floating);
                    Assert.Equal(3, restored.Panels.Count);
                    Assert.True(restored.Topmost);
                    Assert.True(restored.Board.Direction.IsVisible);
                    Assert.False(restored.Board.Navigation.IsVisible);
                    restored.Close();
                    Assert.Empty(reopened.Floating);
                }
                finally { reopened.Close(); }
            }, CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }
}
