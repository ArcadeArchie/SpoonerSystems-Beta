using Avalonia.Controls;
using Avalonia.Layout;

namespace SpoonerSystems.Desktop;

internal sealed record Portion(string Name, int Quality, double Value)
{
    internal const string Inert = "Inert materials";
    internal const string Other = "Unlisted materials";
    internal string Label => Quality < 0 ? Name : $"{Name}   ·   Q{Quality}";
    internal double Scu(double total) => Math.Round(total * Value / 100, 4);
}

internal sealed record MiningInventory
{
    public double Volume { get; init; }
    public double Capacity { get; init; } = 32;
    public Portion[] Composition { get; init; } = [];
    public Portion[] Hold { get; init; } = [];
    internal double Used => Hold.Sum(p => p.Value);
    internal double Assigned => Composition.Sum(p => p.Value);
    internal bool Fits => Used <= Capacity + .000001 && Assigned <= 100.000001;
    internal string Draft => string.Join(", ", Hold.Where(p => p.Name is not (Portion.Inert or Portion.Other)).Select(p => $"{p.Label} × {p.Value:0.####} SCU"));
}

public sealed partial class RockView : UserControl
{
    private MainWindow owner = null!;
    private MiningInventory stock = new();
    private MiningInventory? undo;
    private static readonly string[] Names = MiningCatalog.Ores.Select(d => d.Name).Order().Append(Portion.Inert).ToArray();
    internal event Action<string>? StartOrder;

    public RockView()
    {
        InitializeComponent();
        Ore.ItemsSource = Names;
        Ore.SelectionChanged += (_, _) =>
        {
            var ore = MiningCatalog.ForMaterial(Ore.SelectedItem?.ToString() ?? "");
            var grades = ore?.Element.Field("quality").Rows("q").Select((v, i) => $"{MiningCatalog.Grades[i]}   {v.Num():0}") ?? [];
            Quality.ItemsSource = new[] { Appearance.Translate("Quality ?") }.Concat(grades).ToArray();
            Quality.SelectedIndex = 0;
            Quality.IsEnabled = ore != null;
        };
        Ore.SelectedIndex = 0;
        Reset.Click += (_, _) => Save(stock with { Volume = 0, Composition = [] });
        Undo.Click += (_, _) =>
        {
            if (undo == null || !owner.Keep("mining-hold", undo)) return;
            stock = undo;
            undo = null;
            Refresh();
        };
        Refine.Click += (_, _) => StartOrder?.Invoke(stock.Draft);
        Add.Click += (_, _) =>
        {
            if (!MiningData.Number(Volume.Text, 1000000, out var volume) || volume <= 0 ||
                !MiningData.Number(Share.Text, 100, out var percent) || percent <= 0 || stock.Assigned + percent > 100.000001)
            { Composition.Text = Appearance.Translate("Set rock volume and a positive share within the remaining percentage."); return; }
            Save(stock with { Volume = volume, Composition = [..stock.Composition, Selected(percent)] });
        };
        Load.Click += (_, _) =>
        {
            if (!MiningData.Number(Amount.Text, 1000000, out var value)) { Hint.Text = Appearance.Translate("Enter the loaded SCU."); return; }
            Store(Selected(value));
        };
        Capacity.LostFocus += (_, _) =>
        {
            if (MiningData.Number(Capacity.Text, 1000000, out var cap) && cap != stock.Capacity && cap > 0 && cap >= stock.Used)
                Save(stock with { Capacity = cap });
        };
    }

    private Portion Selected(double amount)
    {
        var name = (string)Ore.SelectedItem!;
        var q = Quality.SelectedIndex > 0 ? (int)MiningCatalog.ForMaterial(name)!.Element.Field("quality").Field("q")[Quality.SelectedIndex - 1].Num() : -1;
        return new(name, q, amount);
    }

    internal void Attach(MainWindow window)
    {
        owner = window;
        var saved = owner.ReadDesk<MiningInventory>("mining-hold");
        if (saved.Hold != null && saved.Composition != null && saved.Fits) stock = saved;
        Refresh();
    }

    private void Store(Portion load)
    {
        if (!MiningData.Number(Capacity.Text, 1000000, out var cap) || load.Value <= 0 || stock.Used + load.Value > cap + .000001)
        { Hint.Text = Appearance.Translate("Enter a positive amount that fits the hold capacity."); return; }
        var hold = stock.Hold.ToList();
        var i = hold.FindIndex(p => p.Name == load.Name && p.Quality == load.Quality);
        if (i < 0) hold.Add(load);
        else hold[i] = load with { Value = hold[i].Value + load.Value };
        Save(stock with { Capacity = cap, Hold = hold.ToArray() });
    }

    internal void ReadScan(Scanning.RockReader.Lists read, int mass)
    {
        var next = ScanResults.Inventory(stock, read, mass);
        if (next != stock) Save(next);
    }

    private void Save(MiningInventory next)
    {
        if (!next.Fits || !owner.Keep("mining-hold", next)) return;
        undo = stock;
        stock = next;
        Refresh();
    }

    private static Control Row(string text, Action remove, Action? load = null)
    {
        var row = new DockPanel();
        void Button(string caption, Action action)
        {
            var button = new Button { Content = caption, Padding = new(8, 5), Margin = new(4, 0, 0, 0) };
            button.Click += (_, _) => action();
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }
        Button("Remove", remove);
        if (load != null) Button("Load", load);
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        return row;
    }

    private void Refresh()
    {
        Capacity.Text = stock.Capacity.ToString("0.####");
        Volume.Text = stock.Volume > 0 ? stock.Volume.ToString("0.####") : "";
        Composition.Text = $"{stock.Assigned:0.##}% {Appearance.Translate("assigned")}   ·   {100 - stock.Assigned:0.##}% {Appearance.Translate("remaining")}";
        Status.Text = $"{stock.Used:0.####} / {stock.Capacity:0.####} SCU   ·   {stock.Capacity - stock.Used:0.####} {Appearance.Translate("free")}";
        Hint.Text = Appearance.Translate("Drafting an order leaves the hold intact. Remove materials after unloading.");
        Gauge.Value = stock.Capacity > 0 ? 100 * stock.Used / stock.Capacity : 0;
        Undo.IsEnabled = undo != null;
        Refine.IsEnabled = stock.Draft.Length > 0;
        Rocks.Children.Clear();
        Hold.Children.Clear();
        foreach (var (p, i) in stock.Composition.Select((p, i) => (p, i)))
        {
            var amount = p.Scu(stock.Volume);
            Rocks.Children.Add(Row($"{p.Label}\n{p.Value:0.##}%   ·   {amount:0.####} SCU",
                () => Save(stock with { Composition = stock.Composition.Where((_, j) => i != j).ToArray() }),
                () => Store(p with { Value = amount })));
        }
        foreach (var p in stock.Hold.OrderByDescending(x => x.Value))
            Hold.Children.Add(Row($"{p.Label}   ·   {p.Value:0.####} SCU",
                () => Save(stock with { Hold = stock.Hold.Where(x => x != p).ToArray() })));
    }
}
