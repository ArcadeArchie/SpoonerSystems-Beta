using System.Net;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class GameFileTests : DashboardTest
{
    [Fact]
    public async Task Game_managed_telemetry_options_prevent_legacy_config_edits()
    {
        var profile = Directory.CreateDirectory(Path.Combine(Live, "user", "client", "0", "Profiles", "default"));
        File.WriteAllText(Path.Combine(profile.FullName, "attributes.xml"),
            """<Attributes><Attr name="GameTelemetryEnabled" value="0" /></Attributes>""");
        var status = await LiveStatus();
        Assert.True(status.GetProperty("v5").GetBoolean());
        AssertJson("""{"on":false,"actions":false,"debug":true,"pass":false,"debugSet":false}""", status.GetProperty("opts"));
        AssertJson("""{"done":[],"failed":[],"gameRunning":false}""", await Post("telemetry/enable", "{}"));
        Assert.False(File.Exists(Path.Combine(Live, "USER.cfg")));
    }

    [Fact]
    public async Task Existing_disabled_settings_are_corrected_without_duplicate_entries()
    {
        var file = Path.Combine(Live, "USER.cfg");
        File.WriteAllText(file, "grpc.client.server.enabled = 0\r\nserver.game.telemetry.enabled = false\r\n");
        Assert.Equal(2, (await LiveStatus()).GetProperty("wrong").GetInt32());
        await Send(new HttpRequestMessage(HttpMethod.Post, "telemetry/enable"));
        var lines = File.ReadAllLines(file);
        foreach (var name in new[] { "grpc.client.server.enabled", "server.game.telemetry.enabled" })
            Assert.Equal(name + " = 1", Assert.Single(lines, line => line.StartsWith(name)));
        Assert.Equal(0, (await LiveStatus()).GetProperty("wrong").GetInt32());
    }

    [Fact]
    public async Task Profile_list_ignores_invalid_xml_and_identifies_joysticks()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Live, "user", "client", "0", "Controls", "Mappings"));
        File.WriteAllText(Path.Combine(folder.FullName, "Broken.xml"), "<ActionMaps>");
        File.WriteAllText(Path.Combine(folder.FullName, "Pilot.xml"), """
            <ActionMaps profileName="Pilot"><ActionProfiles>
              <actionmap name="ship"><action name="unknown_test_action"/></actionmap>
              <options type="joystick" instance="1" Product="My stick {AB12}" />
            </ActionProfiles></ActionMaps>
            """);
        var result = await Get("keybinds/profiles?build=LIVE");
        var profile = Assert.Single(result.GetProperty("profiles").EnumerateArray());
        Assert.Equal("Pilot", profile.GetProperty("name").GetString());
        Assert.Equal(1, profile.GetProperty("unknown").GetInt32());
        AssertJson("""[{"inst":"1","product":"My stick","pid":"ab12"}]""", profile.GetProperty("devices"));
    }

    [Fact]
    public async Task Enabling_telemetry_preserves_user_settings_backs_up_once_and_is_repeatable()
    {
        var config = Path.Combine(Live, "USER.cfg");
        const string original = "; pilot's settings\r\nr_DisplayInfo = 2\r\n";
        File.WriteAllText(config, original);
        var before = await LiveStatus();
        Assert.False(before.GetProperty("telemetry").GetBoolean());
        Assert.True(before.GetProperty("missing").GetInt32() > 0);

        using var enable = new HttpRequestMessage(HttpMethod.Post, "telemetry/enable");
        AssertJson("""{"done":["LIVE"],"failed":[],"gameRunning":false}""", await Send(enable));
        var updated = File.ReadAllText(config);
        Assert.StartsWith(original, updated);
        foreach (var setting in new[]
        {
            "grpc.client.server.enabled = 1",
            "grpc.client.server.address = 127.0.0.1:50051",
            "grpc.client.server.port = 50051",
            "server.game.telemetry.enabled = 1",
            "server.game.telemetry.debug.displayinfo = 1"
        })
            Assert.Contains(setting, File.ReadAllLines(config));

        var after = await LiveStatus();
        Assert.True(after.GetProperty("telemetry").GetBoolean());
        Assert.Equal(0, after.GetProperty("missing").GetInt32());
        AssertJson("""{"done":[],"failed":[],"gameRunning":false}""", await Post("telemetry/enable", "{}"));
        Assert.Equal(updated, File.ReadAllText(config));
        var backup = Assert.Single(Directory.GetFiles(Live, "USER.cfg.before-spooner-*"));
        Assert.Equal(original, File.ReadAllText(backup));
    }

    private async Task<JsonElement> LiveStatus()
    {
        var paths = await Get("paths");
        var root = Assert.Single(paths.GetProperty("roots").EnumerateArray());
        Assert.Equal(Path.GetDirectoryName(Live), root.GetProperty("path").GetString());
        return root.GetProperty("builds").GetProperty("LIVE");
    }

    [Fact]
    public async Task Restoring_bindings_detects_external_edits_and_backs_up_the_edited_file()
    {
        var profile = Directory.CreateDirectory(Path.Combine(Live, "user", "client", "0", "Profiles", "default"));
        var file = Path.Combine(profile.FullName, "actionmaps.xml");
        const string original = """<ActionProfiles profileName="first"/>""";
        const string edited = """<ActionProfiles profileName="second"/>""";
        File.WriteAllText(file, original);
        var first = await Get("keybinds/user?build=LIVE");
        Assert.Equal(original, first.GetProperty("xml").GetString());
        var timestamp = File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file, edited);
        File.SetLastWriteTimeUtc(file, timestamp.AddSeconds(10));

        var stale = await Restore(first, HttpStatusCode.Conflict);
        AssertJson("""{"ok":false,"why":"changed"}""", stale);
        Assert.Equal(edited, File.ReadAllText(file));

        var latest = await Get("keybinds/user?build=LIVE");
        Assert.Equal(edited, latest.GetProperty("xml").GetString());
        var restored = await Restore(latest, HttpStatusCode.OK);
        Assert.True(restored.GetProperty("ok").GetBoolean());
        Assert.Equal(original, restored.GetProperty("user").GetProperty("xml").GetString());
        Assert.Equal(original, File.ReadAllText(file));
        var backup = Assert.Single(Directory.GetFiles(Path.Combine(Data, "keybinds", "LIVE", "backups"), "*.xml"));
        Assert.Equal(Path.GetFileName(backup), restored.GetProperty("backup").GetString());
        Assert.Equal(edited, File.ReadAllText(backup));
    }

    private Task<JsonElement> Restore(JsonElement user, HttpStatusCode status)
        => Post("keybinds/restore", JsonSerializer.Serialize(new { build = "LIVE", saved = user.GetProperty("saved") }), status);

    [Theory]
    [InlineData("user")]
    [InlineData("profiles")]
    public async Task Missing_game_build_does_not_fall_back_to_live_bindings(string endpoint)
    {
        var result = await Get($"keybinds/{endpoint}?build=PTU", HttpStatusCode.NotFound);
        Assert.Contains("PTU", result.GetProperty("error").GetString());
    }
}
