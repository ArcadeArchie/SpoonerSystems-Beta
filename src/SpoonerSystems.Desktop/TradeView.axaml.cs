using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Avalonia.Controls;

namespace SpoonerSystems.Desktop;

internal sealed record Listing(long Id, string Title, string Op, string Who, string Location, string SystemName,
    string Category, string Description, double Price, string Unit, int Stock, int Quality, bool Sold, long Added,
    long Ends, string Slug, string Type)
{
    [JsonIgnore] public string Place => string.Join("   ·   ", new[] { Who, Location, SystemName }.Where(s => s != ""));
    [JsonIgnore] public string Terms => $"{Op.ToUpperInvariant()}   ·   {(Price > 0 ? $"{Price:N0} aUEC {Unit}" : "Price on request")}";
    [JsonIgnore] public string? Appointment { get; init; }
    [JsonIgnore] public bool HasAppointment => Appointment != null;
    internal bool Ended => Sold || Ends > 0 && Ends <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    internal bool CanOpen => Regex.IsMatch(Slug, @"^[A-Za-z0-9-]{1,160}\z");

    internal static Listing Read(JsonElement data, JsonElement r) =>
        new(r.Field("id").GetInt64(), r.Str("t"), r.Str("op"), r.Str("who"), r.Str("loc"),
            data.Field("systems").Str(r.Str("sys")), string.Join("  /  ", data.Field("cats").Rows(r.Str("cat"))),
            r.Str("d"), r.Field("price").Num(), r.Str("unit"), (int)r.Field("stock").Num(), (int)r.Field("q").Num(),
            r.Field("out").Num() > 0, (long)r.Field("added").Num(), (long)r.Field("ends").Num(), r.Str("slug"), r.Str("type"));
}

internal sealed record Pickup(Listing Item, DateTimeOffset? When = null, string Note = "", bool Muted = false,
    bool Messaged = false, int Alert = 0)
{
    internal int Due(DateTimeOffset now)
    {
        if (Muted || When == null) return 0;
        var minutes = (When.Value - now).TotalMinutes;
        return minutes is < -60 or > 15 ? 0 : minutes <= 0 ? 2 : 1;
    }
}

public sealed partial class TradeView : UserControl
{
    private MainWindow owner = null!;
    private Listing[] market = [];
    private Dictionary<long, Pickup> diary = [];
    private bool InDiary => Mode.SelectedIndex == 1;
    private const string Format = "yyyy-MM-dd HH:mm";

