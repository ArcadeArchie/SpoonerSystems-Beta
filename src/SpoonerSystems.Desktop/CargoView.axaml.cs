using System.Globalization;
using Avalonia.Controls;

namespace SpoonerSystems.Desktop;

public sealed partial class CargoView : UserControl
{
    private MainWindow owner = null!;
    private Manifest plan = new();
    private Manifest? undo;
    private readonly Queue<Shipment> drafts = [];
    private Shipment? editing;
    private Quote[] quotes = [];
    private int search;
    private sealed record Vessel(string Name, int Size)
    {
        public override string ToString() => $"{Name}   ·   {Size:N0} SCU";
    }

    public CargoView()
    {
        InitializeComponent();
        Mode.ItemTemplate = Appearance.LocalizedChoice;
        Mode.ItemsSource = new[] { "Cargo plan", "UEX routes" };
        Kind.ItemTemplate = Appearance.LocalizedChoice;
        Kind.ItemsSource = new[] { "One way", "2-leg loop", "3-leg loop", "Buy prices", "Sell prices" };
        SystemFilter.ItemsSource = new[] { Appearance.Translate("All systems") };
        Mode.SelectedIndex = Kind.SelectedIndex = SystemFilter.SelectedIndex = 0;
        Mode.SelectionChanged += (_, _) =>
        {
            Planner.IsVisible = Mode.SelectedIndex == 0;
            Exchange.IsVisible = !Planner.IsVisible;
            RefreshMarket();
        };
        Loads.SelectionChanged += (_, _) => Edit(Loads.SelectedItem as Shipment);
        NewLoad.Click += (_, _) => { drafts.Clear(); Loads.SelectedIndex = -1; Edit(null); };
        Apply.Click += (_, _) => SaveLoad();
        Remove.Click += (_, _) => Change(plan.Loads.Where((_, i) => i != Loads.SelectedIndex).ToArray(), -1);
        Pause.Click += (_, _) =>
        {
            if (Loads.SelectedItem is not Shipment load || load.Loaded > 0) return;
            var next = plan.Loads.ToArray();
            next[Loads.SelectedIndex] = load with { Paused = !load.Paused };
            Change(next, Loads.SelectedIndex);
        };
        First.Click += (_, _) =>
        {
            if (Loads.SelectedItem is Shipment selected)
                Change([selected, ..plan.Loads.Where((_, i) => i != Loads.SelectedIndex)], 0);
        };
        Undo.Click += (_, _) =>
        {
            if (undo == null || !owner.Keep("cargo", undo)) return;
            plan = undo;
            undo = null;
            Refresh(-1);
        };
        Pick.Click += (_, _) => Transfer(true);
        Drop.Click += (_, _) => Transfer(false);
        Draft.Click += (_, _) => NextDraft();
        MapStops.Click += (_, _) => owner.Navigation.OpenRun(plan.Visits().Select(v => v.Location).OfType<string>()
            .Select(name => new Waypoint(name, StarAtlas.Resolve(name))));
        Resize.Click += (_, _) =>
        {
            if (!int.TryParse(Capacity.Text, out int size) || !Commit(plan with { Capacity = size }, Loads.SelectedIndex))
            { owner.Feedback("Set a capacity from 1 to 1,000,000 SCU that fits the current cargo."); return; }
            if ((Ship.SelectedItem as Vessel)?.Size != size) Ship.SelectedIndex = -1;
        };
        Ship.SelectionChanged += (_, _) =>
        {
            if (Ship.SelectedItem is not Vessel ship) return;
            if (ship.Size == plan.Capacity || Commit(plan with { Capacity = ship.Size }, Loads.SelectedIndex)) return;
            Ship.SelectedIndex = -1;
            owner.Feedback("The cargo aboard exceeds that ship’s capacity.");
        };
        Prices.Click += async (_, _) =>
        {
            Mode.SelectedIndex = 1;
            await owner.LoadFeed("cargo", Prices, Status, data =>
            {
                quotes = Quote.Read(data);
                Ship.ItemsSource = data.Rows("ships").Where(r => r.Rows().Count() >= 2).Select(r =>
                    new Vessel(r[0].ToString(), int.TryParse(r[1].ToString(), out int n) ? n : (int)r[1].Num()))
                    .Where(v => v.Size > 0).OrderBy(v => v.Name).ToArray();
                SystemFilter.ItemsSource = new[] { Appearance.Translate("All systems") }.Concat(quotes.Select(q => q.SystemName)
                    .Where(s => s != "").Distinct().Order()).ToArray();
                SystemFilter.SelectedIndex = 0;
                RefreshMarket();
            });
        };
        foreach (var filter in new[] { Kind, SystemFilter }) filter.SelectionChanged += (_, _) => RefreshMarket();
        foreach (var filter in new[] { Query, Budget }) filter.TextChanged += (_, _) => RefreshMarket();
        foreach (var filter in new[] { Illegal, Stale, Uncertain }) filter.IsCheckedChanged += (_, _) => RefreshMarket();
        Offers.SelectionChanged += (_, _) => ShowOffer();
        AddRoute.Click += (_, _) =>
        {
            if (Offers.SelectedItem is not Offer { Legs.Length: > 0 } offer) return;
            if (Change([..plan.Loads, ..offer.Legs.Select(l => l.Load)], plan.Loads.Length)) Mode.SelectedIndex = 0;
        };
    }

