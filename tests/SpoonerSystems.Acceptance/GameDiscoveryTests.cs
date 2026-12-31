using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class GameDiscoveryTests : DashboardTest
{
    private string Root => Path.GetDirectoryName(Live)!;

    [Fact]
    public async Task Check_accepts_an_executable_and_find_returns_only_game_installations()
    {
        var exe = Path.Combine(Live, "Bin64", "StarCitizen.exe");
        var check = await Get("paths?check=" + Uri.EscapeDataString($" \"{exe}\" "));
        Assert.Equal(Live, check.GetProperty("path").GetString());
        Assert.True(check.GetProperty("ok").GetBoolean());
        Assert.True(check.GetProperty("builds").GetProperty("LIVE").GetProperty("game").GetBoolean());
        var found = Assert.Single((await Get("paths?find=1")).GetProperty("found").EnumerateArray());
        Assert.Equal(Root, found.GetProperty("path").GetString());
        File.Delete(exe);
        File.WriteAllText(Path.Combine(Live, "Game.log"), "");
        AssertJson("""{"found":[]}""", await Get("paths?find=1"));
        var onlyLog = await Get("paths?check=" + Uri.EscapeDataString(Root));
        Assert.False(onlyLog.GetProperty("ok").GetBoolean());
        AssertJson("""{"game":false,"log":true,"telemetry":false,"oldLines":false,"missing":5}""",
            onlyLog.GetProperty("builds").GetProperty("LIVE"));
    }

    [Fact]
    public async Task Config_accepts_single_and_multiple_roots_and_prioritizes_the_remembered_install()
    {
        var other = Path.Combine(Root, "Other installation");
        var ptu = Path.Combine(other, "PTU");
        Directory.CreateDirectory(Path.Combine(ptu, "Bin64"));
        File.WriteAllBytes(Path.Combine(ptu, "Bin64", "StarCitizen.exe"), []);
        await Post("config", JsonSerializer.Serialize(new { gameRoot = $" \"{other}\" " }));
        var first = await Get("paths");
        Assert.Equal(Root, first.GetProperty("default").GetString());
        Assert.Equal(other, Assert.Single(first.GetProperty("roots").EnumerateArray()).GetProperty("path").GetString());
        await Post("config", JsonSerializer.Serialize(new { gameRoots = new[] { Root, "", other } }));
        File.WriteAllText(Path.Combine(Data, "game-found.json"), JsonSerializer.Serialize(new { root = other }));
        var paths = await Get("paths");
        Assert.Equal(other, paths.GetProperty("found").GetString());
        Assert.Equal(new[] { other, Root }, paths.GetProperty("roots").EnumerateArray().Select(r => r.GetProperty("path").GetString()));
        AssertJson("""{"done":["PTU","LIVE"],"failed":[],"gameRunning":false}""", await Post("telemetry/enable", "{}"));
        Assert.True(File.Exists(Path.Combine(ptu, "USER.cfg")));
        Assert.True(File.Exists(Path.Combine(Live, "USER.cfg")));
    }

    [Fact]
    public async Task Old_lines_cleanup_preserves_comments_new_settings_and_backup_and_is_repeatable()
    {
        const string keep = "; grpc.client.server.port = 9999\nserver.game.telemetry.enabled = 1\r\nr_DisplayInfo = 2";
        const string old = "; --- Spooner Systems: the game's local telemetry feed. Remove these lines to switch it off. ---\r\n" +
            "Grpc.Client.Server.Enabled = 1\n grpc.client.server.address = 127.0.0.1:50051\r\ngrpc.client.server.port = 50051\n";
        var cfg = Path.Combine(Live, "USER.cfg");
        var log = Path.Combine(Live, "Game.log");
        File.WriteAllText(cfg, old + keep);
        File.WriteAllText(log, "FileVersion: 4.10.0");
        AssertJson("""{"done":[],"failed":[],"gameRunning":false}""",
            await Send(new HttpRequestMessage(HttpMethod.Post, "telemetry/old-lines")));
        Assert.Equal(old + keep, File.ReadAllText(cfg));
        File.WriteAllText(log, "FileVersion: 5.0.1");
        AssertJson("""{"done":["LIVE"],"failed":[],"gameRunning":false}""",
            await Send(new HttpRequestMessage(HttpMethod.Put, "telemetry/old-lines")));
        Assert.Equal(keep, File.ReadAllText(cfg));
        AssertJson("""{"done":[],"failed":[],"gameRunning":false}""",
            await Send(new HttpRequestMessage(HttpMethod.Post, "telemetry/old-lines")));
        Assert.Equal(old + keep, File.ReadAllText(Assert.Single(Directory.GetFiles(Live, "USER.cfg.before-spooner-*"))));
    }
}

public sealed class RunningGameTests : DashboardTest
{
    protected override bool ReplayLog => true;

    protected override void SeedData()
    {
        File.WriteAllText(Path.Combine(Live, "Game.log"), """
            <2025-01-02T03:04:05.000Z> FileVersion: 5.0.1
            [User CFG ] grpc.client.server.port = 53921
            [User CFG ] server.game.telemetry.enabled = 1
            <GRPC Server> Services configured: 1
            Endpoint '127.0.0.1:53921'
            """);
        File.WriteAllText(Path.Combine(Live, "USER.cfg"), "grpc.client.server.enabled = 0\n");
        var ptu = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Live)!, "PTU", "Bin64"));
        File.WriteAllBytes(Path.Combine(ptu.FullName, "StarCitizen.exe"), []);
    }

    [Fact]
    public async Task Only_running_build_supplies_diagnostics_and_local_telemetry_target()
    {
        var builds = (await Get("paths")).GetProperty("roots")[0].GetProperty("builds");
        Assert.True(builds.GetProperty("LIVE").GetProperty("running").GetBoolean());
        Assert.False(builds.GetProperty("PTU").GetProperty("running").GetBoolean());
        var says = (await Get("state")).GetProperty("gameSays");
        Assert.Equal(Live, says.GetProperty("path").GetString());
        Assert.Equal("THE GAME IS SENDING ON 127.0.0.1:53921", says.GetProperty("say").GetString());
        Assert.Equal("port = 53921, telemetry.enabled = 1", says.GetProperty("game").GetString());
        Assert.True(says.GetProperty("read").GetBoolean());
        Assert.True(says.GetProperty("restart").GetBoolean());
        AssertJson("""[["grpc.client.server.enabled = 0","grpc.client.server.enabled = 1"]]""", says.GetProperty("wrong"));
        var targets = (await Get("telemetry/link")).GetProperty("targets");
        Assert.Contains("127.0.0.1:53921", targets.EnumerateArray().Select(v => v.GetString()));
    }
}
