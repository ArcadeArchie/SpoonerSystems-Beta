using Avalonia.Controls;

namespace SpoonerSystems.Desktop;

public sealed partial class RefineryView : UserControl
{
    private MainWindow owner = null!;
    private RefineryBook book = new();
    private RefineryBook? undo;
    private RefineryStation? nearby;
    private RefineryEvent[]? lastEvents;
    private string? lastPlace, lastSystem;
    internal event Action? Changed;
    private bool updating;
    private Guid? editing;
    private string? originalHours, originalMinutes;
    private RefineryOrder? Selected => Orders.SelectedItem as RefineryOrder;
    internal int ReadyCount => book.Orders.Where(o => o.Ready).Sum(o => o.Count);
    internal string Summary => $"{book.Orders.Count(o => !o.Ready)} refining   ·   {ReadyCount} ready";
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public RefineryView()
    {
        InitializeComponent();
        Filter.ItemTemplate = Appearance.LocalizedChoice;
        Filter.ItemsSource = new[] { "All refinery orders", "Refining", "Ready" };
        Filter.SelectedIndex = 0;
        Station.ItemsSource = RefineryStation.Known.Cast<object>().Append("Other station").ToArray();
        Method.ItemsSource = RefineryMethod.All;
        Station.SelectionChanged += (_, _) => Custom.IsVisible = Station.SelectedItem is string;
        Method.SelectionChanged += (_, _) => MethodInfo.Text = (Method.SelectedItem as RefineryMethod)?.Info;
        Filter.SelectionChanged += (_, _) => Refresh(null);
        Orders.SelectionChanged += (_, _) => { if (!updating) Edit(Selected); };
        Add.Click += (_, _) => NewOrder("");
        MapStation.Click += (_, _) =>
        {
            if (Selected?.Station is { } station)
                owner.Navigation.OpenRun([new(station.Name, StarAtlas.Resolve(station.Name, StarAtlas.SystemOf(station.SystemName)))]);
        };
        Save.Click += (_, _) => SaveOrder();
        Remove.Click += (_, _) =>
        {
            if (Selected is { } job) Commit(book.Orders.Where(o => o.Id != job.Id).ToArray(), null, job);
        };
        Done.Click += (_, _) =>
        {
            if (Selected is { Ready: false } job) Replace(job with { Completed = Now });
        };
        Undo.Click += (_, _) =>
        {
            if (undo == null || !owner.Keep("refinery", undo)) return;
            book = undo;
            undo = null;
            Refresh(null);
        };
    }

    internal void Attach(MainWindow window)
    {
        owner = window;
        book = window.ReadDesk<RefineryBook>("refinery");
        if (book.Orders == null || book.Seen == null || book.Dismissed == null || book.Orders.Any(o => o?.Station == null || o.Due is < 0 or > 253402300799))
            book = new();
        Refresh(book.Orders.FirstOrDefault()?.Id);
        AdvanceClock();
    }

    internal void Tick(Snapshot snapshot)
    {
        if (lastPlace != snapshot.Place?.Name || lastSystem != snapshot.Place?.System)
        {
            lastPlace = snapshot.Place?.Name;
            lastSystem = snapshot.Place?.System;
            nearby = RefineryStation.FromLog(lastPlace ?? "", lastSystem);
            if (!RefineryStation.Known.Contains(nearby)) nearby = null;
        }
        if (snapshot.Refined is not { Length: > 0 } events || lastEvents?.SequenceEqual(events) == true) return;
        lastEvents = events;
        Advance(events);
    }

    internal void Import(TerminalOrder[] cards)
    {
        var next = book.Import(cards, Now);
        if (next == book || !owner.Keep("refinery", next)) return;
        int added = next.Orders.Length - book.Orders.Length;
        bool updateOres = Selected != null && Ores.Text == Selected.Ores;
        bool updateTime = Hours.Text == originalHours && Minutes.Text == originalMinutes;
        book = next;
        undo = null;
        Refresh(editing, preserve: true);
        if (Selected is { } selected)
        {
            if (updateOres) Ores.Text = selected.Ores;
            if (updateTime) SetTime(selected);
        }
        if (added > 0) owner.Feedback($"Refinery   ·   {added} new {(added == 1 ? "order" : "orders")} at {cards[0].Station.Name}");
    }

    internal void AdvanceClock()
    {
        long now = Now;
        if (Selected is { } order) Timer.Text = order.Remaining(now);
        if (book.Orders.Any(o => !o.Ready && o.Due <= now)) Advance(null);
    }

    private void Advance(RefineryEvent[]? events)
    {
        var updated = book.Advance(Now, events, lastSystem);
        if (ReferenceEquals(book, updated)) return;
        var newlyReady = updated.Orders.Where(o => o.Ready && !book.Orders.Any(p => p.Id == o.Id && p.Ready)).ToArray();
        var id = editing;
        book = updated;
        undo = null;
        bool saved = owner.Keep("refinery", book);
        Refresh(id, preserve: true);
        if (saved && newlyReady.Length > 0)
        {
            owner.RefineryNotice(newlyReady);
            owner.Feedback($"Refinery ready   ·   {string.Join(", ", newlyReady.Select(o => o.Station.Name).Distinct())}");
        }
    }

