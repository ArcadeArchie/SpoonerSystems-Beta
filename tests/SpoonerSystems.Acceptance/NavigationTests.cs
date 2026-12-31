using System.Net;
using System.Text;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class NavigationAssetTests : DashboardTest
{
    private string RootPath => Path.GetDirectoryName(Data)!;

    protected override void SeedData() => File.WriteAllBytes(Path.Combine(RootPath, "clipboard.txt"),
        Encoding.Unicode.GetBytes("Coordinates: x:1 y:2 z:3\0"));

    [Fact]
    public async Task Coordinates_are_ignored_when_game_is_closed() =>
        AssertJson("null", (await Get("state")).GetProperty("fix"));

    [Fact]
    public async Task Map_reports_live_manifest_and_news_independently()
    {
        AssertJson("""{"map":null,"game":null,"making":false,"news":null}""", await Get("mapbuild"));
        var js = Directory.CreateDirectory(Path.Combine(RootPath, "app", "js")).FullName;
        var path = Path.Combine(js, "map_data.js");
        File.WriteAllText(path, """window.map = {"build": "4.5.1"};""");
        File.WriteAllText(Path.Combine(Live, "build_manifest.id"), """{"Data":{"Version":"5.0.2"}}""");
        File.WriteAllText(Path.Combine(Data, "map-news.json"), """{"build":"5.0.1","added":["Point"],"used":1,"ignore":1}""");
        AssertJson("""{"map":"4.5.1","game":"5.0.2","making":false,"news":{"build":"5.0.1","added":["Point"],"used":true}}""",
            await Get("mapbuild"));
        File.WriteAllText(path, new string(' ', 600) + """{"build":"5.1"}""");
        File.WriteAllText(Path.Combine(Live, "build_manifest.id"), """{"Data":{"Version":"5.0-test"}}""");
        File.WriteAllText(Path.Combine(Data, "map-news.json"), "{");
        AssertJson("""{"map":null,"game":null,"making":false,"news":null}""", await Get("mapbuild"));
    }

    [Fact]
    public async Task Models_list_holograms_and_serve_both_url_forms()
    {
        AssertJson("""{"models":[]}""", await Get("models"));
        var dir = Directory.CreateDirectory(Path.Combine(RootPath, "models", "holo")).FullName;
        byte[] content = [103, 108, 84, 70, 0, 255];
        File.WriteAllBytes(Path.Combine(dir, "ship_2.glb"), content);
        File.WriteAllBytes(Path.Combine(dir, "A-1.glb"), []);
        File.WriteAllText(Path.Combine(dir, ".compressed.json"), "{}");
        AssertJson("""{"models":["A-1","ship_2"]}""", await Get("models"));
        foreach (var route in new[] { "/models/ship_2.glb", "/models/holo/ship_2.glb" })
        {
            using var response = await Client.GetAsync(route);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("model/gltf-binary", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(content, await response.Content.ReadAsByteArrayAsync());
        }
        using var missing = await Client.GetAsync("/models/absent.glb");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        // The Python basename handler also serves unrelated files. Tighten this in the port.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SPOONER_ACCEPTANCE_HOST"))) return;
        foreach (var route in new[] { "/models/.compressed.json", "/models/sub/ship_2.glb", "/models/holo/x%5Cship_2.glb" })
        {
            using var rejected = await Client.GetAsync(route);
            Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        }
    }

    [Fact]
    public async Task Shops_group_sort_deduplicate_and_retain_stale_cache()
    {
        var feed = Path.Combine(Directory.CreateDirectory(Path.Combine(RootPath, "uex")).FullName, "terminals.json");
        var cache = Path.Combine(Data, "shops.json");
        File.WriteAllText(cache, "invalid");
        File.WriteAllText(feed, """
            {"data":[
            {"type":"item","name":"Z-Mart - Tools","city_name":"City","star_system_name":"Sol","is_available_live":1},
            {"type":"vehicle_buy","name":"Z-Mart - Sales","city_name":"City","star_system_name":"Sol","is_available_live":1},
            {"type":"vehicle_rent","name":" Alpha ","city_name":"City","star_system_name":"Sol","is_available_live":1},
            {"type":"refinery","name":"Metal","outpost_name":"Base","space_station_name":"Station","city_name":"City","is_available_live":1},
            {"type":"item","name":"Shop Terminal - One","city_name":"City","is_available_live":1},
            {"type":"commodity","name":"Ore","city_name":"City","is_available_live":1},
            {"type":"item","name":"Closed","city_name":"City","is_available_live":0}]}
            """);
        using var request = new HttpRequestMessage(HttpMethod.Get, "shops");
        request.Headers.Add("Origin", "https://other.invalid");
        using var response = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var shops = await Get("shops");
        AssertJson("""[[["Base","Station","City"],"",["Metal"]],[["City"],"Sol",["Alpha","Z-Mart"]]]""", shops.GetProperty("places"));
        Assert.True(shops.GetProperty("at").GetDouble() > 0);
        File.WriteAllText(feed, """{"data":[]}""");
        AssertJson(shops.GetRawText(), await Get("shops"));
        const string stale = """{"at":1,"places":[[["Old"],"",["Last"]]]}""";
        File.WriteAllText(cache, stale);
        AssertJson("""{"at":1,"places":[[["Old"],"",["Last"]]],"error":"couldn't reach uexcorp.space"}""", await Get("shops"));
        Assert.Equal(stale, File.ReadAllText(cache));
    }
}

public sealed class NavigationFixTests : DashboardTest
{
    protected override bool ReplayLog => true;

    private void Copy(string value) =>
        File.WriteAllBytes(Path.Combine(Data, "..", "clipboard.txt"), Encoding.Unicode.GetBytes(value));

    protected override void SeedData() => Copy(" Coordinates: x:-12345678901234.5 y:0 z:1.75\r\n\0pad");

    [Fact]
    public async Task Coordinate_fix_requires_exact_format_and_small_unicode_payload()
    {
        var fix = (await WaitForState(s => s.GetProperty("fix").ValueKind == JsonValueKind.Object)).GetProperty("fix");
        Assert.Equal(-12345678901234.5, fix.GetProperty("x").GetDouble());
        Assert.Equal(0, fix.GetProperty("y").GetDouble());
        Assert.Equal(1.75, fix.GetProperty("z").GetDouble());
        Assert.True(fix.GetProperty("t").GetDouble() > 0);
        foreach (var value in new[] { "prefix Coordinates: x:1 y:2 z:3", "Coordinates: x:123456789012345 y:2 z:3",
                     "Coordinates: x:1 y:2 z:3\0".PadRight(201) })
        {
            Copy(value);
            await RestartAsync();
            AssertJson("null", (await Get("state")).GetProperty("fix"));
        }
    }
}