    internal void Attach(MainWindow window)
    {
        owner = window;
        var saved = owner.ReadDesk<Manifest>("cargo");
        if (saved.Valid) plan = saved;
        Refresh(plan.Loads.Length > 0 ? 0 : -1);
    }

    internal void FindMaterial(string name, bool sell = false)
    {
        Mode.SelectedIndex = 1;
        Kind.SelectedIndex = sell ? 4 : 3;
        SystemFilter.SelectedIndex = 0;
        Query.Text = name;
        Budget.Text = "";
    }

    internal void Import(Mission job)
    {
        drafts.Clear();
        int part = 0;
        int existing = -1;
        foreach (var load in ContractCargo.Drafts(job).DefaultIfEmpty(new Shipment("", "", "", 0, Source: job.Title)))
        {
            var id = $"{job.Mid}/{part++}";
            int index = Array.FindIndex(plan.Loads, l => l.ContractPart == id);
            if (index < 0) drafts.Enqueue(load with { ContractPart = id });
            else if (existing < 0) existing = index;
        }
        Mode.SelectedIndex = 0;
        if (drafts.Count == 0)
        {
            Loads.SelectedIndex = existing;
            Edit(plan.Loads[existing]);
            Message.Text = Appearance.Translate("Already on the manifest. Review or update your recorded progress.");
            return;
        }
        NextDraft();
    }

    private void NextDraft()
    {
        if (!drafts.TryDequeue(out var load)) return;
        Loads.SelectedIndex = -1;
        Edit(load);
        Message.Text = Appearance.Translate("Review the draft and fill any missing stops or volume. Game objectives stay unchanged.");
    }

    private void Edit(Shipment? load)
    {
        editing = load;
        bool selected = Loads.SelectedIndex >= 0;
        Good.Text = load?.Good;
        Origin.Text = load?.Origin;
        Destination.Text = load?.Destination;
        Volume.Text = load?.Total > 0 ? load.Total.ToString() : "";
        Aboard.Text = (load?.Loaded ?? 0).ToString();
        Delivered.Text = (load?.Delivered ?? 0).ToString();
        Amount.Text = "";
        EditLabel.Text = selected ? Appearance.Translate("EDIT SHIPMENT") : Appearance.Translate("NEW SHIPMENT");
        Source.Text = load?.Source ?? "";
        Source.IsVisible = Source.Text != "";
        Apply.Content = selected ? Appearance.Translate("Save changes") : Appearance.Translate("Add load");
        First.IsVisible = Loads.SelectedIndex > 0;
        Remove.IsVisible = selected;
        Pause.IsVisible = selected && load?.Loaded == 0 && load.Waiting > 0;
        Pause.Content = load?.Paused == true ? Appearance.Translate("Resume") : Appearance.Translate("Pause");
        Pick.IsEnabled = selected && load?.Waiting > 0 && !load.Paused && plan.Aboard < plan.Capacity;
        Drop.IsEnabled = selected && load?.Loaded > 0;
        Draft.IsVisible = drafts.Count > 0;
        Message.Text = selected ? Appearance.Translate("Enter SCU or leave blank for the maximum available.") : Appearance.Translate("Choose a load to record pickups and deliveries.");
    }

