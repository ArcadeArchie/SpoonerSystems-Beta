using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace SpoonerSystems.Server;

internal sealed class Updates(ServerOptions options, MaintenanceHttp http, Saves saves, ILogger<Updates> logger) : BackgroundService
{
    private sealed record Info(string? Current)
    {
        public string Status { get; init; } = "idle";
        public string? Latest { get; init; }
        public string Notes { get; init; } = "";
        public string? Error { get; init; }
        public double Checked { get; init; }
        public bool Refused { get; init; }
        public long Got { get; init; }
        public long Mb => (long)Math.Round(Got / 1_000_000d);
        public long? Size { get; init; }
        public bool Paused { get; init; }
        public bool Held { get; init; }
        public int Again { get; init; }
        public bool Auto { get; init; }
        public bool Back { get; init; }
        public bool HasMap { get; init; }
        public bool Beta => IsBeta(Current);
        public bool Newer => Current != null && Latest != null &&
            (IsBeta(Latest) ? Status is "downloading" or "unpacking" or "ready" : !Beta || HasMap || Back) &&
            (Back || Later(Latest, Current));
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool RefusedAsk { get; init; }
    }

    private readonly Lock gate = new();
    private readonly Channel<(Uri Url, string Version)> work = Channel.CreateUnbounded<(Uri, string)>();
    private Info info = new(options.Release);
    private Uri? url;
    private static readonly string[] Writes = ["POST", "PUT"];
    private static string Env(string key, string fallback) => Environment.GetEnvironmentVariable(key) ?? fallback;
    private static bool IsBeta(string? version) => version?.Split('.').Length == 4;
    private static bool Later(string? a, string? b) =>
        Version.TryParse(a, out var latest) && Version.TryParse(b, out var current) && latest > current;
    private Info State { get { lock (gate) return info; } }

    internal void Map(RouteGroupBuilder api)
    {
        api.MapGet("/update", () => State);
        api.MapMethods("/update/check", Writes, (CancellationToken token) => Check(false, token));
        api.MapMethods("/update/stable", Writes, (CancellationToken token) => Check(true, token));
        api.MapMethods("/update/install", Writes, () => { lock (gate) return Install(false); });
        api.MapMethods("/update/pause", Writes, (HttpRequest request) =>
        {
            lock (gate)
            {
                if (info.Status == "downloading") info = info with { Paused = request.Query["on"] != "0" };
                return info;
            }
        });
        api.Write("/update/beta", Beta, 16384);
        api.MapMethods("/update/beta-guest", Writes, async (HttpRequest request, CancellationToken token) =>
        {
            try { return await http.Relay(request.Query["get"] == "1" ? "/beta/get" : "/beta/me", new { }, token); }
            catch (Exception ex) when (!token.IsCancellationRequested) { return new JsonObject { ["error"] = ex.Message }; }
        });
    }

