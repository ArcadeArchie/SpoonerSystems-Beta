namespace SpoonerSystems.Acceptance;

public sealed class GameLogTests : DashboardTest
{
    protected override bool ReplayLog => true;

    [Fact]
    public async Task Dashboard_tracks_the_player_and_applies_appended_log_lines_only_when_complete()
    {
        var path = Path.Combine(Live, "Game.log");
        File.WriteAllText(path, """
            Handle[TestPilot]
            New Shard Id: eu_test_123_456
            Added notification "Entered Hurston Jurisdiction: "
            Added notification "Entering Armistice Zone"
            Added notification "Minor Injury Detected - Left Arm - Tier 2"
            Added notification "Leaving Armistice Zone
            """);

        var first = await WaitForState(s => s.GetProperty("injuries").TryGetProperty("armL", out _));
        Assert.Equal("TestPilot", first.GetProperty("handle").GetString());
        Assert.Equal("eu_test_123_456", first.GetProperty("shard").GetString());
        Assert.Equal("Hurston", first.GetProperty("place").GetProperty("jurisdiction").GetString());
        Assert.True(first.GetProperty("place").GetProperty("armistice").GetBoolean());
        AssertJson("""{"armL":2}""", first.GetProperty("injuries"));

        File.AppendAllText(path, "\"\r\nNew Shard Id: eu_test_321_654\r\n");
        var next = await WaitForState(s => s.GetProperty("shard").GetString() == "eu_test_321_654");
        Assert.False(next.GetProperty("place").GetProperty("armistice").GetBoolean());
        Assert.Equal("TestPilot", next.GetProperty("handle").GetString());
        AssertJson("""{"armL":2}""", next.GetProperty("injuries"));
    }
}
