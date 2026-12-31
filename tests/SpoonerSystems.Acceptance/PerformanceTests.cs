using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class PerformanceTests : DashboardTest
{
    protected override void SeedData()
    {
        var root = Directory.GetParent(Data)!.FullName;
        object Process(int id, int parent, int mb, string name = "child.exe", string path = "") =>
            new { Id = id, Parent = parent, Name = name, Path = path, Mb = mb };
        var processes = new[]
        {
            Process(3, 2, 20), Process(2, 1, 10), Process(1, 0, 100),
            Process(4, 0, 50, "SpoonerSystems.exe", Path.Combine(root, "SpoonerSystems.exe")),
            Process(5, 4, 30), Process(6, 0, 900, "SpoonerSystems.exe", @"X:\unrelated\SpoonerSystems.exe"),
            Process(7, 6, 800)
        };
        WriteMemory(false, 14999, 64000, ["a 500 1000", "b 500 1000"], processes);

        var rows = new List<object>();
        void Row(double offset, string line) => rows.Add(new { Offset = offset, Line = line });
        Row(-4, "preamble");
        Row(-4, "Application,Other,MsBetweenPresents");
        Row(-4, "StarCitizen.exe,0,500");
        Row(-1, "other.exe,0,400");
        Row(-1, "StarCitizen.exe,0,bad");
        Row(-1, "StarCitizen.exe");
        for (int i = 0; i < 98; i++) Row(-1, "STARCITIZEN.exe,0,10");
        Row(-1, "StarCitizen.exe,0,80");
        Row(0, "StarCitizen.exe,0,40");
        File.WriteAllText(Path.Combine(Data, "frames.json"), JsonSerializer.Serialize(rows));
    }

    private void WriteMemory(bool running, int free, int limit, string[] paging, object[] processes) =>
        File.WriteAllText(Path.Combine(Data, "memory.json"), JsonSerializer.Serialize(new
        {
            PhysMb = 32000, PhysFreeMb = 1200, LimitMb = limit, FreeMb = free,
            Running = running, Processes = processes, PagingFiles = paging
        }));

    [Fact]
    public async Task Frame_window_filters_rows_and_reports_second_slowest_of_100_then_expires()
    {
        var state = await WaitForState(s => s.GetProperty("perf").ValueKind == JsonValueKind.Object);
        var perf = state.GetProperty("perf");
        Assert.Equal(90.9, perf.GetProperty("fps").GetDouble());
        Assert.Equal(11, perf.GetProperty("ms").GetDouble());
        Assert.Equal(25, perf.GetProperty("low").GetDouble());
        await WaitForState(s => s.GetProperty("perf").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Private_memory_counts_both_process_trees_and_excludes_other_installations()
    {
        var memory = (await Get("state")).GetProperty("memory");
        Assert.Equal(210, memory.GetProperty("ourMb").GetInt32());
        Assert.Equal(32000, memory.GetProperty("physMb").GetInt32());
        Assert.Equal(1200, memory.GetProperty("physFreeMb").GetInt32());
        Assert.Equal(64000, memory.GetProperty("limitMb").GetInt32());
        Assert.Equal(14999, memory.GetProperty("freeMb").GetInt32());
        Assert.True(memory.GetProperty("low").GetBoolean());
    }

    [Theory]
    [InlineData(true, "?:\\pagefile.sys", 2999, 64000, "auto", true)]
    [InlineData(true, "a 0 0", 3000, 64000, "auto", false)]
    [InlineData(false, "a 0 0", 5999, 64000, "auto", true)]
    [InlineData(true, "a 100 200", 5899, 64000, "fixed", true)]
    [InlineData(true, "a 100 200", 5900, 64000, "fixed", false)]
    [InlineData(false, "a 100 200", 15900, 64000, "fixed", false)]
    [InlineData(false, "a 100 200", 0, 0, "fixed", false)]
    public async Task Warning_accounts_for_game_and_pagefile_growth(bool running, string entry,
        int free, int limit, string mode, bool low)
    {
        WriteMemory(running, free, limit, [entry], []);
        await RestartAsync();
        var memory = (await Get("state")).GetProperty("memory");
        Assert.Equal(running, memory.GetProperty("running").GetBoolean());
        Assert.Equal(mode, memory.GetProperty("pagefile").GetString());
        Assert.Equal(low, memory.GetProperty("low").GetBoolean());
    }
}

public sealed class PerformanceTelemetryTests : DashboardTest
{
    protected override bool ReplayTelemetry => true;

    [Fact]
    public async Task Native_game_fps_is_available_without_presentmon()
    {
        var state = await WaitForState(s => s.GetProperty("telemetry").GetProperty("frames").GetInt64() >= 2);
        Assert.Equal(62.5, state.GetProperty("live").GetProperty("game").GetProperty("fps").GetDouble());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("perf").ValueKind);
    }
}
