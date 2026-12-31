using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace SpoonerSystems.Server;

internal sealed class PerformanceMonitor(ServerOptions options, GameFiles files, ILogger<PerformanceMonitor> logger)
    : BackgroundService
{
    private readonly Lock gate = new();
    private readonly MemoryMonitor memory = new(options, files);
    private CancellationTokenSource? active;
    private double gameUntil;
    private FrameStats? latest;
    public event Action? Published;

    public object? Memory() => memory.Read();

    public object? Perf()
    {
        lock (gate)
        {
            var now = Files.Now;
            return now >= gameUntil && latest is { } sample && now - sample.Time < 3
                ? new { sample.Fps, sample.Ms, sample.Low } : null;
        }
    }

    public void GameFps(double? fps)
    {
        lock (gate)
        {
            gameUntil = fps > 0 ? Files.Now + 3 : 0;
            if (gameUntil == 0) return;
            latest = null;
            active?.Cancel();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (options.Test)
        {
            var fixture = Path.Combine(options.Data, "frames.json");
            if (File.Exists(fixture))
            {
                var window = new FrameWindow();
                var now = Files.Now;
                foreach (var row in JsonSerializer.Deserialize<FrameRow[]>(File.ReadAllText(fixture))!)
                    Publish(window.Read(row.Line, now + row.Offset));
            }
            return;
        }
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(options.Bundled, "tools", "presentmon", "PresentMon.exe");
        if (!File.Exists(path)) return;
        double? upSince = null;
        while (!token.IsCancellationRequested)
        {
            var delay = 3;
            try
            {
                if (!files.GameRunning()) upSince = null;
                else if (Files.Now - (upSince ??= Files.Now) >= 15)
                    await Measure(path, token);
            }
            catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException)
            {
                logger.LogWarning(e, "PresentMon unavailable. Retrying in 30 seconds.");
                delay = 30;
            }
            await Task.Delay(TimeSpan.FromSeconds(delay), token);
        }
    }

    private sealed record FrameRow(double Offset, string Line);

    private void Publish(FrameStats? sample)
    {
        if (sample == null) return;
        lock (gate)
        {
            if (Files.Now < gameUntil || active?.IsCancellationRequested == true) return;
            latest = sample;
        }
        Published?.Invoke();
    }

    private async Task Measure(string path, CancellationToken token)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var process = new Process
        {
            StartInfo = new(path, "--process_name StarCitizen.exe --output_stdout --no_console_stats " +
                "--session_name SpoonerSystemsFps --stop_existing_session --terminate_on_proc_exit")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, RedirectStandardInput = true
            }
        };
        lock (gate)
        {
            if (Files.Now < gameUntil) return;
            active = session;
        }
        try
        {
            session.Token.ThrowIfCancellationRequested();
            process.Start();
            process.StandardInput.Close();
            process.BeginErrorReadLine();
            var window = new FrameWindow();
            while (await process.StandardOutput.ReadLineAsync(session.Token) is { } line)
                Publish(window.Read(line, Files.Now));
            await process.WaitForExitAsync(session.Token);
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
        finally
        {
            lock (gate)
            {
                active = null;
                latest = null;
            }
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { } // Failed to start or already exited.
        }
    }
}

internal sealed record FrameStats(double Time, double? Fps, double Ms, double? Low);

internal sealed class FrameWindow
{
    private readonly Queue<(double Time, double Ms)> frames = new();
    private int column = -1;
    private double published = double.NegativeInfinity;

    public FrameStats? Read(string line, double now)
    {
        var fields = line.Split(',');
        if (column < 0)
        {
            column = Array.IndexOf(fields, "MsBetweenPresents");
            return null;
        }
        if (fields.Length <= column || !fields[0].StartsWith("starcitizen", StringComparison.OrdinalIgnoreCase) ||
            !double.TryParse(fields[column], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) ||
            !double.IsFinite(ms) || ms < 0) return null;
        frames.Enqueue((now, ms));
        while (now - frames.Peek().Time > 2) frames.Dequeue();
        if (frames.Count <= 5 || now - published < .5) return null;
        published = now;
        var times = frames.Select(f => f.Ms).ToArray();
        var span = times.Sum();
        Array.Sort(times);
        // Python indexes the descending frame times at floor(count / 100).
        var low = times[times.Length - 1 - times.Length / 100];
        return new(now, span == 0 ? null : Math.Round(1000 * times.Length / span, 1),
            Math.Round(span / times.Length, 2), low == 0 ? null : Math.Round(1000 / low, 1));
    }
}
