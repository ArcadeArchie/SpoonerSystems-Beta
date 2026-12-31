using System.Net;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class SavedDataTests : DashboardTest
{
    [Fact]
    public async Task Blueprint_progress_is_cleaned_and_older_devices_cannot_roll_it_back()
    {
        AssertJson("""{"s":null}""", await Get("bpkeep"));
        var result = await Post("bpkeep", """
            {"s":{
              "hunt":["alpha",42,"beta"],
              "ticks":{"alpha":{"1":1,"bad":1}},
              "got":{"alpha":true,"beta":0,"other":"unknown"},
              "ranks":{"alpha":3,"beta":100,"gamma":-1},
              "t":1234
            }}
            """);
        const string expected = """
            {"hunt":["alpha","beta"],"ticks":{"alpha":{"1":1}},
             "got":{"alpha":1,"beta":0},"ranks":{"alpha":3},"t":1234}
            """;
        Assert.True(result.GetProperty("ok").GetBoolean());
        AssertJson(expected, result.GetProperty("s"));
        var stale = await Post("bpkeep", """{"s":{"t":1233,"hunt":[]}}""");
        AssertJson(expected, stale.GetProperty("s"));
        await Post("bpkeep", """{"s":null}""", HttpStatusCode.BadRequest);
        await RestartAsync();
        AssertJson(expected, (await Get("bpkeep")).GetProperty("s"));
    }

    private const string PutMarker = """
        {"put":[{"id":"mine-1","b":"Daymar","v":[1,2.25,-3],"t":1234,"name":"Site"}]}
        """;

    [Fact]
    public async Task Map_marker_edits_keep_coordinates_and_deleting_the_destination_clears_guidance()
    {
        var created = await Post("marks", PutMarker);
        var key = created.GetProperty("k").GetString();
        Assert.Matches("^[0-9a-f]{16}$", key);
        var edited = await Post("marks", $$"""
            {"k":"{{key}}","go":"mine-1","set":[{"id":"mine-1","name":"Landing"}]}
            """);
        Assert.True(edited.GetProperty("v").GetInt64() > created.GetProperty("v").GetInt64());
        Assert.Equal("mine-1", edited.GetProperty("go").GetString());
        var marker = Assert.Single(edited.GetProperty("marks").EnumerateArray());
        Assert.Equal("Landing", marker.GetProperty("name").GetString());
        AssertJson("[1,2.25,-3]", marker.GetProperty("v"));
        await RestartAsync();
        AssertJson(edited.GetRawText(), await Get("marks"));
        var deleted = await Post("marks", $$"""{"k":"{{key}}","del":["mine-1"]}""");
        AssertJson("[]", deleted.GetProperty("marks"));
        Assert.Equal("", deleted.GetProperty("go").GetString());
        Assert.Equal(deleted.GetProperty("v").GetInt64(), (await Get("state")).GetProperty("mksT").GetInt64());
    }

    [Fact]
    public async Task Mismatched_lists_and_invalid_coordinates_leave_the_original_marker_untouched()
    {
        var saved = await Post("marks", PutMarker);
        var key = saved.GetProperty("k").GetString()!;
        var other = (key[0] == '0' ? "1" : "0") + key[1..];
        var conflict = await Post("marks", $$"""{"k":"{{other}}","del":["mine-1"]}""");
        AssertJson("""{"ok":false,"status":"OTHER_LIST"}""", conflict);
        await Post("marks", $$"""
            {"k":"{{key}}","put":[{"id":"bad","b":"Daymar","v":[1,2],"t":1234}],"del":["mine-1"]}
            """, HttpStatusCode.BadRequest);
        AssertJson(saved.GetRawText(), await Get("marks"));
    }

    [Fact]
    public async Task Wheel_usage_counts_are_independent_and_concurrent_taps_are_not_lost()
    {
        const string ship = """{"list":"ship","id":"test"}""";
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Post("used", ship)));
        await Post("used", """{"list":"emote","id":"test"}""");
        await Post("used", """{"list":"invalid","id":"test"}""", HttpStatusCode.BadRequest);
        await RestartAsync();
        var counts = await Get("used");
        var entry = counts.GetProperty("ship").GetProperty("test");
        Assert.Equal(5, entry.GetProperty("n").GetInt32());
        Assert.True(entry.GetProperty("t").GetInt64() > 0);
        Assert.Equal(1, counts.GetProperty("emote").GetProperty("test").GetProperty("n").GetInt32());
        Assert.False(counts.TryGetProperty("invalid", out _));
    }
}
