using System.Net;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class Release029Tests : DashboardTest
{
    protected override bool ReplayLog => true;
    private string Uex => Path.Combine(Data, "..", "uex");

    protected override void SeedData()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Live, "user", "client", "0", "Profiles", "default"));
        File.WriteAllText(Path.Combine(dir.FullName, "attributes.xml"),
            """<Attributes><Attr name="GameTelemetryDebugInfo" value="0"/></Attributes>""");
        Directory.CreateDirectory(Uex);
        void Feed(string name, string rows) => File.WriteAllText(Path.Combine(Uex, name + ".json"), "{\"data\":" + rows + "}");
        Feed("categories", """[{"id":7,"section":"Items","name":"Armor"}]""");
        Feed("star_systems", """[{"id":3,"name":"Stanton"}]""");
        Feed("marketplace_listings", """
            [{"id":8,"operation":"sell","price":"25.5","id_category":7,"id_star_system":3,"title":"Helmet","quality":"3",
              "user_username":"Pilot","photos":"https://other.invalid/img, https://cdn.uexcorp.space/a.jpg,https://cdn.uexcorp.space/a<","slug":"../bad"},
             {"title":"No id"}]
            """);
        Feed("commodities", """[{"id":2,"name":"Ore","is_illegal":1}]""");
        Feed("terminals", """
            [{"id":4,"type":"commodity_raw","is_available_live":1,"name":"Mine","star_system_name":"Stanton","city_name":"City"},
             {"id":5,"type":"commodity","is_available_live":0}]
            """);
        Feed("vehicles", """[{"name":"Ship","scu":40},{"name":"Concept","scu":100,"is_concept":1}]""");
        Feed("commodities_prices_all", """
            [{"id_terminal":4,"id_commodity":2,"price_buy":10,"scu_sell_avg":3},{"id_terminal":5,"id_commodity":2}]
            """);
        Feed("commodities_raw_prices_all", """[{"id_terminal":4,"id_commodity":2,"price_sell":20,"date_modified":99}]""");
    }

    [Fact]
    public async Task Only_png_snapshots_replace_the_diagnostic_image()
    {
        var path = Path.Combine(Data, "viewer-shot.png");
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M/wHwAF/gL+XwyT2QAAAABJRU5ErkJggg==");
        var result = await Send(new HttpRequestMessage(HttpMethod.Put,"debug/shot") { Content = new ByteArrayContent(bytes) });
        Assert.Equal(bytes.Length,result.GetProperty("bytes").GetInt32());
        using var rejected = await Client.PutAsync("debug/shot",new StringContent("invalid"));
        Assert.Equal(HttpStatusCode.BadRequest,rejected.StatusCode);
        Assert.Equal(bytes,File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Cargo_v2_merges_raw_prices_and_reuses_the_cache_offline()
    {
        var cargo = await Get("cargo");
        Assert.Equal(2, cargo.GetProperty("v").GetInt32());
        AssertJson("""[[2,4,10,0,0,3,0],[2,4,0,20,0,0,99]]""", cargo.GetProperty("rows"));
        AssertJson("""[{"id":4,"n":"Mine","sys":"Stanton","own":0,"at":["City"]}]""", cargo.GetProperty("shops"));
        AssertJson("""[["Ship",40]]""", cargo.GetProperty("ships"));
        AssertJson("""[{"id":2,"n":"Ore","ill":1}]""", cargo.GetProperty("goods"));
        File.Delete(Path.Combine(Uex, "commodities_prices_all.json"));
        await RestartAsync();
        AssertJson(cargo.GetRawText(), await Get("cargo"));
    }

    [Fact]
    public async Task Marketplace_filters_untrusted_images_and_invalid_slugs()
    {
        var market = await Get("market");
        AssertJson("""{"7":["Items","Armor"]}""", market.GetProperty("cats"));
        AssertJson("""{"3":"Stanton"}""", market.GetProperty("systems"));
        var row = Assert.Single(market.GetProperty("rows").EnumerateArray());
        Assert.Equal(25.5, row.GetProperty("price").GetDouble());
        Assert.Equal("Pilot", row.GetProperty("who").GetString());
        Assert.Equal("", row.GetProperty("slug").GetString());
        AssertJson("""["https://cdn.uexcorp.space/a.jpg"]""", row.GetProperty("pics"));
        File.Delete(Path.Combine(Uex, "marketplace_listings.json"));
        AssertJson(market.GetRawText(), await Get("market"));
        await RestartAsync();
        var offline = await Get("market");
        AssertJson("[]", offline.GetProperty("rows"));
        Assert.Equal("couldn't reach uexcorp.space",offline.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Debug_setting_and_pc_load_are_available_to_server_page()
    {
        var state = await WaitForState(s => s.TryGetProperty("pc", out var pc) && pc.ValueKind == JsonValueKind.Object);
        Assert.False(state.GetProperty("debugInfo").GetBoolean());
        var pc = state.GetProperty("pc");
        foreach (var name in new[] { "cpu","gpu","ram" }) Assert.True(pc.TryGetProperty(name, out _));
    }

    [Fact]
    public async Task Social_relay_is_idle_without_a_paired_device()
    {
        const string idle = """{"want":false,"asks":[]}""";
        AssertJson(idle,await Get("social"));
        AssertJson(idle,await Post("social","""{"friends":[],"ans":[{"key":"device:3","r":1}]}"""));
        AssertJson(idle,await Get("social"));
    }

    [Theory]
    [InlineData("cargo")]
    [InlineData("market")]
    [InlineData("social")]
    public async Task Only_local_pages_can_request_feeds(string endpoint)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,endpoint);
        request.Headers.Add("Origin","https://other.invalid");
        using var response = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden,response.StatusCode);
        Assert.Equal("nosniff",Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Contains("frame-ancestors 'self'",Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
    }
}
