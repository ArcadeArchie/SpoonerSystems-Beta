using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace SpoonerSystems.Desktop;

public sealed class InstrumentTitle : Grid
{
    public string Instrument { get; set; } = "";

    protected override void OnInitialized()
    {
        base.OnInitialized();
        ColumnDefinitions = new("Auto,*");
        ColumnSpacing = 8;
        VerticalAlignment = VerticalAlignment.Center;
        var icon = new Path { Classes = { "icon" }, Data = Geometry.Parse(Icon(Instrument)) };
        if (Instrument is "data" or "drive" or "perf" or "self" or "ifcs") icon.Height = 12;
        Children.Add(icon);
        var title = new TextBlock
        {
            Text = Appearance.Translate(DashboardLayout.Names[Instrument]).ToUpperInvariant(),
            Classes = { "label", "title" }, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(title, 1);
        Children.Add(title);
    }

    // Stroke paths adapted from app/js/icons.js, including circles as pairs of arcs.
    private static string Icon(string id) => id switch
    {
        "data" or "drive" or "perf" => "M4 17a8 8 0 1 1 16 0 M12 17l4-6 M10.8 17a1.2 1.2 0 1 0 2.4 0a1.2 1.2 0 1 0-2.4 0",
        "heading" => "M3 12a9 9 0 1 0 18 0a9 9 0 1 0-18 0 M12 6l3 8-3-2-3 2z",
        "systems" or "shields" => "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7z M8.5 12l2.5 2.5 4.5-5",
        "flight" => "M3 12a9 9 0 1 0 18 0a9 9 0 1 0-18 0 M15.5 9a4 4 0 1 0 .5 5h-3",
        "landing" => "M12 3v8 M8 7l4 4 4-4 M8 17a4 4 0 1 0 8 0a4 4 0 1 0-8 0",
        "quantum" => "M2 12a10 4 0 1 0 20 0a10 4 0 1 0-20 0 M7 3.34a10 4 60 1 0 10 17.32a10 4 60 1 0-10-17.32 M17 3.34a10 4 -60 1 0-10 17.32a10 4 -60 1 0 10-17.32",
        "power" => "M13 2L5 13h6l-1 9 8-11h-6z",
        "weapons" => "M6 21V9l1.5-5L9 9v12M11 21V9l1.5-5L14 9v12M16 21V9l1.5-5L19 9v12",
        "threat" => "M12 3l10 18H2z M12 10v5M12 18v.5",
        "vitals" => "M12 20s-7-4.4-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 10c0 5.6-7 10-7 10z",
        "environment" => "M3 9h11a3 3 0 1 0-3-3M3 14h15a3 3 0 1 1-3 3M3 19h7",
        "personal" or "kit" or "pilot3d" => "M9.4 5a2.6 2.6 0 1 0 5.2 0a2.6 2.6 0 1 0-5.2 0 M8 21v-6l-2-1 1-5h10l1 5-2 1v6",
        "hull3d" => "M12 2L22 20L12 16L2 20Z M12 2V16",
        "self" or "ifcs" => "M2 14l9-2 3-6 2 6 6 2-6 2-2 4-3-4z",
        "keys" or "controls" or "config" => "M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 17.5h7M17.5 14v7",
        _ => "M5 4h14v17H5z M9 4V3h6v1M8.5 10h7M8.5 14h7M8.5 18h4"
    };
}

// Draw separators over the native progress bar so the exact value remains accessible.
public sealed class MeterTicks : Control
{
    public override void Render(DrawingContext context)
    {
        int segments = Math.Max(1, (int)(Bounds.Width / 13));
        for (int i = 1; i < segments; i++)
        {
            double x = Math.Round(Bounds.Width * i / segments);
            context.FillRectangle(DashboardTheme.Panel, new Rect(x - 1, 0, 2, Bounds.Height));
        }
    }
}
