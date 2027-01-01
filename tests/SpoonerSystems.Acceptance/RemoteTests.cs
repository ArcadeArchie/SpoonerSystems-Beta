using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class RemoteTests : DashboardTest
{
    private int port;
    private string Origin => $"http://127.0.0.1:{port}";
    protected override int SocialPort => port;
    protected override bool ReplayTelemetry => true;

    protected override void SeedData()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private HttpRequestMessage Request(string path, string? json = null)
    {
        var url = Origin + path;
        var request = json == null ? new HttpRequestMessage(HttpMethod.Get, url) : JsonRequest(HttpMethod.Post, url, json);
        // The bundled handler closes each device POST without advertising it.
        if (json != null) request.Headers.ConnectionClose = true;
        request.Headers.Add("Origin", Origin);
        return request;
    }

    private async Task<(string Id, string Code)> Pair(bool controls)
    {
        var state = await Post("remote", """{"on":true,"code":true}""");
        var code = state.GetProperty("code").GetString()!;
        Assert.Equal(8,code.Length);
        AssertJson("""{"ok":true}""",await Send(Request("/pair",JsonSerializer.Serialize(new { code }))));
        var local = await Get("remote");
        AssertJson("null",local.GetProperty("code"));
        var entry = Assert.Single(local.GetProperty("devices").EnumerateArray());
        Assert.False(entry.TryGetProperty("hash",out _));
        Assert.False(entry.GetProperty("ctrl").GetBoolean());
        var id = entry.GetProperty("id").GetString()!;
        if (controls) await Post("remote",JsonSerializer.Serialize(new { device = id, ctrl = true }));
        return (id,code);
    }

    [Fact]
    public async Task Same_dashboard_requires_controls_and_acknowledges_only_applied_changes()
    {
        if (LegacyRoot != null) return;
        var (id, _) = await Pair(false);
        var look = """{"k":{"psa.flight.ctrlFavs":"[]"},"cfg":{"lang":"en"},"def":{},"page":"flight","private":123}""";
        AssertJson("""{"ok":true}""",await Post("look",look));
        var remote = await Send(Request("/api/look"));
        Assert.False(remote.TryGetProperty("private",out _));
        Assert.Equal("flight",remote.GetProperty("page").GetString());
        AssertJson("""{"ok":true}""",await Send(Request("/api/look","""{"swap":true}""")));
        Assert.True((await Get("remote")).GetProperty("devices")[0].GetProperty("swap").GetBoolean());
        const string change = """{"ch":[{"page":"mining"}]}""";
        var denied = await Send(Request("/api/look",change));
        Assert.Equal("NOT_ALLOWED",denied.GetProperty("status").GetString());
        await Post("remote",JsonSerializer.Serialize(new {device=id,ctrl=true}));
        var invalid = await Send(Request("/api/look","""{"ch":[{"k":"psa.cfg","v":"bad"}]}"""));
        Assert.Equal("NOT_LISTED",invalid.GetProperty("status").GetString());
        var mixed = await Send(Request("/api/look","""{"ch":[{"page":"mining","k":"psa.cfg","v":"bad"}]}"""));
        Assert.Equal("NOT_LISTED",mixed.GetProperty("status").GetString());
        var seq = (await Send(Request("/api/look",change))).GetProperty("n").GetInt64();
        var queue = await Get("look/in");
        Assert.Equal(seq,queue.GetProperty("n").GetInt64());
        Assert.Equal("mining",queue.GetProperty("q")[0].GetProperty("ch")[0].GetProperty("page").GetString());
        await Post("look",JsonSerializer.Serialize(new {k=new {},cfg=new {},def=new {},page="mining",done=seq}));
        AssertJson("[]",(await Get("look/in")).GetProperty("q"));
        Assert.Equal(seq,(await Send(Request("/api/look"))).GetProperty("done").GetInt64());
        await Post("remote","""{"native":true}""");
        await Post("desktop/look",look);
        await Send(Request("/api/look",change));
        AssertJson("[]",(await Get("look/in")).GetProperty("q"));
        Assert.Single((await Get("desktop/look/in")).GetProperty("q").EnumerateArray());
        await Post("remote",JsonSerializer.Serialize(new {device=id,ctrl=false}));
        AssertJson("[]",(await Get("desktop/look/in")).GetProperty("q"));
    }

    [Fact]
    public async Task Browser_and_paired_clients_resolve_shared_assets_but_not_private_tables()
    {
        var root = Path.GetDirectoryName(Data)!;
        var resources = LegacyRoot == null ? "resources" : "app";
        void Write(string file, string value)
        {
            var path = Path.Combine(root,file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,value);
        }
        Write(resources+"/bp/blueprints.json","{}");
        Write(resources+"/fonts/example.woff2","font");
        Write("app/app-js/module.js","script");
        Write("resources/tables/internal.json","private");
        if (LegacyRoot != null)
        {
            Write("app/app-fonts/example.woff2","font");
            Write("app/map-js/module.js","script");
        }
        await Pair(false);
        foreach (var (url,expected) in new[] { ("/bp/blueprints.json","{}"), ("/fonts/example.woff2","font"),
            ("/app-fonts/example.woff2","font"), ("/app-js/module.js","script"), ("/map-js/module.js","script") })
        {
            Assert.Equal(expected,await Client.GetStringAsync(url));
            using var remote = await Client.SendAsync(Request(url));
            Assert.Equal(expected,await remote.EnsureSuccessStatusCode().Content.ReadAsStringAsync());
        }
        foreach (var url in new[] {"/tables/internal.json","/resources/tables/internal.json"})
        {
            using var local = await Client.GetAsync(url);
            using var remote = await Client.SendAsync(Request(url));
            Assert.False(local.IsSuccessStatusCode);
            Assert.False(remote.IsSuccessStatusCode);
        }
    }

    [Fact]
    public async Task Remote_dashboard_assets_require_pairing_and_follow_revocation()
    {
        static async Task<string> AssertPage(HttpResponseMessage response)
        {
            var html = await response.Content.ReadAsStringAsync();
            var csp = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
            Assert.Contains("frame-ancestors 'none'", csp);
            Assert.DoesNotContain("unsafe-inline", csp);
            var scripts = Regex.Matches(html, "<script>(.*?)</script>", RegexOptions.Singleline);
            Assert.NotEmpty(scripts);
            foreach (Match script in scripts)
            {
                var bytes = Encoding.UTF8.GetBytes(script.Groups[1].Value.ReplaceLineEndings("\n"));
                Assert.Contains($"'sha256-{Convert.ToBase64String(SHA256.HashData(bytes))}'", csp);
            }
            return html;
        }
        var app = Path.Combine(Data, "..", "app");
        Directory.CreateDirectory(Path.Combine(app, "js"));
        File.WriteAllText(Path.Combine(app, "index.html"), "<html><head><title>Test</title></head><body>Dashboard fixture<script>\r\nwindow.fixture=true;\r\n</script></body></html>");
        File.WriteAllText(Path.Combine(app, "js", "shell.js"), "window.fixture=true;");
        await Post("remote", """{"on":true}""");
        using var form = await Client.SendAsync(Request("/pair"));
        Assert.Equal(HttpStatusCode.OK, form.StatusCode);
        Assert.DoesNotContain("Dashboard fixture", await AssertPage(form));
        using var denied = await Client.SendAsync(Request("/js/shell.js"));
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        var (id, _) = await Pair(false);
        using var page = await Client.SendAsync(Request("/remote"));
        var pairedPage = await AssertPage(page);
        Assert.Contains("Dashboard fixture", pairedPage);
        if (LegacyRoot == null)
        {
            Assert.Contains("/js/samepc.js", pairedPage);
            Assert.Contains("/js/desktop-device.js", pairedPage);
        }
        Assert.Equal("window.fixture=true;", await Client.GetStringAsync(Origin + "/js/shell.js"));
        await Post("remote", JsonSerializer.Serialize(new { remove = id }));
        using var revoked = await Client.SendAsync(Request("/js/shell.js"));
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task Code_is_single_use_and_device_can_be_revoked()
    {
        await Send(Request("/api/config"),HttpStatusCode.Unauthorized);
        var (id, code) = await Pair(false);
        await Send(Request("/pair",JsonSerializer.Serialize(new { code })),HttpStatusCode.Forbidden);
        await Post("config","""{"lang":"de","gameRoot":"private","localOnly":true}""");
        AssertJson("""{"lang":"de"}""",await Send(Request("/api/config")));
        var denied = await Send(Request("/api/bpkeep","""{"hunt":"Gear","on":true}"""));
        Assert.Equal("NOT_ALLOWED",denied.GetProperty("status").GetString());
        await Post("remote",JsonSerializer.Serialize(new { remove = id }));
        await Send(Request("/api/config"),HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Paired_edits_merge_with_local_blueprints_and_reject_invalid_parts()
    {
        await Pair(true);
        await Post("bpkeep","""{"s":{"t":50,"hunt":["Initial"]}}""");
        foreach (var body in new[] { """{"hunt":"Gear","on":true}""", """{"tick":"Gear","part":2,"on":true}""",
            """{"move":"Gear","to":0}""", """{"got":"Initial","on":false}""", """{"rank":"Test","n":0}""" })
            AssertJson("""{"ok":true}""",await Send(Request("/api/bpkeep",body)));
        var invalid = await Send(Request("/api/bpkeep","""{"tick":"Gear","part":40,"on":true}"""));
        Assert.Equal("NOT_LISTED",invalid.GetProperty("status").GetString());
        var data = (await Get("bpkeep")).GetProperty("s");
        AssertJson("""["Gear","Initial"]""",data.GetProperty("hunt"));
        AssertJson("""{"Gear":{"2":1}}""",data.GetProperty("ticks"));
        AssertJson("""{"Test":0}""",data.GetProperty("ranks"));
        AssertJson("""{"Initial":0}""",data.GetProperty("got"));
        Assert.Equal(data.GetProperty("t").GetInt64(),(await Get("state")).GetProperty("bpT").GetInt64());
    }

    [Fact]
    public async Task Advertised_actions_use_game_rpc_and_key_requests_are_claimed_once()
    {
        await Pair(true);
        await WaitForState(s => s.GetProperty("telemetry").GetProperty("status").GetString() == "live");
        var rpc = await Send(Request("/api/action","""{"action":"v_lights","hold":500}"""));
        Assert.Equal("v_lights/500",rpc.GetProperty("message").GetString());
        var blocked = await Send(Request("/api/action","""{"action":"v_self_destruct"}"""));
        Assert.Equal("NOT_LISTED",blocked.GetProperty("status").GetString());

        var pending = Send(Request("/api/action","""{"action":"v_flightready","hold":150}"""));
        var state = await WaitForState(s => s.GetProperty("devkey").ValueKind == JsonValueKind.Object);
        var ask = state.GetProperty("devkey");
        Assert.Equal("v_flightready",ask.GetProperty("action").GetString());
        Assert.Equal(150,ask.GetProperty("hold").GetInt32());
        var id = ask.GetProperty("id").GetString();
        var claim = JsonSerializer.Serialize(new { claim = id });
        AssertJson("""{"mine":true}""",await Post("remote",claim));
        AssertJson("""{"mine":false}""",await Post("remote",claim));
        await Post("remote",JsonSerializer.Serialize(new { did = id, ok = true }));
        Assert.Equal("OK",(await pending).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Remote_stream_omits_local_data_and_rejects_foreign_origin_writes()
    {
        await Pair(true);
        using var request = Request("/api/action","""{"action":"@voices","on":true}""");
        request.Headers.Remove("Origin");
        request.Headers.Add("Origin","https://example.invalid");
        using var denied = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        using var stream = Request("/api/stream");
        using var response = await Client.SendAsync(stream,HttpCompletionOption.ResponseHeadersRead);
        var snapshot = await MirrorTests.Event(new StreamReader(await response.Content.ReadAsStreamAsync()));
        Assert.True(snapshot.GetProperty("ctrl").GetBoolean());
        foreach (var k in new[] { "devkey", "memory", "locate", "fix", "keybinds", "watched" })
            Assert.False(snapshot.TryGetProperty(k,out _));
    }
}

public sealed class MirrorTests : DashboardTest
{
    protected override bool ReplayTelemetry => true;

    internal static async Task<JsonElement> Event(StreamReader reader)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
            if (line.StartsWith("data: ")) return JsonSerializer.Deserialize<JsonElement>(line.AsSpan(6));
        throw new EndOfStreamException();
    }

    [Fact]
    public async Task Restricted_stream_redacts_actor_and_merges_current_mirror()
    {
        await WaitForState(s => s.GetProperty("live").ValueKind == JsonValueKind.Object);
        await Post("mirror","""{"page":"flight","drawer":true,"accent":"blue"}""");
        using var response = await Client.GetAsync("stream?stream=1",HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        var state = await Event(reader);
        Assert.True(state.GetProperty("stream").GetBoolean());
        Assert.Equal("flight",state.GetProperty("mirror").GetProperty("page").GetString());
        AssertJson("null",state.GetProperty("live").GetProperty("actor").GetProperty("name"));
        Assert.Equal("Test Pilot",(await Get("state")).GetProperty("live").GetProperty("actor").GetProperty("name").GetString());
        Assert.Equal(1,(await Get("state")).GetProperty("watched").GetInt32());
    }

    [Fact]
    public async Task Mirror_needs_initial_html_then_delivers_incremental_changes()
    {
        const string frame = "mirror/frame?ch=panel";
        var first = await Post(frame,"""{"value":1}""",HttpStatusCode.Conflict);
        Assert.Equal("html",first.GetProperty("need").GetString());
        await Post(frame,"""{"html":"<div>test</div>","css":"body{}","value":2}""");
        using var response = await Client.GetAsync("mirror/live?ch=panel",HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal("<div>test</div>",(await Event(reader)).GetProperty("html").GetString());
        Assert.Equal(1,(await Get("mirror/watching?ch=panel")).GetProperty("watching").GetInt32());
        await Post(frame,"""{"value":3}""");
        var next = await Event(reader);
        AssertJson("null",next.GetProperty("html"));
        AssertJson("null",next.GetProperty("css"));
        Assert.Equal(3,next.GetProperty("value").GetInt32());
    }
}
