using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SpoonerSystems.Desktop;

internal sealed record MiningRow(Deposit Entry, string Title, string Info);
internal sealed record MiningPrefs
{
    public bool AutoRead { get; init; }
    public string[] Targets { get; init; } = ["quantainium", "stileron", "savrilium", "ouratite", "riccite", "lindinium"];
    public int[] History { get; init; } = [];
}

public sealed partial class MiningView : UserControl
{
    private MainWindow owner = null!;
    private MiningPrefs prefs = new();
    private MiningRow? Current => Results.SelectedItem as MiningRow;
    private readonly Dictionary<string, List<(Recipe Recipe, int Part, Material Material)>> needs = [];
    private bool updating;
    private long recordAt;
    private int signature;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public MiningView()
    {
        InitializeComponent();
        Filter.ItemTemplate = Appearance.LocalizedChoice;
        Filter.ItemsSource = new[] { "All signatures", "Targets + hunt list", "Ship ores", "Hand + ROC minerals", "Other signals" };
        Zone.ItemTemplate = Appearance.LocalizedChoice;
        Zone.ItemsSource = new[] { "Space + surface", "Space", "Surface" };
        EnvironmentChoice.ItemTemplate = Appearance.LocalizedChoice;
        EnvironmentChoice.ItemsSource = new[] { "Asteroid composition", "Surface composition" };
        Filter.SelectedIndex = Zone.SelectedIndex = EnvironmentChoice.SelectedIndex = 0;
        foreach (var tab in new[] { ScanTab, LaserTab, RockTab, RefineTab }) tab.Click += (_, _) => Select(tab);
        Select(ScanTab);
        foreach (var value in "123456789C0⌫")
        {
            var button = new Button { Content = value.ToString(), Margin = new(2), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) =>
            {
                var old = Rs.Text ?? "";
                Rs.Text = value switch { 'C' => "", '⌫' => old.Length > 0 ? old[..^1] : "", _ => old.Length < 6 ? old + value : old };
            };
            Keypad.Children.Add(button);
        }
        Rs.KeyDown += (_, e) => { if (e.Key == Key.Enter) Remember(); };
        Rs.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrEmpty(Rs.Text)) { Filter.SelectedIndex = 0; Query.Text = ""; }
            Refresh();
            recordAt = Environment.TickCount64 + 1800;
        };
        Query.TextChanged += (_, _) => { if (!string.IsNullOrEmpty(Query.Text)) Rs.Text = ""; Refresh(); };
        Filter.SelectionChanged += (_, _) => { if (Filter.SelectedIndex > 0) Rs.Text = ""; Refresh(); };
        Zone.SelectionChanged += (_, _) => { EnvironmentChoice.SelectedIndex = Zone.SelectedIndex == 2 ? 1 : 0; Refresh(); };
        EnvironmentChoice.SelectionChanged += (_, _) => ShowComposition();
        Results.SelectionChanged += (_, _) => { if (!updating) Show(); };
        Star.Click += (_, _) =>
        {
            if (Current is not { Entry: var entry }) return;
            var list = prefs.Targets.ToList();
            if (!list.Remove(entry.Key)) list.Add(entry.Key);
            Save(prefs with { Targets = list.ToArray() });
            Refresh();
        };
        Prices.Click += (_, _) =>
        {
            if (Current == null) return;
            owner.CargoPage.IsSelected = true;
            owner.Cargo.FindMaterial(Current.Entry.Name, true);
        };
        Rock.StartOrder += ores => { Select(RefineTab); Refinery.NewOrder(ores); };
    }

    private void Select(Button active)
    {
        (Button Tab, Control Panel)[] panels = [(ScanTab, Scanner), (LaserTab, Break), (RockTab, Rock), (RefineTab, Refinery)];
        foreach (var (tab, panel) in panels)
        {
            panel.IsVisible = tab == active;
            tab.Classes.Set("primary", tab == active);
        }
    }

    internal void Attach(MainWindow window)
    {
        owner = window;
        prefs = window.ReadDesk<MiningPrefs>("mining");
        if (prefs.History == null || prefs.Targets == null) prefs = new();
        window.Recipes.ProgressChanged += RefreshNeeds;
        Break.Attach(window);
        Rock.Attach(window);
        Refinery.Changed += () =>
        {
            var ready = Refinery.ReadyCount;
            owner.MiningPage.Header = Appearance.Translate("Mining") + (ready > 0 ? $" ({ready})" : "");
            Ready.Text = Refinery.Summary;
        };
        Refinery.Attach(window);
        AttachTraining();
        AutoRead.IsChecked = prefs.AutoRead;
        AutoRead.IsCheckedChanged += (_, _) =>
        {
            Save(prefs with { AutoRead = AutoRead.IsChecked == true });
            CheckScanner();
        };
        HistoryButtons();
        clock.Tick += (_, _) =>
        {
            Refinery.AdvanceClock();
            ShowScanner();
            if (recordAt > 0 && Environment.TickCount64 >= recordAt) Remember();
        };
        window.Opened += (_, _) => { clock.Start(); CheckScanner(); };
        window.Closed += (_, _) => { clock.Stop(); StopScanner(); };
    }

    internal void Activate(Snapshot snapshot)
    {
        RefreshNeeds();
        Tick(snapshot);
    }

    internal void Tick(Snapshot snapshot)
    {
        Refinery.Tick(snapshot);
        currentFrame = snapshot;
        CheckScanner();
        if (!owner.MiningPage.IsSelected) return;
        var ship = snapshot.Live?.Vehicle;
        Location.Text = string.Join("   ·   ", new[] { ship?.Name, snapshot.Place?.Name }.Where(s => !string.IsNullOrWhiteSpace(s)));
        Break.Detect(ship);
    }

    internal string[] SharedTargets => prefs.Targets;
    internal void UpdateTargets(string[] targets)
    {
        if (targets.All(key => MiningCatalog.All.Any(d => d.Key == key)))
        {
            Save(prefs with { Targets = targets });
            Refresh();
        }
    }

    private void Save(MiningPrefs next)
    {
        if (owner.Keep("mining", next)) prefs = next;
    }

    private void Remember()
    {
        recordAt = 0;
        if (signature <= 0 || Current == null || prefs.History.FirstOrDefault() == signature) return;
        Save(prefs with { History = prefs.History.Prepend(signature).Distinct().Take(5).ToArray() });
        HistoryButtons();
    }

    private void HistoryButtons()
    {
        History.Children.Clear();
        foreach (int value in prefs.History.Take(5))
        {
            var item = new Button { Content = value.ToString(), Margin = new(0, 0, 4, 4), Padding = new(8, 5) };
            item.Click += (_, _) => Rs.Text = value.ToString();
            History.Children.Add(item);
        }
    }

    internal void Find(string material)
    {
        Select(ScanTab);
        Filter.SelectedIndex = 0;
        Rs.Text = "";
        Query.Text = MiningCatalog.ForMaterial(material)?.Name ?? material;
        Refresh();
    }

    private void RefreshNeeds()
    {
        needs.Clear();
        foreach (var part in owner.Recipes.Outstanding)
        {
            var ore = MiningCatalog.ForMaterial(part.Material.Name);
            if (ore == null) continue;
            if (!needs.TryGetValue(ore.Key, out var list)) needs[ore.Key] = list = [];
            list.Add(part);
        }
        Refresh();
    }

    private void Refresh()
    {
        if (updating || owner == null) return;
        var old = Current?.Entry;
        var zone = (ScanZone)Zone.SelectedIndex;
        var text = Rs.Text?.Trim() ?? "";
        bool scan = text.Length > 0;
        int.TryParse(text, out signature);
        bool invalid = scan && (text.Any(c => !char.IsAsciiDigit(c)) || signature <= 0);
        if (invalid) signature = 0;
        var entries = scan ? MiningCatalog.Identify(signature, zone) :
            MiningCatalog.All.Where(d => Filter.SelectedIndex switch
            {
                1 => prefs.Targets.Contains(d.Key) || needs.ContainsKey(d.Key),
                2 => d.Ship, 3 => d.Kind is "Hand" or "ROC", 4 => !d.Mineable, _ => true
            }).Where(d => $"{d.Name} {d.Info} {d.SearchPlaces}".Matches(Query.Text))
              .OrderByDescending(d => Filter.SelectedIndex == 1 && needs.ContainsKey(d.Key)).Select(d => new ScanMatch(d, 1)).ToArray();
        var rows = entries.Select(match =>
        {
            var d = match.Deposit;
            var want = needs.GetValueOrDefault(d.Key);
            var note = want == null ? "" : $"   ·   Need {want.Sum(p => p.Material.Quantity):0.####}" + (want.First().Material.Scu ? " SCU" : "");
            return new MiningRow(d, (prefs.Targets.Contains(d.Key) ? "★  " : "") + (scan ? match.ToString() : d.Name), d.Info + note);
        }).ToArray();
        updating = true;
        Results.ItemsSource = rows;
        Results.SelectedItem = rows.FirstOrDefault(r => r.Entry.Name.Equals(Query.Text?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? rows.FirstOrDefault(r => r.Entry == old) ?? rows.FirstOrDefault();
        updating = false;
        Summary.Text = scan ? (rows.Length == 1 ? Appearance.Translate("1 exact match") : $"{rows.Length} {Appearance.Translate("exact matches")}") :
            $"{rows.Length} {(rows.Length == 1 ? Appearance.Translate("entry") : Appearance.Translate("entries"))}   ·   {Appearance.Translate("Hunt list")} {needs.Count}";
        Show();
        if (rows.Length == 0)
        {
            Title.Text = invalid ? Appearance.Translate("Enter a positive RS number") : scan ? Appearance.Translate("No exact fit") : Appearance.Translate("No matching resources");
            Description.Text = scan && !invalid ? MiningCatalog.Alternatives(signature, zone) : Appearance.Translate("Try another number or filter.");
        }
    }

    private void ShowComposition()
    {
        if (Current != null) Composition.Text = MiningCatalog.Composition(Current.Entry, EnvironmentChoice.SelectedIndex == 1);
    }

    private void Show()
    {
        Scroll.Offset = default;
        Detail.IsVisible = Current != null;
        if (Current is not { Entry: var d }) return;
        Title.Text = d.Name;
        Description.Text = Current.Info;
        Star.IsVisible = Prices.IsVisible = d.Mineable;
        Star.Content = prefs.Targets.Contains(d.Key) ? Appearance.Translate("Unstar") : Appearance.Translate("Star target");
        EnvironmentChoice.IsVisible = d.Ship;
        ShowComposition();
        Quality.Text = MiningCatalog.Quality(d);
        Quality.IsVisible = Quality.Text != "";
        Places.Text = d.Places.Length > 0 ? Appearance.Translate("Top locations per system") + "\n" + string.Join("\n", d.Places) :
            d.Mineable ? Appearance.Translate("No known spawn locations.") : "";
        Multiples.Text = Appearance.Translate("RS   /   ") + string.Join("    ", Enumerable.Range(1, 6).Select(i => $"{i}× {i * d.Rs}"));
        Needs.Children.Clear();
        foreach (var (recipe, index, material) in needs.GetValueOrDefault(d.Key) ?? [])
        {
            var check = new CheckBox { Content = new TextBlock { Text = $"{recipe.Name}\n{material.Label}", TextWrapping = TextWrapping.Wrap },
                IsEnabled = owner.Recipes.CanEdit };
            check.Click += (_, _) => owner.Recipes.CompleteSlot(recipe.Key, index);
            Needs.Children.Add(check);
        }
    }
}