    public TradeView()
    {
        InitializeComponent();
        Mode.ItemTemplate = Appearance.LocalizedChoice;
        Mode.ItemsSource = new[] { "Marketplace", "Pickup diary" };
        Sort.ItemTemplate = Appearance.LocalizedChoice;
        Sort.ItemsSource = new[] { "Newest", "Lowest price" };
        Operation.ItemTemplate = Appearance.LocalizedChoice;
        Operation.ItemsSource = new[] { "All offers", "Sell", "Buy", "Trade", "Rent" };
        Mode.SelectedIndex = Sort.SelectedIndex = Operation.SelectedIndex = 0;
        LoadListings.Click += async (_, _) => await owner.LoadFeed("market", LoadListings, Status, data =>
        {
            market = data.Rows("rows").Select(r => Listing.Read(data, r)).ToArray();
            Mode.SelectedIndex = 0;
            Systems();
        });
        Mode.SelectionChanged += (_, _) => { Query.Text = ""; Operation.SelectedIndex = 0; Systems(); };
        foreach (var filter in new[] { Sort, Operation, SystemFilter }) filter.SelectionChanged += (_, _) => Refresh();
        Query.TextChanged += (_, _) => Refresh();
        Sold.IsCheckedChanged += (_, _) => Refresh();
        Rows.SelectionChanged += (_, _) => Show();
        static Waypoint PickupLocation(Listing item) =>
            new(item.Location, StarAtlas.Resolve(item.Location, StarAtlas.SystemOf(item.SystemName)));
        MapPickup.Click += (_, _) =>
        {
            if (Rows.SelectedItem is Listing item) owner.Navigation.OpenRun([PickupLocation(item)]);
        };
        MapAll.Click += (_, _) => owner.Navigation.OpenRun(diary.Values.OrderBy(p => p.When ?? DateTimeOffset.MaxValue)
            .Select(p => PickupLocation(p.Item)));
        Save.Click += (_, _) => Change(p => diary.ContainsKey(p.Item.Id) ? null : p);
        Collected.Click += (_, _) => Change(_ => null);
        Contact.Click += (_, _) => Change(p => p with { Messaged = !p.Messaged });
        Mute.Click += (_, _) => Change(p => p with { Muted = !p.Muted });
        Schedule.Click += (_, _) =>
        {
            DateTimeOffset? time = null;
            if (!string.IsNullOrWhiteSpace(When.Text))
            {
                if (!DateTime.TryParseExact(When.Text.Trim(), Format, CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out var local) || TimeZoneInfo.Local.IsInvalidTime(local))
                { Reminder.Text = Appearance.Translate("Enter local time as yyyy-MM-dd HH:mm or leave it empty."); return; }
                time = new DateTimeOffset(local);
            }
            Change(p => p with { When = time, Note = Note.Text?.Trim() ?? "", Alert = p.When == time ? p.Alert : 0 });
        };
        Open.Click += (_, _) =>
        {
            if (Rows.SelectedItem is not Listing { CanOpen: true } item) return;
            try { Process.Start(new ProcessStartInfo("https://uexcorp.space/marketplace/item/info/" + item.Slug) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            { owner.Feedback("Could not open the UEX listing."); }
        };
    }

    internal void Attach(MainWindow window)
    {
        owner = window;
        diary = window.ReadDesk<Dictionary<long, Pickup>>("trade");
        if (diary.Count > 0) Mode.SelectedIndex = 1;
        Systems();
    }

    private void Systems()
    {
        SystemFilter.ItemsSource = new[] { Appearance.Translate("All systems") }.Concat(market.Concat(diary.Values.Select(p => p.Item))
            .Select(i => i.SystemName).Where(s => s != "").Distinct().Order()).ToArray();
        SystemFilter.SelectedIndex = 0;
        Refresh();
    }

    private void Refresh()
    {
        var selected = (Rows.SelectedItem as Listing)?.Id;
        Sold.IsEnabled = Sort.IsEnabled = !InDiary;
        var source = InDiary ? diary.Values.OrderBy(p => p.When ?? DateTimeOffset.MaxValue).Select(p => p.Item with
        {
            Appointment = (p.When?.ToLocalTime().ToString("g") ?? "Unscheduled") +
                (p.Messaged ? "   ·   Messaged" : "") + (p.Muted ? "   ·   Muted" : "")
        }) :
            Sort.SelectedIndex == 1 ? market.OrderBy(i => i.Price > 0 ? i.Price : double.MaxValue) : market.OrderByDescending(i => i.Added);
        var results = source.Where(i => (InDiary || Sold.IsChecked == true || !i.Ended) &&
            (SystemFilter.SelectedIndex <= 0 || i.SystemName == SystemFilter.SelectedItem?.ToString()) &&
            (Operation.SelectedIndex <= 0 || i.Op.Equals(Operation.SelectedItem?.ToString(), StringComparison.OrdinalIgnoreCase)) &&
            $"{i.Title} {i.Place} {i.Category} {i.Type} {i.Description}".Matches(Query.Text)).ToArray();
        Summary.Text = $"{results.Length} {Appearance.Translate("shown")}   ·   {diary.Count} {Appearance.Translate("saved")}";
        Hint.Text = InDiary && diary.Count == 0 ? Appearance.Translate("Save a listing to plan a pickup.") : !InDiary && market.Length == 0 ? Appearance.Translate("Load listings to search UEX.") : Appearance.Translate("No results for these filters.");
        Hint.IsVisible = results.Length == 0;
        Rows.ItemsSource = results;
        Rows.SelectedItem = results.FirstOrDefault(x => x.Id == selected) ?? results.FirstOrDefault();
        Show();
    }

    private void Show()
    {
        Scroll.Offset = default;
        Detail.IsVisible = Rows.SelectedItem != null;
        if (Rows.SelectedItem is not Listing item)
        {
            Category.Text = Appearance.Translate("PICKUP DIARY   /   THIS PC");
            Title.Text = Appearance.Translate("Save a listing, track contact and set a pickup reminder.");
            return;
        }
        var p = diary.GetValueOrDefault(item.Id);
        Title.Text = item.Title;
        Category.Text = $"{item.Category}   {item.Type}".ToUpperInvariant();
        Info.Text = item.Terms + (item.Stock > 0 ? $"   ·   {Appearance.Translate("Stock")} {item.Stock}" : "") +
            (item.Quality > 0 ? $"   ·   {Appearance.Translate("Quality")} {item.Quality}" : "") +
            (item.Ended ? "\nEnded" : item.Ends > 0 ? "\nEnds " + OperationData.Stamp(item.Ends) :
                item.Added > 0 ? "\nListed " + OperationData.Stamp(item.Added) : "");
        Seller.Text = item.Place;
        Description.Text = item.Description;
        Save.Content = p == null ? Appearance.Translate("Save to diary") : Appearance.Translate("Remove");
        Contact.Content = p?.Messaged == true ? Appearance.Translate("✓ Messaged") : Appearance.Translate("Mark messaged");
        Open.IsEnabled = item.CanOpen;
        MapPickup.IsVisible = item.Location != "";
        MapAll.IsVisible = InDiary && diary.Count > 1;
        Mute.Content = p?.Muted == true ? Appearance.Translate("Enable alerts") : Appearance.Translate("Mute alerts");
        Mute.IsVisible = Collected.IsVisible = p != null;
        When.Text = p?.When?.ToLocalTime().ToString(Format, CultureInfo.InvariantCulture);
        Note.Text = p?.Note;
        Reminder.Text = p?.Muted == true ? Appearance.Translate("Alerts muted") : p?.When == null ? Appearance.Translate("Only saved on this PC. Message the seller on UEX.") :
            Appearance.Translate("Alerts in this window 15 minutes before pickup and when due.");
    }

    private void Change(Func<Pickup, Pickup?> change)
    {
        if (Rows.SelectedItem is not Listing item) return;
        var updated = change(diary.GetValueOrDefault(item.Id) ?? new(item));
        var next = new Dictionary<long, Pickup>(diary);
        if (updated != null) next[item.Id] = updated; else next.Remove(item.Id);
        if (!owner.Keep("trade", next)) return;
        diary = next;
        Refresh();
    }

    internal void CheckReminder()
    {
        var now = DateTimeOffset.Now;
        foreach (var (id, p) in diary)
        {
            int stage = p.Due(now);
            if (stage <= p.Alert) continue;
            diary[id] = p with { Alert = stage };
            owner.Keep("trade", diary);
            owner.Feedback($"Pickup {(stage == 2 ? "due" : "within 15 minutes")}   ·   {p.Item.Title}   ·   {p.Item.Location}");
            break;
        }
    }
}
