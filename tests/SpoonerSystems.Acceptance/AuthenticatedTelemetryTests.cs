using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class AuthenticatedTelemetryTests : DashboardTest
{
    protected override bool ReplayTelemetry => true;
    private void Signal(string name) => File.WriteAllText(Path.Combine(Data, "..", name), "");
    protected override void SeedData() => Signal("require-auth");
    private const string Code = "sample-test-token";
    private static bool LiveFrame(JsonElement state) => state.GetProperty("live").ValueKind == JsonValueKind.Object;

    [Fact]
    public async Task Rejected_link_recovers_and_typed_code_is_protected_across_restart_and_clear()
    {
        var rejected = await WaitForState(s => s.GetProperty("telemetry").GetProperty("error").ValueKind == JsonValueKind.String);
        Assert.Equal("the game wants its telemetry passphrase",rejected.GetProperty("telemetry").GetProperty("error").GetString());
        var external = await Post("telemetry/link", """{"host":"8.8.8.8","code":"ignored"}""");
        Assert.True(external.TryGetProperty("error", out _));
        Assert.False((await Get("telemetry/link")).GetProperty("typed").GetBoolean());
        AssertJson("""{"ok":false,"status":"NOT_LISTED","message":""}""",await Post("action", """{"action":"v_lights"}"""));
        var invalid = await Post("telemetry/link", """{"code":"bad input"}""");
        Assert.True(invalid.TryGetProperty("error", out var reason) && reason.ValueKind == JsonValueKind.String);
        var result = await Post("telemetry/link", JsonSerializer.Serialize(new { code = Code }));
        Assert.Equal("typed", result.GetProperty("using").GetString());
        Assert.DoesNotContain(Code, result.GetRawText());
        await WaitForState(LiveFrame);
        var saved = File.ReadAllText(Path.Combine(Data, "telemetry-link.dat"));
        Assert.DoesNotContain(Code, saved);
        if (OperatingSystem.IsWindows())
        {
            // A round trip in one process alone cannot detect an incompatible DPAPI format.
            using var json = JsonDocument.Parse(saved);
            var stored = json.RootElement.GetProperty("code").GetBytesFromBase64();
            var raw = ProtectedData.Unprotect(stored, "SpoonerSystems telemetry link"u8.ToArray(), DataProtectionScope.CurrentUser);
            Assert.Equal(Code, Encoding.UTF8.GetString(raw));
        }
        await RestartAsync();
        await WaitForState(LiveFrame);
        Assert.True((await Get("telemetry/link")).GetProperty("typed").GetBoolean());
        var clear = await Post("telemetry/link", """{"clear":true}""");
        Assert.False(clear.GetProperty("typed").GetBoolean());
        AssertJson("null", clear.GetProperty("using"));
    }

    private async Task UseGameSettings()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Live, "user", "client", "0", "Profiles", "default"));
        File.WriteAllText(Path.Combine(dir.FullName, "attributes.xml"),
            $"""<Attributes><Attr name="GameTelemetryPassphrase" value="{Code}"/></Attributes>""");
        await RestartAsync();
        await WaitForState(LiveFrame);
    }

    [Fact]
    public async Task Game_settings_take_precedence_and_only_listed_actions_are_forwarded()
    {
        await UseGameSettings();
        var link = await Post("telemetry/link", """{"code":"unused-fallback"}""");
        Assert.Equal("game", link.GetProperty("using").GetString());
        Assert.DoesNotContain(Code, link.GetRawText());
        await WaitForState(LiveFrame);
        var list = await Get("actions");
        Assert.True(list.GetProperty("ok").GetBoolean());
        AssertJson("""{"action_name":"v_lights","category":"ship","holdable":true}""", list.GetProperty("actions")[0]);
        var dash = await Get("actions/dash");
        Assert.Contains("v_lights", dash.GetProperty("game").EnumerateArray().Select(e => e.GetString()));
        AssertJson("""["v_lights"]""", dash.GetProperty("holdable"));
        AssertJson("""{"ok":true,"status":"OK","message":"v_lights/500"}""",
            await Post("action", """{"action":"v_lights","hold":500}"""));
        Assert.Equal("v_power_toggle/0", (await Post("action", """{"action":"v_power_toggle","hold":500}""")).GetProperty("message").GetString());
        Assert.Equal("v_lights/0", (await Post("action", """{"action":"v_lights","hold":10001}""")).GetProperty("message").GetString());
        foreach (var action in new[] { "v_self_destruct", "unknown", "v_flightready" })
            Assert.Equal("NOT_LISTED", (await Post("action", JsonSerializer.Serialize(new {action}))).GetProperty("status").GetString());
    }

    private static JsonElement Vehicle(JsonElement state) => state.GetProperty("live").GetProperty("vehicle");

    [Fact]
    public async Task Tracked_objectives_survive_sparse_frames_only_until_the_revision_changes()
    {
        static JsonElement Actor(JsonElement s) => s.GetProperty("live").GetProperty("actor");
        static bool Step(JsonElement s, string step) => LiveFrame(s) &&
            Actor(s).GetProperty("contract") is { ValueKind: JsonValueKind.Object } c && c.GetProperty("objective").GetString() == step;
        Signal("track");
        await UseGameSettings();
        await WaitForState(s => Step(s, "Collect"));
        Signal("deliver");
        await WaitForState(s => Step(s, "Deliver"));
        Signal("revision-only");
        var sparse = await WaitForState(s => LiveFrame(s) && Actor(s).GetProperty("name").GetString() == "Sparse frame");
        Assert.True(Step(sparse, "Deliver"));
        Signal("new-revision");
        await WaitForState(s => LiveFrame(s) && Actor(s).GetProperty("contract").ValueKind == JsonValueKind.Null);
        using var history = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Data, "contract-seen.json")));
        AssertJson("""["Collect","Deliver"]""", history.RootElement.GetProperty("fixture").GetProperty("steps"));
    }

    [Fact]
    public async Task Stationary_gear_calibration_and_rejection_of_a_sudden_radar_jump()
    {
        Signal("flight");
        Signal("parked");
        await UseGameSettings();
        var file = Path.Combine(Data, "gear-heights-2.json");
        await WaitForState(_ => File.Exists(file) && new FileInfo(file).Length > 0);
        using var measurements = JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal(5, measurements.RootElement.GetProperty("TEST_Ship").GetDouble());
        Assert.Contains("TEST_Ship",File.ReadAllText(Path.Combine(Data,"landing-trace.csv")));
        Signal("takeoff");
        var filtered = await WaitForState(s =>
        {
            var f = Vehicle(s).GetProperty("flight");
            return f.TryGetProperty("radarHeld",out _) && f.GetProperty("radarAlt").GetDouble() > 5;
        });
        Assert.InRange(Vehicle(filtered).GetProperty("flight").GetProperty("radarAlt").GetDouble(),5,20);
        Signal("return");
        var biasFile = Path.Combine(Data,"gear-bias.json");
        await WaitForState(_ => File.Exists(biasFile) && new FileInfo(biasFile).Length > 0);
        using var biases = JsonDocument.Parse(File.ReadAllText(biasFile));
        Assert.InRange(biases.RootElement.GetProperty("TEST_Ship").GetDouble(),2,15);
    }

    [Fact]
    public async Task Pad_height_takes_priority_and_vertical_speed_bridges_missing_readings()
    {
        Signal("flight");
        await UseGameSettings();
        Signal("takeoff");
        Signal("radar");
        var departure = await WaitForState(s => Vehicle(s).GetProperty("flight").TryGetProperty("radarPad", out _));
        Assert.Equal(45, Vehicle(departure).GetProperty("flight").GetProperty("altEst").GetDouble());
        Signal("lost");
        var climbing = await WaitForState(s =>
        {
            var f = Vehicle(s).GetProperty("flight");
            return f.TryGetProperty("radarHeld", out _) && f.GetProperty("altEst").GetDouble() > 1;
        });
        var estimate = Vehicle(climbing).GetProperty("flight");
        Assert.Equal(estimate.GetProperty("altEst").GetDouble(), estimate.GetProperty("radarAlt").GetDouble());
        AssertJson("null", estimate.GetProperty("altitude"));
        Assert.InRange(estimate.GetProperty("altEst").GetDouble(), 1, 25);
    }

    [Fact]
    public async Task Radar_calibration_quantum_speed_missile_filter_and_completed_hop()
    {
        Signal("flight");
        await UseGameSettings();
        var landed = Vehicle(await Get("state")).GetProperty("flight");
        Assert.Equal(0, landed.GetProperty("radarAlt").GetDouble());
        Assert.Equal(0, landed.GetProperty("altEst").GetDouble());
        Signal("takeoff");
        Assert.True(landed.GetProperty("radarCal").GetBoolean());
        var climbing = await WaitForState(s => Vehicle(s).GetProperty("flight").TryGetProperty("radarPad", out _));
        Assert.Equal(45, Vehicle(climbing).GetProperty("flight").GetProperty("altEst").GetDouble());
        Signal("jump");
        var travel = await WaitForState(s =>
        {
            var f = Vehicle(s).GetProperty("flight");
            return f.TryGetProperty("speedFrom", out _) && f.GetProperty("speed").ValueKind == JsonValueKind.Number;
        });
        var flight = Vehicle(travel).GetProperty("flight");
        Assert.Equal("qt", flight.GetProperty("speedFrom").GetString());
        Assert.InRange(flight.GetProperty("speed").GetDouble(), 1000, 25000);
        Assert.Equal("nominal", Vehicle(travel).GetProperty("ann").GetProperty("misl").GetString());
        Signal("arrive");
        var arrival = await WaitForState(s => s.GetProperty("hop").ValueKind == JsonValueKind.Object);
        var hop = arrival.GetProperty("hop");
        Assert.Equal("Daymar", hop.GetProperty("dest").GetString());
        Assert.Equal(1, hop.GetProperty("n").GetInt32());
        Assert.Equal(90, hop.GetProperty("h0").GetDouble());
        Assert.InRange(hop.GetProperty("d").GetDouble(), 9000, 10000);
        Assert.Equal(42, Vehicle(arrival).GetProperty("flight").GetProperty("speed").GetDouble());
        Assert.Equal("nominal", Vehicle(arrival).GetProperty("ann").GetProperty("misl").GetString());
        Signal("new-ship");
        var changed = await WaitForState(s => Vehicle(s).GetProperty("className").GetString() == "TEST_Other");
        Assert.Equal("major_flashing", Vehicle(changed).GetProperty("ann").GetProperty("misl").GetString());
        AssertJson("null", Vehicle(changed).GetProperty("flight").GetProperty("altEst"));
    }
}
