using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SpoonerSystems.Desktop;

internal sealed class HistoryGraph(IBrush brush) : Control
{
    internal const int Limit = 600;
    private readonly Queue<double?> values = new();
    public void Add(double? sample)
    {
        if (values.Count >= Limit) values.Dequeue();
        values.Enqueue(sample);
        InvalidateVisual();
    }
    public void Clear() { values.Clear(); InvalidateVisual(); }
    public override void Render(DrawingContext dc)
    {
        var line = new Pen(brush, 2);
        var guide = new Pen(DashboardTheme.Line, 1);
        var top = Math.Max(1, values.Max() ?? 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = Bounds.Height * i / 4;
            dc.DrawLine(guide, new(0, y), new(Bounds.Width, y));
        }
        Point? previous = null;
        int n = Limit - values.Count;
        foreach (var sample in values)
        {
            var x = n++ * Bounds.Width / (Limit - 1);
            if (sample == null) { previous = null; continue; }
            var p = new Point(x, Bounds.Height * (1 - Math.Clamp(sample.Value / top, 0, 1)));
            if (previous != null) dc.DrawLine(line, previous.Value, p);
            previous = p;
        }
    }
}

internal sealed partial class DesktopSettings
{
    private readonly TextBlock session = Label(Appearance.Translate("Waiting for telemetry")), network = Label(""), memory = Label(""), timing = Label("");
    private readonly HistoryGraph[] graphs = [new(DashboardTheme.Cyan), new(DashboardTheme.Green), new(DashboardTheme.Amber), new(DashboardTheme.Red)];
    private readonly TextBlock[] titles = [Label(Appearance.Translate("Game FPS")), Label(Appearance.Translate("Server FPS")), Label(Appearance.Translate("Latency")), Label(Appearance.Translate("Packet loss"))];
    private double nextSample;
    private readonly TextBlock sessionStats = Label("");
    private SessionHistory history = new();
    private string? shard;

    private Control PerformancePanel()
    {
        var grid = new Grid { RowDefinitions = new("Auto,Auto"), ColumnDefinitions = new("*,*"), ColumnSpacing = 8, RowSpacing = 8 };
        for (var i = 0; i < graphs.Length; i++)
        {
            graphs[i].Height = 82;
            var panel = new Border { Classes = { "panel" }, Child = Stack(titles[i], graphs[i]) };
            Grid.SetRow(panel, i / 2);
            Grid.SetColumn(panel, i % 2);
            grid.Children.Add(panel);
        }
        return Stack(Card("Session", session, sessionStats, Label(Appearance.Translate("Last ten minutes · one per second · each graph scales independently"))),
            grid, Card("Network and frame times", network, timing, memory, Command("Clear history", ClearGraphs)));
    }

    private void ClearGraphs() { foreach (var graph in graphs) graph.Clear(); history = new(); sessionStats.Text = ""; }

    private void PerformanceTick(Snapshot snapshot, double now)
    {
        if (now < nextSample) return;
        nextSample = now + .92;
        var game = snapshot.Live?.Game;
        if (game?.Shard != null && shard != game.Shard) { ClearGraphs(); shard = game.Shard; }
        static string N(double? x, string unit = "") => x == null ? "—" : $"{x:0.##}{unit}";
        double?[] values = [game?.Fps ?? snapshot.Perf?.Fps, game?.ServerFps, game?.Ping, game?.Loss];
        string[] labels = [Appearance.Translate("Game") + " FPS", Appearance.Translate("Server") + " FPS",
            Appearance.Translate("Latency") + " (ms)", Appearance.Translate("Packet loss") + " (%)"];
        for (int i = 0; i < values.Length; i++)
        {
            graphs[i].Add(values[i]);
            titles[i].Text = labels[i] + "    " + N(values[i]);
        }
        session.Text = $"{game?.Shard ?? Appearance.Translate("No shard")}   ·   {snapshot.Telemetry?.Addr ?? Appearance.Translate("Disconnected")}   ·   {snapshot.Telemetry?.Frames ?? 0:N0} {Appearance.Translate("frames")}";
        if (game?.Shard != null)
        {
            history.Sample(game.ServerFps, now);
            sessionStats.Text = $"{Appearance.Translate("On shard")} {TimeSpan.FromSeconds(now - history.Start):g}   ·   {Appearance.Translate("Average")} {N(history.Average)} FPS   ·   {Appearance.Translate("Lowest")} {N(history.Minimum)} FPS   ·   < 10 FPS {history.Slow:0}s";
        }
        network.Text = $"{Appearance.Translate("Receive")} {N(game?.NetIn / 1000, " kb/s")}    {Appearance.Translate("Send")} {N(game?.NetOut / 1000, " kb/s")}    {Appearance.Translate("Hitches")} {N(game?.Hitches)}    {Appearance.Translate("Server")} {N(game?.SMin)} – {N(game?.SMax, " ms")}";
        timing.Text = $"{Appearance.Translate("Frame")} {N(game?.FrameMs, " ms")}    {Appearance.Translate("Main")} {N(game?.MainMs, " ms")}    {Appearance.Translate("Render")} {N(game?.RenderMs, " ms")}    GPU {N(game?.GpuMs, " ms")}    1% {Appearance.Translate("low")} {N(snapshot.Perf?.Low, " FPS")}";
        var m = snapshot.Memory;
        memory.Text = $"{Appearance.Translate("App")} {N(m?.OurMb, " MB")}    {Appearance.Translate("Free RAM")} {N(m?.PhysFreeMb, " MB")}    {Appearance.Translate("Commit available")} {N(m?.FreeMb, " MB")}";
        memory.Foreground = m?.Low == true ? DashboardTheme.Red : DashboardTheme.Secondary;
    }
}

internal sealed class SessionHistory
{
    internal double Start { get; private set; }
    internal double? Minimum { get; private set; }
    internal double? Average => count == 0 ? null : total / count;
    internal double Slow { get; private set; }
    private double? previous, last;
    private double total;
    private int count;

    internal void Sample(double? fps, double now)
    {
        if (last == null) Start = now;
        if (previous < 10 && last is double before && now - before is > 0 and <= 2) Slow += now - before;
        last = now;
        previous = fps;
        if (fps is not >= 0) return;
        total += fps.Value;
        count++;
        Minimum = Math.Min(Minimum ?? fps.Value, fps.Value);
    }
}
