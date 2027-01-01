using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Xml.Linq;
using Avalonia.Headless;
using Avalonia.Input;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Process_image_lookup_returns_the_actual_path_and_rejects_an_unrelated_window()
    {
        using var current = Process.GetCurrentProcess();
        var path = GameProcess.ExecutablePath(current);
        Assert.False(string.IsNullOrEmpty(path));
        Assert.Equal(Environment.ProcessPath, path, ignoreCase: OperatingSystem.IsWindows());
        Assert.False(GameKeyboard.MatchesBuild(current, path));
        Assert.False(GameKeyboard.MatchesBuild(current, Path.Combine(AppContext.BaseDirectory, "StarCitizen.exe")));
    }

    [Fact]
    public async Task Key_editor_records_applies_clears_and_restores_a_binding_with_backup()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerKeyTest-");
        string[] names = ["SPOONER_TEST_ROOT", "SPOONER_TEST_LOG", "SPOONER_TEST_TELEMETRY_PORT", "SPOONER_TEST_SOCIAL_PORT"];
        var original = names.ToDictionary(x => x, Environment.GetEnvironmentVariable);
        var host = new DesktopHost();
        try
        {
            foreach (var name in names) Environment.SetEnvironmentVariable(name, null);
            Environment.SetEnvironmentVariable("SPOONER_TEST_ROOT", temp.FullName);
            var live = Directory.CreateDirectory(Path.Combine(temp.FullName, "game", "LIVE"));
            File.WriteAllText(Path.Combine(live.FullName, "Game.log"), "");
            var profile = Directory.CreateDirectory(Path.Combine(live.FullName, "user", "client", "0", "Profiles", "default"));
            var path = Path.Combine(profile.FullName, "actionmaps.xml");
            const string xml = """
                <ActionMaps><ActionProfiles profileName="default"><actionmap name="ship">
                  <action name="v_lights"><rebind input="kb1_u"/><rebind input="js1_button1"/></action>
                </actionmap></ActionProfiles></ActionMaps>
                """;
            File.WriteAllText(path, xml);
            var catalog = Directory.CreateDirectory(Path.Combine(temp.FullName, "keybinds"));
            File.WriteAllText(Path.Combine(catalog.FullName, "LIVE.json"), """
                {"groups":[{"id":"ship","actions":[
                  {"id":"v_lights","label":"Lights","mode":"press","kb":"l"},
                  {"id":"v_power_toggle","label":"Power","mode":"press","kb":"u"}]}]}
                """);
            var url = await host.StartAsync();
            await session.Dispatch(async () =>
            {
                var window = new MainWindow(Path.Combine(temp.FullName, "data", "desktop.json"));
                window.Show();
                var run = window.ConnectAsync(Task.FromResult(url));
                try
                {
                    window.Pages.SelectedIndex = 3;
                    await Until(() => window.ActionList.ItemCount == 72);
                    window.Conflicts.IsChecked = true;
                    Click(window.Conflicts);
                    Assert.Equal(2, window.ActionList.ItemCount);
                    window.Search.Text = "v_lights";
                    await Until(() => window.ActionList.ItemCount == 1);
                    Assert.True(window.ConflictInfo.IsVisible);
                    Assert.Contains("js1_button1", window.KeyInfo.Text);
                    Assert.False(window.SendAction.IsEnabled);
                    window.UpdateLayout();
                    window.HighlightInputs(chord => chord == "u");
                    Assert.Contains("held", window.ActionList.ContainerFromIndex(0)!.Classes);
                    window.HighlightInputs(_ => false);
                    Assert.DoesNotContain("held", window.ActionList.ContainerFromIndex(0)!.Classes);
                    Render(window, "bindings");
                    window.Conflicts.IsChecked = false;
                    Click(window.Conflicts);
                    Click(window.Favorite);
                    Assert.Equal(3, window.Board.Shortcuts.Children.Count);
                    Click(window.Capture);
                    window.KeyPressQwerty(PhysicalKey.ControlLeft, RawInputModifiers.Control);
                    window.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control);
                    window.KeyReleaseQwerty(PhysicalKey.L, RawInputModifiers.Control);
                    window.KeyReleaseQwerty(PhysicalKey.ControlLeft, RawInputModifiers.None);
                    Assert.Equal("LCTRL + L", window.PendingKey.Text);
                    Assert.Equal(xml, File.ReadAllText(path));
                    Click(window.ApplyKey);
                    await Until(() => window.KeyInfo.Text?.StartsWith("LCTRL + L") == true && window.Reload.IsEnabled);
                    Assert.False(window.ConflictInfo.IsVisible);
                    Assert.Contains("kb1_lctrl+l", File.ReadAllText(path));
                    var backup = Directory.GetFiles(Path.Combine(temp.FullName, "data", "keybinds", "LIVE", "backups")).Single();
                    Assert.Equal(xml, File.ReadAllText(backup));
                    Click(window.Unbind);
                    Click(window.ApplyKey);
                    await Until(() => window.KeyInfo.Text?.StartsWith("Unbound") == true && window.Reload.IsEnabled);
                    Assert.Contains("kb1_ ", File.ReadAllText(path));
                    Click(window.ResetKey);
                    Click(window.ApplyKey);
                    await Until(() => window.KeyInfo.Text?.StartsWith("L  ·  Default") == true && window.Reload.IsEnabled);
                    var inputs = XDocument.Load(path).Descendants("rebind").Select(x => x.Attribute("input")!.Value);
                    Assert.Equal(["js1_button1"], inputs);
                    Click(window.Capture);
                    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                    Assert.False(window.EditButtons.IsVisible);
                    window.Pages.SelectedIndex = 0;
                    Click(window.EditLayout);
                    window.Available.SelectedItem = "Quick controls";
                    Click(window.AddPanel);
                    Click(window.SaveLayout);
                    Render(window, "shortcuts");
                    Assert.True(window.Board.QuickPanel.IsVisible);
                    Assert.False(window.Board.Shortcuts.IsEnabled);
                    Assert.True(window.Board.Shortcuts.Bounds.Height > 0);
                    Assert.True(window.Board.QuickPanel.Bounds.Bottom <= window.BoardScroll.Bounds.Height + 1);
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
            temp.Delete(true);
        }
    }

    private sealed class TestApi(Func<string, object> response) : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Content != null) Body = await request.Content.ReadAsStringAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(response(request.RequestUri!.AbsolutePath)) };
        }
    }

    private static readonly DesktopBinding Light = new("v_lights", "ship", "Lights", "tap", "rctrl+l", false, [], []);
    private static readonly DesktopBuild Build = new("LIVE", "test.exe", 100, false, null, [Light]);

    [Fact]
    public async Task Game_action_dispatch_sends_advertised_hold_duration()
    {
        var target = new TestApi(path => path == "/api/actions/dash"
            ? new { game = new[] { "v_lights" }, holdable = new[] { "v_lights" } }
            : new { ok = true });
        using var client = new HttpClient(target) { BaseAddress = new Uri("http://127.0.0.1/") };
        var input = new GameInput(client, (_, _, _) => throw new InvalidOperationException());
        var message = await input.Trigger(Build, Light with { Mode = "hold" }, default);
        Assert.Equal("Sent via game telemetry.", message);
        Assert.Equal("""{"action":"v_lights","hold":600}""", target.Body);
    }

    [Fact]
    public async Task Game_refusal_never_falls_through_to_keyboard()
    {
        int calls = 0;
        using var client = new HttpClient(new TestApi(path =>
        {
            calls++;
            return path switch
            {
                "/api/actions/dash" => new { game = new[] { "v_lights" }, holdable = Array.Empty<string>() },
                "/api/action" => new { ok = false, message = "Denied" },
                _ => throw new InvalidOperationException()
            };
        })) { BaseAddress = new Uri("http://127.0.0.1/") };
        var service = new GameInput(client, (_, _, _) => throw new InvalidOperationException());
        Assert.Equal("Action unavailable.", await service.Trigger(Build, Light with { Id = "v_self_destruct" }, default));
        Assert.Equal("Denied", await service.Trigger(Build, Light, default));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("allowed", 1)]
    [InlineData("conflict", 0)]
    [InlineData("stale", 0)]
    [InlineData("remote", 0)]
    [InlineData("unbound", 0)]
    [InlineData("invalid", 0)]
    public async Task Fallback_checks_the_latest_local_build_and_binding(string scenario, int expected)
    {
        var selection = scenario switch
        {
            "invalid" => Light with { Keys = "bad+l" },
            "unbound" => Light with { Keys = null },
            _ => Light
        };
        var fresh = scenario switch
        {
            "conflict" => Light with { Clash = ["v_power_toggle"] },
            "stale" => Light with { Keys = "b" },
            _ => selection
        };
        using var client = new HttpClient(new TestApi(path => path switch
        {
            "/api/actions/dash" => new { game = Array.Empty<string>(), holdable = Array.Empty<string>() },
            "/api/telemetry/link" => new { host = scenario == "remote" ? "192.168.1.11" : "" },
            "/api/desktop/binds" => new[] { Build with { Actions = [fresh] } },
            _ => throw new InvalidOperationException()
        })) { BaseAddress = new Uri("http://127.0.0.1/") };
        int presses = 0;
        var service = new GameInput(client, (path, codes, hold) =>
        {
            Assert.Equal(Build.Executable, path);
            Assert.Equal([0x11d, 0x26], codes);
            Assert.Equal(60, hold);
            presses++;
            return null;
        });
        await service.Trigger(Build, selection, default);
        Assert.Equal(expected, presses);
    }
}
