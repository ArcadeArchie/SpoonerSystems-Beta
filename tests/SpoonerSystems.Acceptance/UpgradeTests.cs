namespace SpoonerSystems.Acceptance;

public sealed class UpgradeTests : DashboardTest
{
    // Fixed examples of 0.2.6 save files, independent of the server under test.
    private const string Config = """{"lang":"de","ctrlFavs":["light"]}""";
    private const string Blueprints = """{"hunt":["item"],"ticks":{},"got":{},"ranks":{},"t":1700000000000}""";
    private const string Wheel = """{"ship":{"ship1":{"n":3,"t":1700000000000}},"emote":{}}""";
    private const string Markers = """
        {"k":"0123456789abcdef","v":1700000000001,"go":"one",
         "marks":[{"id":"one","b":"Daymar","v":[100,200,300],"t":1700000000000}]}
        """;

    protected override void SeedData()
    {
        File.WriteAllText(Path.Combine(Data, "config.json"), Config);
        File.WriteAllText(Path.Combine(Data, "blueprints-kept.json"), Blueprints);
        File.WriteAllText(Path.Combine(Data, "wheel-used.json"), Wheel);
        File.WriteAllText(Path.Combine(Data, "markers.json"), Markers);
    }

    [Fact]
    public async Task Existing_026_saves_are_visible_on_first_launch()
    {
        AssertJson(Config, await Get("config"));
        AssertJson(Blueprints, (await Get("bpkeep")).GetProperty("s"));
        AssertJson(Wheel, await Get("used"));
        var markers = await Get("marks");
        Assert.Equal("0123456789abcdef", markers.GetProperty("k").GetString());
        Assert.Equal("one", markers.GetProperty("go").GetString());
        var marker = Assert.Single(markers.GetProperty("marks").EnumerateArray());
        Assert.Equal("one", marker.GetProperty("id").GetString());
        Assert.Equal("Daymar", marker.GetProperty("b").GetString());
        AssertJson("[100,200,300]", marker.GetProperty("v"));
    }
}
