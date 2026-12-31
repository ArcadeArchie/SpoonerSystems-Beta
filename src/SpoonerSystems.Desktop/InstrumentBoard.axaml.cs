using Avalonia.Controls;
using Avalonia.Media;

namespace SpoonerSystems.Desktop;

public sealed partial class InstrumentBoard : Grid
{
    internal Dictionary<string, Border> Panels { get; }
    internal MainWindow? Owner { get; set; }

    internal void RefreshInstruments()
    {
        if (Owner == null || DataContext is not Readings data) return;
        foreach (var panel in Panels.Values)
            if (panel.IsVisible && panel.Child is DashboardPanel card) card.Update(data, Owner);
    }

    internal void EnableCommands()
    {
        if (Owner == null) return;
        foreach (var panel in Panels.Values)
            if (panel.IsVisible && panel.Child is DashboardPanel card) card.EnableCommands(Owner);
    }
    private readonly IBrush? compassBackground;

    public InstrumentBoard()
    {
        InitializeComponent();
        compassBackground = Direction.Background;
        Panels = new()
        {
            ["data"] = Instruments, ["heading"] = Direction, ["systems"] = ResourcesPanel,
            ["nav"] = Navigation, ["perf"] = Performance, ["keys"] = QuickPanel,
            ["contract"] = ContractPanel
        };
        foreach (var id in DashboardLayout.Names.Keys.Except(Panels.Keys).ToArray())
        {
            var panel = new Border
            {
                Classes = { "panel" },
                IsVisible = false, Child = new DashboardPanel(id, this)
            };
            Panels.Add(id, panel);
            Children.Add(panel);
        }
        DataContextChanged += (_, _) => RefreshInstruments();
    }

    internal void Tint(string id, string accent)
    {
        var panel = Panels[id];
        if (accent == "Default")
        {
            panel.ClearValue(Border.BorderBrushProperty);
            if (panel == Direction) panel.Background = compassBackground;
            else panel.ClearValue(Border.BackgroundProperty);
            return;
        }
        var color = Color.Parse(DashboardLayout.Colors[accent]);
        panel.BorderBrush = new SolidColorBrush(color);
        panel.Background = new SolidColorBrush(Color.FromArgb(32, color.R, color.G, color.B));
    }

    internal void SizeShortcuts() =>
        Shortcuts.Columns = Math.Max(1, (Shortcuts.Children.Count + Shortcuts.Rows - 1) / Shortcuts.Rows);
}