    private void Refresh(int index)
    {
        Hold.Text = $"{plan.Aboard:N0} / {plan.Capacity:N0} SCU";
        Capacity.Text = plan.Capacity.ToString();
        if (Ship.SelectedItem is Vessel v && v.Size != plan.Capacity) Ship.SelectedIndex = -1;
        Undo.IsEnabled = undo != null;
        if (!ReferenceEquals(Loads.ItemsSource, plan.Loads))
        {
            Loads.ItemsSource = plan.Loads;
            Loads.SelectedIndex = index;
            Edit(Loads.SelectedItem as Shipment);
        }
        else Pick.IsEnabled = Loads.SelectedItem is Shipment { Waiting: > 0, Paused: false } && plan.Aboard < plan.Capacity;
        Stops.Text = string.Join("\n\n", plan.Stops());
        MapStops.IsEnabled = Stops.Text != "";
        if (Stops.Text == "") Stops.Text = plan.Loads.Any(x => x.Paused && x.Waiting > 0) ? Appearance.Translate("Remaining loads paused.") :
            plan.Loads.Length > 0 ? Appearance.Translate("All deliveries complete.") :
            Appearance.Translate("Add a load, import a contract or choose a UEX route. Stops follow manifest priority and available space.");
        RefreshMarket();
    }

    internal Manifest SharedManifest => plan;
    internal bool TransferFromDevice(int index, int amount, bool pickup) =>
        plan.Transfer(index, amount, pickup) is { } next && Commit(next,index);

    private bool Commit(Manifest next, int index)
    {
        if (!next.Valid || !owner.Keep("cargo", next)) return false;
        undo = plan;
        plan = next;
        Refresh(index);
        return true;
    }

    private bool Change(Shipment[] loads, int index) => Commit(plan with { Loads = loads }, index);

    private void SaveLoad()
    {
        var index = Loads.SelectedIndex;
        int.TryParse(Volume.Text, out var volume);
        if (!int.TryParse(Aboard.Text, out var aboard) || !int.TryParse(Delivered.Text, out var delivered) ||
            (long)plan.Aboard + aboard - (editing?.Loaded ?? 0) > plan.Capacity)
        { Message.Text = Appearance.Translate("Enter whole SCU. Cargo aboard must fit the hold."); return; }
        var next = new Shipment(Good.Text?.Trim() ?? "", Origin.Text?.Trim() ?? "", Destination.Text?.Trim() ?? "",
            volume, aboard, delivered, editing?.Source ?? "", editing?.ContractPart, editing?.Paused == true && aboard == 0);
        if (!next.Valid) { Message.Text = Appearance.Translate("Enter a commodity, both stops and whole SCU covering all cargo already picked up."); return; }
        var loads = plan.Loads.ToList();
        if (index >= 0) loads[index] = next;
        else { index = loads.Count; loads.Add(next); }
        bool wasDraft = Loads.SelectedIndex < 0 && editing?.ContractPart != null;
        if (Change(loads.ToArray(), index) && wasDraft && drafts.Count > 0) NextDraft();
    }

    private void Transfer(bool pickup)
    {
        if (Loads.SelectedItem is not Shipment job) return;
        int max = pickup ? Math.Min(job.Waiting, plan.Capacity - plan.Aboard) : job.Loaded;
        int n = max;
        if (!string.IsNullOrWhiteSpace(Amount.Text)) int.TryParse(Amount.Text, out n);
        if (plan.Transfer(Loads.SelectedIndex, n, pickup) is { } next) Commit(next, Loads.SelectedIndex);
        else Message.Text = string.Format(Appearance.Translate("Enter between 1 and {0} SCU."), max);
    }

