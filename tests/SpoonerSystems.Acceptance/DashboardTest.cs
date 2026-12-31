using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;

// Each class runs a separate server and some also run a game or relay process.
// Bound startup contention so the live flight tests can observe short-lived frames.
[assembly: CollectionBehavior(MaxParallelThreads = 6)]

namespace SpoonerSystems.Acceptance;

public abstract class DashboardTest : IAsyncLifetime
{
    protected static readonly string Repository = FindDistribution();
    protected static string? LegacyRoot => Environment.GetEnvironmentVariable("SPOONER_LEGACY_ROOT");
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("SpoonerTest-");
    private LoopbackFixture? game;
    private LoopbackFixture? maintenance;
    protected virtual bool Maintenance => false;
    protected string FixtureUrl => maintenance!.Url;
    protected virtual Task PrepareFixtureAsync() => Task.CompletedTask;
    private TestProcess? host;

    protected string Data => Path.Combine(workspace.FullName, "data");
    protected string Live => Path.Combine(workspace.FullName, "game", "LIVE");
    protected virtual bool ReplayTelemetry => false;
    protected virtual bool ReplayLog => false;
    protected virtual int SocialPort => 0;
    protected virtual void SeedData() { }
    protected HttpClient Client { get; private set; } = null!;

    private static string FindDistribution()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "server", "telemetry_schema.bin")))
                return dir.FullName;
        throw new DirectoryNotFoundException("Run the tests inside the Spooner Systems distribution.");
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Path.Combine(Live, "Bin64"));
        File.WriteAllBytes(Path.Combine(Live, "Bin64", "StarCitizen.exe"), []);
        SeedData();
        await PrepareFixtureAsync();
        if (Maintenance)
            maintenance = await LoopbackFixture.RelayAsync(workspace.FullName);
        if (ReplayTelemetry)
            game = await LoopbackFixture.GameAsync(workspace.FullName);
        await StartHostAsync();
    }

    private ProcessStartInfo ServerCommand()
    {
        if (LegacyRoot is not { Length: > 0 } root)
        {
            var configuration = typeof(DashboardTest).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
            var adapter = Environment.GetEnvironmentVariable("SPOONER_ACCEPTANCE_HOST");
            var exe = string.IsNullOrWhiteSpace(adapter)
                ? Path.Combine(Repository,"src","SpoonerSystems.Server","bin",configuration,"net10.0",OperatingSystem.IsWindows() ? "SpoonerSystems.Server.exe" : "SpoonerSystems.Server")
                : Path.GetFullPath(adapter);
            return new ProcessStartInfo(exe) { WorkingDirectory = workspace.FullName };
        }
        var info = new ProcessStartInfo(Path.Combine(root, "runtime", "python", "python.exe"));
        info.ArgumentList.Add("-I");
        info.ArgumentList.Add("-B");
        info.ArgumentList.Add(Path.Combine(root, "tests", "SpoonerSystems.Acceptance", "legacy_host.py"));
        info.ArgumentList.Add(Path.Combine(root, "server", "dash_server.pyc"));
        info.WorkingDirectory = workspace.FullName;
        return info;
    }

    private async Task StartHostAsync()
    {
        var info = ServerCommand();
        info.Environment["SC_GAME_ROOT"] = Path.GetDirectoryName(Live)!;
        info.Environment["SPOONER_TEST_ROOT"] = workspace.FullName;
        if (maintenance != null)
        {
            info.Environment["SPOONER_RELAY"] = FixtureUrl;
            info.Environment["SPOONER_UPDATE_API"] = FixtureUrl;
            info.Environment["SPOONER_UPDATE_PEEK"] = FixtureUrl + "/VERSION";
            info.Environment["SPOONER_BETA_FROM"] = FixtureUrl + "/";
        }
        info.Environment["SPOONER_TEST_LOG"] = ReplayLog ? "1" : "0";
        info.Environment["SPOONER_TEST_SOCIAL_PORT"] = SocialPort.ToString();
        info.Environment.Remove("SPOONER_TEST_TELEMETRY_PORT");
        if (game != null)
            info.Environment["SPOONER_TEST_TELEMETRY_PORT"] = game.Port.ToString();

        host = await TestProcess.StartAsync(info);
        Client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{host.Port}/api/"),
            Timeout = TimeSpan.FromSeconds(5)
        };
    }

    protected async Task RestartAsync()
    {
        Client.Dispose();
        await host!.DisposeAsync();
        host = null;
        await StartHostAsync();
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        try
        {
            if (host != null) await host.DisposeAsync();
        }
        finally
        {
            if (game != null) await game.DisposeAsync();
            if (maintenance != null) await maintenance.DisposeAsync();
            workspace.Delete(recursive: true);
        }
    }

    protected Task<JsonElement> Get(string path, HttpStatusCode expected = HttpStatusCode.OK)
        => Send(new HttpRequestMessage(HttpMethod.Get, path), expected);

    protected async Task<JsonElement> WaitForState(Func<JsonElement, bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            var state = await Get("state");
            if (ready(state)) return state;
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(10), $"Timed out waiting for state. Last snapshot: {state}");
            await Task.Delay(50);
        }
    }

    protected Task<JsonElement> Post(string path, string json, HttpStatusCode expected = HttpStatusCode.OK)
        => Send(JsonRequest(HttpMethod.Post, path, json), expected);

    protected static HttpRequestMessage JsonRequest(HttpMethod method, string path, string json)
        => new(method, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected async Task<JsonElement> Send(HttpRequestMessage request, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using (request)
        using (var response = await Client.SendAsync(request))
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == expected,
                $"{request.Method} {request.RequestUri} expected {expected}, got {response.StatusCode}: {text}");
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            return JsonSerializer.Deserialize<JsonElement>(text);
        }
    }

    protected static void AssertJson(string expected, JsonElement actual)
        => Assert.True(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(expected), actual),
            $"Expected {expected}, got {actual.GetRawText()}");
}

internal sealed class TestProcess(Process process, int port, Task<string> errors) : IAsyncDisposable
{
    public int Port => port;

    public static async Task<TestProcess> StartAsync(ProcessStartInfo info)
    {
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        var child = Process.Start(info)!;
        var stderr = child.StandardError.ReadToEndAsync();
        try
        {
            var line = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (line == null || !line.StartsWith("READY ") || !ushort.TryParse(line[6..], out var port) || port == 0)
                throw new InvalidOperationException($"Expected READY <port>, got '{line}'.");
            _ = child.StandardOutput.ReadToEndAsync();
            return new TestProcess(child, port, stderr);
        }
        catch (Exception ex)
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            child.Dispose();
            throw new InvalidOperationException($"Failed to launch {info.FileName}: {await stderr}", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        using (process)
        {
            process.StandardInput.Close();
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }
            Assert.True(process.ExitCode == 0, $"Test server exited with {process.ExitCode}: {await errors}");
        }
    }
}
