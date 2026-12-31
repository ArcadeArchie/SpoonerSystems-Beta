using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class SocialTests : DashboardTest
{
    private int port;
    protected override int SocialPort => port;
    protected override void SeedData()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        static object Device(string id, bool ctrl) => new
        {
            id, ctrl, name = "Test", added = 1, hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("test-" + id)))
        };
        File.WriteAllText(Path.Combine(Data,"remote.json"),JsonSerializer.Serialize(new
            { on = true, devices = new[] { Device("one",true),Device("two",false) } }));
    }

    private async Task<JsonElement> Device(string id, string? body = null, string path = "social", HttpStatusCode expected = HttpStatusCode.OK)
    {
        string origin = $"http://127.0.0.1:{port}";
        var url = origin + "/api/" + path;
        var request = body == null ? new HttpRequestMessage(HttpMethod.Get,url) : JsonRequest(HttpMethod.Post,url,body);
        if (body != null) request.Headers.ConnectionClose = true;
        request.Headers.Add("Origin",origin);
        request.Headers.Add("Cookie",$"spooner_device_{port}=test-{id}");
        return await Send(request,expected);
    }

    [Fact]
    public async Task Paired_device_polls_for_changes_and_receives_only_its_own_reply()
    {
        await Device("other",expected:HttpStatusCode.Unauthorized);
        AssertJson("""{"n":0,"doc":null}""",await Device("one"));
        AssertJson("""{"want":true,"asks":[]}""",await Post("social","""{"friends":["Pilot"]}"""));
        AssertJson("""{"n":1,"doc":{"friends":["Pilot"]}}""",await Device("one"));
        AssertJson("""{"ok":true}""",await Device("one","""{"t":"lfg","base":"lfg","path":"list","id":9,"b":{}}"""));
        var query = Assert.Single((await Get("social")).GetProperty("asks").EnumerateArray());
        Assert.Equal("one:9",query.GetProperty("key").GetString());
        AssertJson("[]",(await Get("social")).GetProperty("asks"));
        await Post("social","""{"friends":["Pilot"],"ans":[{"key":"one:9","r":"ok"}]}""");
        AssertJson("""{"n":1}""",await Device("two",path:"social?have=1"));
        AssertJson("""{"n":1,"ans":[{"id":"9","r":"ok","err":null}]}""",await Device("one",path:"social?have=1"));
        AssertJson("""{"n":1}""",await Device("one",path:"social?have=1"));
    }

    [Fact]
    public async Task Paired_reads_and_controls_have_different_permissions()
    {
        var denied = await Device("two","""{"t":"join","code":"ABC-123"}""");
        Assert.Equal("NOT_ALLOWED",denied.GetProperty("status").GetString());
        var invalid = await Device("one","""{"t":"cmd","cmd":"unlisted","a":[]}""");
        Assert.Equal("NOT_LISTED",invalid.GetProperty("status").GetString());
        AssertJson("""{"ok":true}""",await Device("two","""{"base":"org","path":"find","id":7}"""));
        AssertJson("""{"ok":true}""",await Device("one","""{"t":"join","code":"ABC-123"}"""));
        Assert.Equal(2,(await Get("social")).GetProperty("asks").GetArrayLength());
    }
}
