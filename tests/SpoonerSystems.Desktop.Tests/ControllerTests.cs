using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Capture_uses_signed_ranges_and_ignores_center_jitter_and_preheld_buttons()
    {
        Assert.Equal(-1, ControllerReader.Normalize(0x8000, 16, -32768, 32767));
        Assert.Equal(1, ControllerReader.Normalize(0x7fff, 16, -32768, 32767));
        Assert.Equal(0, ControllerReader.Normalize(127, 8, 0, 254));
        var detector = new ControllerCapture();
        Assert.Null(detector.Detect(new("HID 1", false, new() { ["rotz"] = .1 }, []), false, true));
        Assert.Null(detector.Detect(new("HID 1", false, new() { ["rotz"] = .12 }, []), false, true));
        Assert.Equal("rotz", detector.Detect(new("HID 1", false, new() { ["rotz"] = -.9 }, []), false, true));
        Assert.Equal("button14", detector.Detect(new("HID 2", false, [], ["button14"]), false, false));
        Assert.Null(detector.Detect(new("XInput 1", true, [], ["a"]), true, false));
        Assert.Null(detector.Detect(new("XInput 1", true, [], ["a"]), true, false));
        Assert.Equal("b", detector.Detect(new("XInput 1", true, [], ["a", "b"]), true, false));
    }

    [Fact]
    public async Task Native_catalogue_device_edits_and_profile_review_use_the_isolated_game_only()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerControllers-");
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
                <ActionMaps><ActionProfiles profileName="default">
                  <options type="joystick" instance="2" Product="Pedals {1234}"/>
                  <actionmap name="player">
                    <action name="jump"><rebind input="kb1_j"/><rebind input="js1_button1"/><rebind input="js2_button5"/></action>
                  </actionmap></ActionProfiles></ActionMaps>
                """;
            File.WriteAllText(path, xml);
            string[] Inputs() => XDocument.Load(path).Descendants("rebind").Select(r => (string)r.Attribute("input")!).ToArray();
            var catalog = Directory.CreateDirectory(Path.Combine(temp.FullName, "keybinds"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "keybinds", "LIVE.json"), Path.Combine(catalog.FullName, "LIVE.json"));
            var url = await host.StartAsync();
            await session.Dispatch(async () =>
            {
                var window = new MainWindow(Path.Combine(temp.FullName, "data", "desktop.json"));
                window.Show();
                var run = window.ConnectAsync(Task.FromResult(url));
                try
                {
                    window.KeysPage.IsSelected = true;
                    await Until(() => window.ActionList.ItemCount == 42);
                    window.KeyView.SelectedIndex = 1;
                    Assert.Equal(1104, window.ActionList.ItemCount);
                    window.Search.Text = "jump";
                    await Until(() => window.ActionList.ItemCount < 100);
                    window.ActionList.SelectedItem = window.ActionList.Items.OfType<ActionRow>().Single(r => r.Binding.Id == "jump");
                    Assert.False(window.SendAction.IsEnabled);
                    window.Device.SelectedIndex = 4;
                    Assert.Contains("Pedals", window.Device.SelectedItem?.ToString());
                    Assert.StartsWith("BUTTON5", window.KeyInfo.Text);
                    window.InputName.Text = "button12";
                    Click(window.UseInput);
                    Render(window, "joystick");
                    Assert.Equal(xml, File.ReadAllText(path));
                    Click(window.ApplyKey);
                    await Until(() => window.Reload.IsEnabled && Inputs().Contains("js2_button12"));
                    Assert.Contains("js1_button1", Inputs());
                    Assert.Contains("kb1_j", Inputs());
                    window.Device.SelectedIndex = 2;
                    window.InputName.Text = "shoulderl+a";
                    Click(window.UseInput);
                    Click(window.ApplyKey);
                    await Until(() => window.Reload.IsEnabled && Inputs().Contains("gp1_shoulderl+a"));
                    window.Device.SelectedIndex = 1;
                    Click(window.Capture);
                    Render(window, "mouse");
                    var pos = window.MouseZone.TranslatePoint(new Point(18, 12), window)!.Value;
                    window.MouseDown(pos, MouseButton.Middle);
                    window.MouseUp(pos, MouseButton.Middle);
                    Assert.True(window.ApplyKey.IsEnabled);
                    Click(window.ApplyKey);
                    await Until(() => window.Reload.IsEnabled && Inputs().Contains("mo1_mouse3"));
                    window.KeyView.SelectedIndex = 2;
                    window.DisplaySamples([new("Pedals", false, new() { ["z"] = .7 }, ["button2"]),
                        new("XInput 1", true, new() { ["thumblx"] = -.6, ["thumbly"] = .34, ["triggerl"] = .8 }, ["shoulderl", "b"])]);
                    Assert.Equal(4, window.ControllerRows.GetVisualDescendants().OfType<ProgressBar>().Count());
                    Render(window, "controllers");
                    window.KeyView.SelectedIndex = 3;
                    window.ExportName.Text = "Pilot";
                    Click(window.ExportProfile);
                    await Until(() => window.SavedProfiles.ItemCount == 1 && window.Reload.IsEnabled);
                    window.SavedProfiles.SelectedIndex = 0;
                    Render(window, "profiles");
                    Assert.Contains("Pedals", window.ReviewBody.Text);
                    Click(window.ImportProfile);
                    Assert.True(window.ConfirmTools.IsVisible);
                    Click(window.CancelProfile);
                    Assert.Contains("js2_button12", Inputs());
                    await window.PreviewXml("""
                        <ActionMaps profileName="Guest"><actionmap name="player">
                        <action name="jump"><rebind input="js2_button8"/></action></actionmap></ActionMaps>
                        """);
                    var target = window.SwapSlots.GetVisualDescendants().OfType<ComboBox>().ElementAt(1);
                    target.SelectedIndex = 0;
                    window.ImportMode.SelectedIndex = 1;
                    Click(window.ImportProfile);
                    Click(window.ConfirmProfile);
                    await Until(() => window.Reload.IsEnabled && window.KeyStatus.Text!.Contains("No compatible assignments"));
                    Assert.Contains("js2_button12", Inputs());
                    Click(window.CancelProfile);
                    target.SelectedIndex = 3;
                    Click(window.ImportProfile);
                    Assert.DoesNotContain("js3_button8", Inputs());
                    Click(window.ConfirmProfile);
                    await Until(() => window.Reload.IsEnabled && Inputs().Contains("js3_button8"));
                    Click(window.RestoreOriginal);
                    Click(window.ConfirmProfile);
                    await Until(() => window.Reload.IsEnabled && File.ReadAllText(path) == xml);
                    Click(window.PreviewAssignment);
                    await Until(() => window.ConfirmTools.IsVisible);
                    Click(window.CancelProfile);
                    Assert.Equal(xml, File.ReadAllText(path));
                    window.MfdPage.IsSelected = true;
                    // Capture pumps the dispatcher and can deliver a real standby poll.
                    // Finish layout and reloads before injecting the synthetic seated frame.
                    Render(window, "mfd-standby");
                    await Until(() => window.Reload.IsEnabled);
                    var frame = InstrumentFrame();
                    window.ShowSnapshot(frame with { Live = frame.Live! with { Actor = frame.Live.Actor! with { Locomotion = "seated" } } });
                    var power = window.Board.Panels["mfd2"];
                    var buttons = power.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is string).ToArray();
                    Assert.Contains(buttons, b => b.Tag as string == "v_engineering_assignment_shields_max");
                    Assert.All(buttons, b => Assert.True(b.IsEnabled));
                    Click(window.EditLayout);
                    Assert.All(buttons, b => Assert.False(b.IsEnabled));
                    Click(window.CancelLayout);
                    window.ShowSnapshot(frame);
                    Assert.All(buttons, b => Assert.False(b.IsEnabled));
                    window.ShowSnapshot(new());
                    Assert.All(buttons, b => Assert.False(b.IsEnabled));
                    window.ShowSnapshot(frame with { Live = frame.Live! with { Actor = frame.Live.Actor! with { Locomotion = "seated" } } });
                    Render(window, "mfd-buttons");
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
}