    private IResult Beta(JsonObject data)
    {
        var version = data["latest"].Text();
        var prefix = Env("SPOONER_BETA_FROM", "https://codeload.github.com/").TrimEnd('/') + "/";
        lock (gate)
        {
            if (version == null || !Regex.IsMatch(version, @"\A[0-9]+(\.[0-9]+){3}\z") || !Version.TryParse(version, out _) ||
                !Uri.TryCreate(data["url"].Text(), UriKind.Absolute, out var address) || !http.Allowed(address) ||
                !address.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal))
                return Results.Ok(info with { RefusedAsk = true });
            if (info.Status != "idle" || !Later(version, info.Current)) return Results.Ok(info);
            var notes = data["notes"].Text() ?? "";
            url = address;
            info = new(info.Current) { Latest = version, Notes = notes[..Math.Min(notes.Length, 1500)],
                Size = data["size"].Number() is > 0 and < 100_000_000_000 and var size ? size : null, Checked = Files.Now };
            return Results.Ok(Install(data["auto"]?.GetValueKind() == System.Text.Json.JsonValueKind.True, requestedBeta: true));
        }
    }

    private Info Install(bool auto, bool requestedBeta = false)
    {
        if (info.Status != "idle" || url == null || !(requestedBeta || info.Newer)) return info;
        info = info with { Status = "downloading", Auto = auto, Got = 0, Again = 0, Error = null,
            Paused = false, Held = false, Refused = false };
        work.Writer.TryWrite((url, info.Latest!));
        return info;
    }

    private async Task<Info> Check(bool back, CancellationToken token)
    {
        Info start;
        lock (gate)
        {
            if (info.Current == null || info.Status != "idle" || back && !info.Beta) return info;
            start = new(info.Current);
            info = start with { Status = "checking" };
            url = null;
        }
        var repo = Env("SPOONER_UPDATE_REPO", "citizenspooner/SpoonerSystems-Beta");
        var api = Env("SPOONER_UPDATE_API", "https://api.github.com").TrimEnd('/');
        try
        {
            using var response = await http.Get(new Uri($"{api}/repos/{repo}/releases/latest"), false, token);
            var release = JsonNode.Parse(await response.Content.ReadAsByteArrayAsync(token)) as JsonObject;
            var latest = release?["tag_name"].Text()?.TrimStart('v', 'V');
            if (!Version.TryParse(latest, out _) || !Uri.TryCreate(release?["zipball_url"].Text(), UriKind.Absolute, out var link) ||
                !http.Allowed(link)) throw new InvalidDataException("Invalid release metadata");
            var body = release?["body"].Text() ?? "";
            var bytes = Regex.Match(body, @"<!--\s*size:\s*(\d{6,12})\s*-->").Groups[1].Value;
            var notes = Regex.Replace(body, "<!--.*?-->", "", RegexOptions.Singleline, TimeSpan.FromSeconds(1)).Trim();
            lock (gate)
            {
                url = link;
                info = start with { Latest = latest, Notes = notes, Checked = Files.Now, Back = back && !IsBeta(latest),
                    HasMap = Regex.IsMatch(body, @"<!--\s*map\s*-->"), Size = long.TryParse(bytes, out var size) ? size : null };
                return info.Back ? Install(false) : info;
            }
        }
        catch (Exception ex)
        {
            var result = start with { Error = ex.Message, Checked = Files.Now };
            if (!token.IsCancellationRequested)
            {
                try
                {
                    var peek = Env("SPOONER_UPDATE_PEEK", $"https://raw.githubusercontent.com/{repo}/main/VERSION");
                    using var response = await http.Get(new Uri(peek), false, token);
                    var version = (await response.Content.ReadAsStringAsync(token)).Trim().TrimStart('v');
                    if (Version.TryParse(version, out _))
                    {
                        lock (gate) url = new Uri($"https://codeload.github.com/{repo}/zip/refs/heads/main");
                        result = start with { Latest = version, Checked = Files.Now };
                    }
                }
                catch (Exception) { /* Return the original check failure. */ }
            }
            lock (gate) return info = result;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var scheduled = !options.Test && Env("SPOONER_AUTO_UPDATE", "0") == "1"
            ? Scheduled(stoppingToken) : Task.CompletedTask;
        try
        {
            await foreach (var job in work.Reader.ReadAllAsync(stoppingToken))
                await Fetch(job.Url, job.Version, stoppingToken);
        }
        finally { await scheduled; }
    }

    private async Task Scheduled(CancellationToken token)
    {
        await Task.Delay(TimeSpan.FromSeconds(8), token);
        while (!token.IsCancellationRequested)
        {
            var result = await Check(false, token);
            if (result.Newer && saves.Read("config")?["autoUpdate"]?.GetValueKind() != System.Text.Json.JsonValueKind.False)
                lock (gate) { if (info == result) Install(true); }
            await Task.Delay(TimeSpan.FromHours(2), token);
        }
    }

    private async Task Fetch(Uri address, string version, CancellationToken token)
    {
        var path = Path.Combine(options.Data, $"release-{Guid.NewGuid():N}.zip");
        int[] delays = [3, 10, 30];
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try { await Download(address, path, token); break; }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or HttpIOException &&
                    attempt < delays.Length && !token.IsCancellationRequested)
                {
                    lock (gate) info = info with { Again = attempt + 1, Got = 0 };
                    await Task.Delay(TimeSpan.FromSeconds(delays[attempt]), token);
                }
            }
            lock (gate) info = info with { Status = "unpacking", Held = false, Paused = false };
            await ReleasePackage.Install(options.Root, path, version, token);
            lock (gate) info = info with { Status = "ready" };
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            lock (gate) info = info with { Status = "idle", Error = ex.Message,
                Refused = ex is InvalidDataException, Held = false, Paused = false };
        }
        finally
        {
            try { File.Delete(path); }
            catch (IOException ex) { logger.LogWarning(ex, "Unable to remove release archive"); }
        }
    }

    private async Task Download(Uri address, string path, CancellationToken token)
    {
        const long max = 3_000_000_000;
        using var response = await http.Get(address, true, token);
        var length = response.Content.Headers.ContentLength;
        if (length > max) throw new InvalidDataException("Release archive too large");
        lock (gate) info = info with { Size = length ?? info.Size };
        using var source = await response.Content.ReadAsStreamAsync(token);
        using var output = File.Create(path);
        var timer = Stopwatch.StartNew();
        var buffer = new byte[128 * 1024];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        long bytes = 0;
        double rate = 0;
        while (true)
        {
            while (State.Paused)
            {
                lock (gate) info = info with { Held = true };
                await Task.Delay(150, token);
            }
            if (State.Held) lock (gate) info = info with { Held = false };
            if (bytes == 0 || timer.Elapsed.TotalSeconds >= 1)
            {
                double.TryParse(saves.Read("config")?["downloadMbps"]?.ToString(), CultureInfo.InvariantCulture, out var mbps);
                rate = mbps is > 0 and < 100000 ? Math.Max(.5, mbps) * 125000 : 0;
                timer.Restart();
                bytes = 0;
            }
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var chunk = rate == 0 ? buffer.Length : (int)Math.Clamp(rate / 4, 8192, buffer.Length);
            int n = await source.ReadAsync(buffer.AsMemory(0, chunk), timeout.Token);
            timeout.CancelAfter(Timeout.Infinite);
            if (n == 0) break;
            if (output.Position + n > max) throw new InvalidDataException("Release archive too large");
            await output.WriteAsync(buffer.AsMemory(0, n), token);
            lock (gate) info = info with { Got = output.Position };
            bytes += n;
            if (rate > 0 && bytes / rate > timer.Elapsed.TotalSeconds)
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, bytes / rate - timer.Elapsed.TotalSeconds)), token);
        }
        if (length != null && length != output.Position) throw new HttpRequestException("Incomplete download");
    }
}