    private void Refresh(Guid? id, bool preserve = false)
    {
        updating = true;
        var list = book.Orders.Where(o => Filter.SelectedIndex switch { 1 => !o.Ready, 2 => o.Ready, _ => true })
            .OrderByDescending(o => o.Ready).ThenBy(o => o.Due).ToArray();
        Orders.ItemsSource = list;
        Orders.SelectedItem = list.FirstOrDefault(o => o.Id == id);
        Empty.IsVisible = list.Length == 0;
        Undo.IsEnabled = undo != null;
        updating = false;
        if (!preserve || editing != Selected?.Id) Edit(Selected);
        else
        {
            if (Selected?.Ready == true && Hours.Text == originalHours && Minutes.Text == originalMinutes)
            {
                Hours.Text = originalHours = "0";
                Minutes.Text = originalMinutes = "0";
            }
            UpdateButtons();
        }
        Changed?.Invoke();
    }

    private void UpdateButtons()
    {
        Timer.Text = Selected?.Remaining(Now) ?? "";
        Done.IsVisible = Selected is { Ready: false };
        Remove.IsVisible = Selected != null;
        MapStation.IsVisible = Selected != null;
        Remove.Content = Selected?.Ready == true ? Appearance.Translate("Clear") : Appearance.Translate("Delete");
    }

    internal void NewOrder(string ores)
    {
        Orders.SelectedIndex = -1;
        Edit(null);
        Ores.Text = ores;
    }

    private void Edit(RefineryOrder? job)
    {
        editing = job?.Id;
        UpdateButtons();
        Title.Text = job == null ? Appearance.Translate("NEW WORK ORDER") : job.FromLog ? Appearance.Translate("GAME LOG   /   ADD DETAILS") : Appearance.Translate("EDIT WORK ORDER");
        var location = job?.Station ?? nearby;
        int idx = Array.IndexOf(RefineryStation.Known, location);
        Station.SelectedIndex = location == null || idx >= 0 ? idx : RefineryStation.Known.Length;
        Custom.IsVisible = Station.SelectedItem is string;
        Custom.Text = Custom.IsVisible ? location?.Name : "";
        Method.SelectedItem = RefineryMethod.All.FirstOrDefault(m => m.Name == job?.Method) ?? RefineryMethod.All[0];
        Note.Text = job?.Note;
        Ores.Text = job?.Ores;
        SetTime(job);
        Save.Content = job == null ? Appearance.Translate("Add order") : Appearance.Translate("Save changes");
        Save.IsEnabled = job is not { Count: > 1 };
        Message.Text = job?.Count > 1 ? Appearance.Translate("The game reported several orders together. Clear the group once collected.") :
            job?.FromLog == true ? Appearance.Translate("The log only reports the station and number ready.") :
            job?.Scanned == true ? Appearance.Translate("Read from the terminal. Check the ores and timer. Saved corrections take priority over new scans.") :
            Appearance.Translate("Use local timers for new orders. Enter zero for an order that is ready now.");
    }

    private void SetTime(RefineryOrder? job)
    {
        long remaining = job is { Ready: false } ? Math.Max(0, job.Due - Now + 59) / 60 : 0;
        Hours.Text = originalHours = (remaining / 60).ToString();
        Minutes.Text = originalMinutes = (remaining % 60).ToString();
    }

    private void SaveOrder()
    {
        var station = Station.SelectedItem as RefineryStation;
        if (Custom.IsVisible && !string.IsNullOrWhiteSpace(Custom.Text)) station = new("", Custom.Text.Trim());
        if (station == null || string.IsNullOrWhiteSpace(Ores.Text))
        { Message.Text = Appearance.Translate("Choose a station and enter the ores."); return; }
        if (!int.TryParse(Hours.Text, out int h) || h is < 0 or > 9999 || !int.TryParse(Minutes.Text, out int m) || m is < 0 or > 59)
        { Message.Text = Appearance.Translate("Enter whole hours and 0–59 minutes."); return; }
        var previous = Selected;
        if (previous?.Count > 1)
        { Message.Text = Appearance.Translate("This log entry represents multiple orders. Clear the group once collected."); return; }
        var now = Now;
        bool unchanged = previous != null && Hours.Text == originalHours && Minutes.Text == originalMinutes;
        var due = unchanged ? previous!.Due : now + h * 3600 + m * 60;
        var job = new RefineryOrder(previous?.Id ?? Guid.NewGuid(), station, Ores.Text.Trim(),
            (Method.SelectedItem as RefineryMethod)?.Name ?? "", Note.Text?.Trim() ?? "", previous?.Created ?? now,
            due, unchanged ? previous!.Completed : due <= now ? now : 0);
        if (previous is { Scanned: true } && previous.Station == station)
            job = job with { Scanned = true, Number = previous.Number, ManualTimer = previous.ManualTimer || !unchanged,
                TerminalDue = previous.TerminalDue ?? previous.Due,
                ManualOres = previous.ManualOres || job.Ores != previous.Ores };
        Replace(job);
    }

    private void Replace(RefineryOrder job)
    {
        var orders = book.Orders.Where(o => o.Id != job.Id).Append(job).ToArray();
        Commit(orders, job.Id);
    }

    private void Commit(RefineryOrder[] orders, Guid? id, RefineryOrder? removed = null)
    {
        var next = book with { Orders = orders };
        if (removed is { Scanned: true })
            next = next with { Dismissed = book.Dismissed.Where(x => x.Due >= Now - 600).TakeLast(99)
                .Append(new(removed.Station, removed.Number, removed.TerminalDue ?? removed.Due, "")).ToArray() };
        if (!owner.Keep("refinery", next)) return;
        undo = book;
        book = next;
        Filter.SelectedIndex = 0;
        Refresh(id);
    }
}
