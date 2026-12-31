using System.IO.Compression;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class MaintenanceTests : DashboardTest
{
    protected override bool Maintenance => true;
    private string Root => Path.GetDirectoryName(Data)!;
    private string Crashes => Path.Combine(Root, "Star Citizen", "Crashes");
    private JsonElement Uploaded => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(Root, "uploaded.json")));

    protected override void SeedData()
    {
        Directory.CreateDirectory(Path.Combine(Root, "app", "pilot", "guns"));
        Directory.CreateDirectory(Crashes);
        File.WriteAllText(Path.Combine(Root, "VERSION"), "0.2.11\n");
    }

    [Fact]
    public async Task Browser_errors_are_deduplicated_and_gun_overrides_survive_restart()
    {
        const string log = """{"msg":"unhandled error","src":"main.js","line":33,"stack":"first\nsecond"}""";
        AssertJson("""{"ok":true}""", await Post("clientlog", log));
        await Send(JsonRequest(HttpMethod.Put, "clientlog", log));
        var text = File.ReadAllText(Path.Combine(Data, "page-errors.log"));
        Assert.Single(text.Split("unhandled error").Skip(1));
        Assert.Contains("second", text);
        AssertJson("""{"ok":true}""", await Post("guncheck", """{"marks":{"pistol":[1,2]},"holds":{"gun":3}}"""));
        await Post("guncheck", """{"holds":{"gun":4}}""");
        await RestartAsync();
        AssertJson("""{"pistol":[1,2]}""", await Get("/pilot/guns/gun_check.json"));
        AssertJson("""{"gun":4}""", await Get("/pilot/guns/gun_holds.json"));
    }

    [Fact]
    public async Task Pending_crashes_are_local_until_sent_and_dismissal_persists()
    {
        AssertJson("""{"pending":null}""", await Get("report/pending"));
        File.WriteAllText(Path.Combine(Data, "crash-test.txt"), "Spooner Systems 0.2.11 - sample crash\ntrace");
        var pending = (await Get("report/pending")).GetProperty("pending");
        Assert.Contains("sample crash", pending.GetProperty("summary").GetString());
        Assert.Matches(@"^\d\d:\d\d$", pending.GetProperty("when").GetString());
        File.WriteAllText(Path.Combine(Data, "private.json"), "not included");
        var report = await Send(new HttpRequestMessage(HttpMethod.Post, "report?quiet=1"));
        Assert.True(report.GetProperty("ok").GetBoolean(), report.ToString());
        using (var zip = ZipFile.OpenRead(report.GetProperty("path").GetString()!))
        {
            Assert.NotNull(zip.GetEntry("crash-test.txt"));
            Assert.NotNull(zip.GetEntry("about.txt"));
            Assert.NotNull(zip.GetEntry("language.txt"));
            Assert.Null(zip.GetEntry("private.json"));
        }
        Assert.False(File.Exists(Path.Combine(Root, "uploaded.json")));
        AssertJson("""{"ok":true}""", await Send(new HttpRequestMessage(HttpMethod.Post, "report/dismiss")));
        await RestartAsync();
        AssertJson("""{"pending":null}""", await Get("report/pending"));
    }

    [Fact]
    public async Task Mining_reports_filter_attachments_and_scrub_logged_addresses()
    {
        File.WriteAllText(Path.Combine(Data, "page-errors.log"), "failure at 10.11.12.13\n");
        var result = await Post("report/send", """{"kind":"mining","note":"scanner","shot":"/9j/AAAA","pics":["bad","/9j/BBBB"]}""");
        AssertJson("""{"ok":true,"issue":42}""", result);
        var body = Uploaded;
        Assert.Equal("mining", body.GetProperty("kind").GetString());
        Assert.Equal("scanner", body.GetProperty("note").GetString());
        Assert.Equal("/9j/AAAA", body.GetProperty("shot").GetString());
        AssertJson("""["/9j/BBBB"]""", body.GetProperty("pics"));
        Assert.DoesNotContain("10.11.12.13", body.GetProperty("files").GetProperty("page-errors.log").GetString());
    }

    [Fact]
    public async Task Game_crash_submission_marks_only_the_sent_crash()
    {
        AssertJson("""{"crash":null}""", await Get("report/gamecrash"));
        Assert.False((await Post("report/sendgame", "{}")).GetProperty("ok").GetBoolean());
        var build = Path.Combine(Crashes, "build.info");
        File.WriteAllText(build, "Version: 4.8.0\nInitial Crash Owner: renderer\n<environment>LIVE</>\n");
        File.WriteAllText(Path.Combine(Crashes, "gpu_error.log"), "Device Lost");
        File.WriteAllText(Path.Combine(Crashes, "game.log"), "Fatal error at 10.20.30.40\n");
        var launcher = Directory.CreateDirectory(Path.Combine(Root, "EasyAntiCheat", "game", "session"));
        File.WriteAllText(Path.Combine(launcher.FullName, "anticheatlauncher-test.log"), "StarCitizen launch record\n");
        async Task<JsonElement> Crash() => (await Get("report/gamecrash")).GetProperty("crash");
        var crash = await Crash();
        Assert.Equal("4.8.0", crash.GetProperty("version").GetString());
        Assert.Equal("renderer", crash.GetProperty("owner").GetString());
        Assert.Equal("LIVE", crash.GetProperty("build").GetString());
        Assert.True(crash.GetProperty("gpu").GetBoolean());
        var reject = Path.Combine(Root, "reject");
        File.WriteAllText(reject, "");
        Assert.False((await Post("report/sendgame", "{}")).GetProperty("ok").GetBoolean());
        Assert.False((await Crash()).GetProperty("sent").GetBoolean());
        File.Delete(reject);
        AssertJson("""{"ok":true,"issue":42}""", await Post("report/sendgame", """{"note":"test"}"""));
        Assert.Equal("game", Uploaded.GetProperty("kind").GetString());
        Assert.Contains("StarCitizen launch record", Uploaded.ToString());
        Assert.DoesNotContain("10.20.30.40", Uploaded.ToString());
        await RestartAsync();
        Assert.True((await Crash()).GetProperty("sent").GetBoolean());
        File.SetLastWriteTimeUtc(build, DateTime.UtcNow.AddSeconds(5));
        Assert.False((await Crash()).GetProperty("sent").GetBoolean());
    }

    [Fact]
    public async Task Release_metadata_and_beta_requests_follow_the_bundled_contract()
    {
        var initial = await Get("update");
        AssertJson("""
            {"status":"idle","latest":null,"notes":"","error":null,"mb":0,"checked":0,"refused":false,"got":0,
             "size":null,"paused":false,"held":false,"again":0,"auto":false,"back":false,"hasMap":false,
             "current":"0.2.11","beta":false,"newer":false}
            """, initial);
        foreach (var route in new[] { "stable", "install", "pause?on=1" })
            AssertJson(initial.GetRawText(), await Send(new HttpRequestMessage(HttpMethod.Post, "update/" + route)));
        AssertJson("""{"on":true,"path":"/beta/me"}""", await Send(new HttpRequestMessage(HttpMethod.Post, "update/beta-guest")));
        AssertJson("""{"on":true,"path":"/beta/get"}""", await Send(new HttpRequestMessage(HttpMethod.Post, "update/beta-guest?get=1")));
        Assert.True((await Post("update/beta", """{"latest":"0.2.12.1","url":"https://invalid.invalid/"}"""))
            .GetProperty("refusedAsk").GetBoolean());
        var release = await Send(new HttpRequestMessage(HttpMethod.Post, "update/check"));
        Assert.Equal("0.2.12", release.GetProperty("latest").GetString());
        Assert.Equal("New map", release.GetProperty("notes").GetString());
        Assert.True(release.GetProperty("newer").GetBoolean());
        Assert.True(release.GetProperty("hasMap").GetBoolean());
        Assert.Equal(345678, release.GetProperty("size").GetInt64());
        Assert.False(release.TryGetProperty("url", out _));
    }

    [Fact]
    public async Task Beta_download_can_be_paused_and_resumed()
    {
        var beta = await Post("update/beta", JsonSerializer.Serialize(new
        {
            latest = "0.2.12.1", url = FixtureUrl + "/beta.zip", notes = "Preview", auto = true
        }));
        Assert.Equal("downloading", beta.GetProperty("status").GetString());
        Assert.True(beta.GetProperty("auto").GetBoolean());
        Assert.True(beta.GetProperty("newer").GetBoolean());
        var pause = await Send(new HttpRequestMessage(HttpMethod.Post, "update/pause?on=1"));
        Assert.True(pause.GetProperty("paused").GetBoolean());
        File.WriteAllText(Path.Combine(Root, "resume"), "");
        for (int i = 0; i < 60 && !pause.GetProperty("held").GetBoolean(); i++)
        {
            await Task.Delay(50);
            pause = await Get("update");
        }
        Assert.True(pause.GetProperty("held").GetBoolean(), pause.ToString());
        var resumed = await Send(new HttpRequestMessage(HttpMethod.Post, "update/pause?on=0"));
        Assert.False(resumed.GetProperty("paused").GetBoolean());
        await AssertRefused(resumed);
    }

    [Fact]
    public async Task Beta_can_switch_back_to_an_older_stable_version()
    {
        File.WriteAllText(Path.Combine(Root, "VERSION"), "0.2.13.1");
        await RestartAsync();
        var stable = await Send(new HttpRequestMessage(HttpMethod.Post, "update/stable"));
        Assert.True(stable.GetProperty("beta").GetBoolean());
        Assert.True(stable.GetProperty("back").GetBoolean());
        Assert.Equal("0.2.12", stable.GetProperty("latest").GetString());
        await AssertRefused(stable);
    }

    [Fact]
    public async Task Untrusted_release_never_replaces_the_running_installation()
    {
        await Send(new HttpRequestMessage(HttpMethod.Post, "update/check"));
        var result = await Send(new HttpRequestMessage(HttpMethod.Post, "update/install"));
        await AssertRefused(result);
        Assert.Equal("0.2.11", File.ReadAllText(Path.Combine(Root, "VERSION")).Trim());
    }

    private async Task AssertRefused(JsonElement result)
    {
        for (int i = 0; i < 80 && result.GetProperty("status").GetString() != "idle"; i++)
        {
            await Task.Delay(50);
            result = await Get("update");
        }
        Assert.True(result.GetProperty("refused").GetBoolean(), result.ToString());
        Assert.False(File.Exists(Path.Combine(Data, "update", "active")));
    }
}
