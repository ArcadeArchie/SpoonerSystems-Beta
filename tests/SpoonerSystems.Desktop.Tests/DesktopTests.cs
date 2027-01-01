using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().WithInterFont()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    [Fact]
    public void Normalizes_percentages_and_heading_without_fabricating_missing_values()
    {
        var snapshot = JsonSerializer.Deserialize<Snapshot>("""
            {"live":{"vehicle":{"health":0.875,"shields":{"level":44},
             "flight":{"heading":-30,"speed":0,"h2":0.8}},"actor":{"vitals":{"health":{"cur":80,"max":100}}}}}
            """, Json)!;
        var data = new Readings(snapshot);
        Assert.Equal("330°", data.Bearing);
        Assert.Equal("0", data.Speed);
        Assert.Equal("—", data.Altitude);
        Assert.Equal("80%", data.Health);
        Assert.Equal(["88%", "44%", "80%", "—"], data.Systems.Select(s => s.Label));
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public async Task Dashboard_tabs_fit_even_with_a_mining_badge_at_minimum_width()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            var window = new MainWindow(null);
            window.Show();
            try
            {
                window.MiningPage.Header = "Mining (12)";
                foreach (double width in new[] { window.Width, window.MinWidth })
                {
                    window.Width = width;
                    Render(window, "tabs-" + width);
                    var tabs = window.Pages.Items.OfType<TabItem>().ToArray();
                    var first = tabs[0].TranslatePoint(default, window)!.Value;
                    foreach (var tab in tabs)
                    {
                        var start = tab.TranslatePoint(default, window)!.Value;
                        Assert.True(first.Y == start.Y, $"{width}: {tab.Header} wrapped, total width {tabs.Sum(t => t.Bounds.Width)}");
                        Assert.True(start.X + tab.Bounds.Width <= window.Bounds.Width);
                    }
                }
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    private static void Render(Window window, string name)
    {
        using var bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        if (Environment.GetEnvironmentVariable("SPOONER_TEST_SCREENSHOTS") is { Length: > 0 } dir)
            bitmap.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    [Fact]
    public async Task Flight_updates_from_telemetry_and_clears_stale_instruments()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            var window = new MainWindow(null);
            window.Show();
            try
            {
                Render(window, "standby");
                Assert.Equal("STANDBY", window.SignalText.Text);
                Assert.Equal("—", window.Board.Speed.Text);
                Assert.False(window.Board.Shortcuts.IsEnabled);
                window.ShowSnapshot(FlightSample);
                Render(window, "flight-sample");
                Assert.Equal("LIVE", window.SignalText.Text);
                Assert.Equal("186", window.Board.Speed.Text);
                window.ShowSnapshot(JsonSerializer.Deserialize<Snapshot>("""
                    {"live":{"vehicle":{"name":"Test ship","flight":{"speed":42,"heading":92}}},
                     "helper":{"missions":[{"title":"Hauling contract","mid":"test","objectives":["Deliver cargo"]}]}}
                    """, Json)!);
                Assert.Equal("LIVE", window.SignalText.Text);
                Assert.Equal(92, window.Board.HeadingDial.Heading);
                Assert.False(window.Board.Direction.IsVisible);
                var hull = window.Board.Panels["hull3d"];
                var compass = hull.GetVisualDescendants().OfType<Compass>().Single();
                Assert.Equal(92, compass.Heading);
                Assert.Empty(compass.ShieldFaces!);
                Assert.Contains(hull.GetVisualDescendants().OfType<TextBlock>(), label => label.Text == "092°");
                Assert.Equal("42", window.Board.Speed.Text);
                window.Pages.SelectedIndex = 1;
                Render(window, "contracts");
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == "Deliver cargo");
                window.Pages.SelectedIndex = 0;
                window.ShowSnapshot(new());
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                Render(window, "small");
                var bars = window.Board.Gauges.GetVisualDescendants().OfType<ProgressBar>().ToList();
                Assert.Equal(4, bars.Count);
                var last = bars.Last();
                var bottom = last.TranslatePoint(new Point(0, last.Bounds.Height), window.Board.VitalsDivider);
                Assert.True(bottom?.Y <= 0);
                Assert.Equal("—", window.Board.Speed.Text);
                Assert.Null(window.Board.HeadingDial.Heading);
                Assert.Empty(window.Jobs.Items);
                Click(window.Setup);
                Render(window, "systems");
                Assert.Equal(2, window.Pages.SelectedIndex);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Panel_order_width_and_visibility_survive_restart_and_reset_can_be_cancelled()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerBoard-");
        try
        {
            await session.Dispatch(() =>
            {
                var path = Path.Combine(temp.FullName, "desktop.json");
                var window = new MainWindow(path);
                window.Show();
                try
                {
                    Click(window.EditLayout);
                    Render(window, "layout");
                    Point Inside(Control panel) => panel.TranslatePoint(new Point(42, 42), window)!.Value;
                    window.MouseDown(Inside(window.Board.Instruments), Avalonia.Input.MouseButton.Left);
                    var ship = window.Board.Panels["hull3d"];
                    window.MouseMove(Inside(ship));
                    window.MouseUp(Inside(ship), Avalonia.Input.MouseButton.Left);
                    Assert.Equal(0, Grid.GetColumn(ship));
                    Click(window.Wide);
                    Assert.Equal(4, Grid.GetColumnSpan(window.Board.Instruments));
                    Click(window.Narrow);
                    Assert.Equal(3, Grid.GetColumnSpan(window.Board.Instruments));
                    Click(window.Later);
                    Click(window.Earlier);
                    window.Available.SelectedItem = "Performance";
                    Click(window.AddPanel);
                    Assert.True(window.Board.Performance.IsVisible);
                    Click(window.HidePanel);
                    Assert.False(window.Board.Performance.IsVisible);
                    Assert.Equal(0, window.Available.SelectedIndex);
                    window.Available.SelectedItem = "Performance";
                    Click(window.AddPanel);
                    Click(window.SaveLayout);
                }
                finally { window.Close(); }
                var reopened = new MainWindow(path);
                reopened.Show();
                try
                {
                    Assert.Equal(0, Grid.GetColumn(reopened.Board.Panels["hull3d"]));
                    Assert.Equal(3, Grid.GetColumnSpan(reopened.Board.Instruments));
                    Assert.True(reopened.Board.Performance.IsVisible);
                    Click(reopened.EditLayout);
                    Click(reopened.ResetLayout);
                    Assert.False(reopened.Board.Performance.IsVisible);
                    Click(reopened.CancelLayout);
                    Assert.True(reopened.Board.Performance.IsVisible);
                    Click(reopened.EditLayout);
                    Click(reopened.ResetLayout);
                    Click(reopened.SaveLayout);
                    Assert.Equal(DashboardLayout.Default(), DashboardLayout.Load(Path.ChangeExtension(path, "layout.json"))["Flight.Screen"].Tiles);
                }
                finally { reopened.Close(); }
            }, CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task Desktop_starts_an_isolated_backend_reads_settings_and_releases_port()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerDesktopTest-");
        string[] names = ["SPOONER_TEST_ROOT", "SPOONER_TEST_LOG", "SPOONER_TEST_TELEMETRY_PORT", "SPOONER_TEST_SOCIAL_PORT"];
        var original = names.ToDictionary(x => x, Environment.GetEnvironmentVariable);
        var host = new DesktopHost();
        Uri? url = null;
        try
        {
            foreach (var name in names) Environment.SetEnvironmentVariable(name, null);
            Environment.SetEnvironmentVariable("SPOONER_TEST_ROOT", temp.FullName);
            Environment.SetEnvironmentVariable("SPOONER_TEST_LOG", "1");
            var live = Directory.CreateDirectory(Path.Combine(temp.FullName, "game", "LIVE"));
            const string id = "11111111-2222-3333-4444-555555555555";
            File.WriteAllText(Path.Combine(live.FullName, "Game.log"),
                $"<2026-01-21T11:22:30Z> Added notification \"Contract Accepted: Test delivery: \" [1] to queue. MissionId: [{id}]\n");
            url = await host.StartAsync();
            Assert.True(url.IsLoopback);
            await session.Dispatch(async () =>
            {
                var path = Path.Combine(temp.FullName, "data", "desktop.json");
                var window = new MainWindow(path);
                window.Show();
                var run = window.ConnectAsync(Task.FromResult(url));
                try
                {
                    await Until(() => window.Save.IsEnabled && window.Status.Text!.Contains(url.Authority));
                    Assert.Equal("25%", ((Readings)window.DataContext!).Cpu);
                    window.Pages.SelectedIndex = 1;
                    await Until(() => window.Jobs.ItemCount == 1);
                    Render(window, "log");
                    var hide = window.Jobs.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == id);
                    Click(hide);
                    await Until(() => window.Jobs.ItemCount == 0 && window.Restore.IsVisible);
                    Click(window.Restore);
                    await Until(() => window.Jobs.ItemCount == 1 && !window.Restore.IsVisible);
                    Click(window.Setup);
                    window.Host.Text = "not-a-private-address";
                    Click(window.Save);
                    await Until(() => window.Notice.Text?.Contains("private IP") == true);
                    if (OperatingSystem.IsWindows())
                    {
                        window.Host.Text = "";
                        window.Code.Text = "synthetic-code";
                        Click(window.Save);
                        await Until(() => window.Clear.IsEnabled);
                        Assert.True(string.IsNullOrEmpty(window.Code.Text));
                        Click(window.Clear);
                        await Until(() => window.Notice.Text == "Saved code removed.");
                        Assert.False(window.Clear.IsEnabled);
                    }
                    window.Pin.IsChecked = true;
                    Click(window.Pin);
                    Assert.True(window.Topmost);
                }
                finally { window.Close(); }
                await run.WaitAsync(TimeSpan.FromSeconds(4));
                Assert.True(WindowSettings.Load(path)?.Pinned);
                var reopened = new MainWindow(path);
                reopened.Show();
                try { Assert.True(reopened.Topmost); }
                finally { reopened.Close(); }
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            await host.DisposeAsync();
            foreach (var (name, value) in original) Environment.SetEnvironmentVariable(name, value);
            temp.Delete(true);
        }
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri(url, "api/state")));
    }

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!ready()) await Task.Delay(25, timeout.Token);
    }
}