    private void ShowOffer()
    {
        var row = Offers.SelectedItem as Offer;
        Details.Text = row?.Details ?? (quotes.Length == 0 ? Appearance.Translate("Load prices to see commodity quotes.") : Appearance.Translate("No results. Try changing the filters or budget."));
        AddRoute.IsVisible = row?.Legs.Length > 0;
    }

    private async void RefreshMarket()
    {
        var revision = Interlocked.Increment(ref search);
        if (!Exchange.IsVisible) return;
        Offers.ItemsSource = null;
        ShowOffer();
        double budget = 0;
        if (!string.IsNullOrWhiteSpace(Budget.Text) && (!double.TryParse(Budget.Text, NumberStyles.Integer,
            CultureInfo.InvariantCulture, out budget) || budget < 0))
        { Result.Text = Appearance.Translate("ENTER A WHOLE BUDGET"); return; }
        Result.Text = Appearance.Translate("CHECKING PRICES");
        var kind = Kind.SelectedIndex;
        var query = Query.Text;
        var capacity = plan.Capacity;
        bool uncertain = Uncertain.IsChecked == true;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-14).ToUnixTimeSeconds();
        var rows = quotes.Where(q => (!q.Illegal || Illegal.IsChecked == true) && (Stale.IsChecked == true || q.Updated >= cutoff)
            && (SystemFilter.SelectedIndex <= 0 || q.SystemName == SystemFilter.SelectedItem?.ToString())).ToArray();
        await Task.Delay(100);
        if (search != revision || owner.Stop.IsCancellationRequested) return;
        var results = await Task.Run(() =>
        {
            if (kind >= 3)
            {
                bool buy = kind == 3;
                return rows.Where(q => (buy ? q.Buy : q.Sell) > 0 && $"{q.Good} {q.Name} {q.Area}".Matches(query))
                    .OrderBy(q => buy ? q.Buy : -q.Sell).Select(q => new Offer(
                        $"{q.Good}   ·   {(buy ? q.Buy : q.Sell):N2} aUEC / SCU", q.Name,
                        $"{q.SystemName}   ·   {q.Area}\n{(buy ? "Stock" : "Demand")}   ·   {(buy ? q.Stock : q.Demand):N0} SCU\nUpdated {OperationData.Stamp(q.Updated)}", [])).ToArray();
            }
            var top = new PriorityQueue<Leg[], double>();
            foreach (var route in CargoMarket.Routes(rows, capacity, budget, uncertain, kind + 1))
            {
                if (revision != Volatile.Read(ref search) || owner.Stop.IsCancellationRequested) return [];
                if (!string.IsNullOrWhiteSpace(query) && !string.Join(" ", route.Select(l =>
                    $"{l.From.Good} {l.From.Name} {l.From.Area} {l.To.Name} {l.To.Area}")).Matches(query)) continue;
                top.Enqueue(route, route.Sum(l => l.Profit));
                if (top.Count > 200) top.Dequeue();
            }
            return top.UnorderedItems.OrderByDescending(x => x.Priority).Select(x => new Offer(
                $"{x.Priority:N0} aUEC   ·   {string.Join(" / ", x.Element.Select(l => l.From.Good))}",
                string.Join("   →   ", x.Element.Select(l => l.From.Name).Append(x.Element[^1].To.Name)),
                string.Join("\n\n", x.Element.Select(l => l.ToString())), x.Element)).ToArray();
        });
        if (revision != search || owner.Stop.IsCancellationRequested) return;
        Result.Text = kind >= 3 ? $"{results.Length} {Appearance.Translate("QUOTES")}" : $"{Appearance.Translate("TOP ROUTES")}   /   {results.Length}";
        Offers.ItemsSource = results;
        Offers.SelectedIndex = results.Length == 0 ? -1 : 0;
        ShowOffer();
    }
}
