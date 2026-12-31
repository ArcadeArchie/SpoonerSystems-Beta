using System.Net;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class DashboardTests : DashboardTest
{
    [Fact]
    public async Task Before_connection_the_dashboard_has_no_stale_game_data()
    {
        var state = await Get("state");
        Assert.Equal("starting", state.GetProperty("telemetry").GetProperty("status").GetString());
        Assert.Equal(0, state.GetProperty("telemetry").GetProperty("frames").GetInt64());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("live").ValueKind);
        AssertJson("[]", state.GetProperty("events"));
        AssertJson("[]", state.GetProperty("helper").GetProperty("missions"));
        Assert.False(state.GetProperty("keybinds").GetProperty("game").GetBoolean());
    }

    [Fact]
    public async Task Settings_round_trip_across_restart_and_put_replaces_removed_keys()
    {
        const string settings = """{"lang":"de","panels":["Köln","🚀"],"audio":{"volume":0.75,"muted":false}}""";
        AssertJson("{}", await Get("config"));
        using var request = JsonRequest(HttpMethod.Put, "config", settings);
        request.Headers.Add("Origin", Client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        AssertJson("""{"ok":true}""", await Send(request));
        await RestartAsync();
        AssertJson(settings, await Get("config"));
        await Send(JsonRequest(HttpMethod.Put, "config", """{"lang":"en"}"""));
        AssertJson("""{"lang":"en"}""", await Get("config"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task Invalid_settings_do_not_erase_the_last_good_save(string invalid)
    {
        const string valid = """{"lang":"de"}""";
        await Send(JsonRequest(HttpMethod.Put, "config", valid));
        var error = await Send(JsonRequest(HttpMethod.Put, "config", invalid), HttpStatusCode.BadRequest);
        Assert.False(error.GetProperty("ok").GetBoolean());
        Assert.False(string.IsNullOrEmpty(error.GetProperty("error").GetString()));
        AssertJson(valid, await Get("config"));
    }

    [Theory]
    [InlineData("Origin", "https://example.invalid")]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Host", "example.invalid")]
    public async Task Foreign_pages_cannot_overwrite_local_settings(string header, string value)
    {
        using var request = JsonRequest(HttpMethod.Put, "config", """{"lang":"en"}""");
        request.Headers.Add(header, value);
        using var response = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        AssertJson("{}", await Get("config"));
    }

    [Fact]
    public async Task Open_dashboard_receives_an_initial_snapshot_and_a_new_version_when_blueprints_change()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var response = await Client.GetAsync("stream", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));

        var first = await ReadEvent(reader, timeout.Token);
        Assert.Equal(0, first.GetProperty("bpT").GetInt64());
        var version = first.GetProperty("server").GetProperty("version").GetInt64();
        await Post("bpkeep", """{"s":{"hunt":["item"],"t":123456}}""");
        JsonElement next;
        do
        {
            next = await ReadEvent(reader, timeout.Token);
        } while (next.GetProperty("bpT").GetInt64() != 123456);
        Assert.True(next.GetProperty("server").GetProperty("version").GetInt64() > version);
        Assert.Equal(123456, (await Get("state")).GetProperty("bpT").GetInt64());
    }

    private static async Task<JsonElement> ReadEvent(StreamReader reader, CancellationToken token)
    {
        while (await reader.ReadLineAsync(token) is { } line)
        {
            if (!line.StartsWith("data:")) continue;
            Assert.Equal("", await reader.ReadLineAsync(token));
            return JsonSerializer.Deserialize<JsonElement>(line.AsSpan(5));
        }
        throw new EndOfStreamException("Dashboard stream closed before the next snapshot.");
    }
}

public sealed class TelemetryTests : DashboardTest
{
    protected override bool ReplayTelemetry => true;

    [Fact]
    public async Task Game_frames_are_combined_and_normalized_for_the_dashboard()
    {
        var state = await WaitForState(s => s.GetProperty("telemetry").GetProperty("frames").GetInt64() >= 2);

        Assert.Equal("live", state.GetProperty("telemetry").GetProperty("status").GetString());
        var live = state.GetProperty("live");
        var actor = live.GetProperty("actor");
        Assert.Equal("Test Pilot", actor.GetProperty("name").GetString());
        Assert.Equal("seated", actor.GetProperty("locomotion").GetString());
        Assert.Equal(1234567, actor.GetProperty("uec").GetInt64());
        AssertJson("""["Daymar"]""", actor.GetProperty("location"));
        AssertJson("""["moon"]""", actor.GetProperty("placeIds"));
        AssertJson("""{"cur":75,"max":100}""", actor.GetProperty("vitals").GetProperty("health"));
        Assert.Equal("TEST_Ship", live.GetProperty("vehicle").GetProperty("className").GetString());
        Assert.Equal(0.875, live.GetProperty("vehicle").GetProperty("health").GetDouble());
        Assert.Equal("Group A", live.GetProperty("weapons").GetProperty("presetName").GetString());
        var game = live.GetProperty("game");
        Assert.Equal("in_game", game.GetProperty("state").GetString());
        Assert.Equal("Local-001", game.GetProperty("shard").GetString());
        Assert.Equal(62.5, game.GetProperty("fps").GetDouble());
        foreach (var field in new[] { "mainMs", "renderMs", "frameMs", "ut" })
            Assert.Equal(JsonValueKind.Null, game.GetProperty(field).ValueKind);
    }
}
