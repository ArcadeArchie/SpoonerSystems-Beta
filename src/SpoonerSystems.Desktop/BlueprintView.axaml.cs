using System.Net.Http.Json;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;

namespace SpoonerSystems.Desktop;

internal sealed record RecipeRow(Recipe Item, string Info)
{
    public string Name => Item.Name;
}

public sealed partial class BlueprintView : UserControl
{
    private MainWindow owner = null!;
    private BlueprintCatalog? catalog;
    private BlueprintState state = new();
    private HashSet<string> receipts = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> rewards = new(StringComparer.OrdinalIgnoreCase);
    private bool busy, connected;
    private long retryAt;
    private Recipe? Current => (Rows.SelectedItem as RecipeRow)?.Item;
    private bool Shopping => Mode.SelectedIndex == 3;
    private static string Normalize(string text) => text.Trim().Replace('\u00a0', ' ');
    private string SyncStatus => $"{receipts.Count} logged {(receipts.Count == 1 ? "receipt" : "receipts")}   ·   Synced";

    public BlueprintView()
    {
        InitializeComponent();
        Mode.ItemTemplate = Appearance.LocalizedChoice;
        Mode.ItemsSource = new[] { "Blueprints", "Wikelo", "Hunt list", "Shopping list", "Contract rewards" };
        Ownership.ItemTemplate = Appearance.LocalizedChoice;
        Ownership.ItemsSource = new[] { "Any status", "Owned", "Missing" };
        Mode.SelectedIndex = Ownership.SelectedIndex = 0;
        Mode.SelectionChanged += (_, _) => { Query.Text = ""; Ownership.SelectedIndex = 0; Categories(); };
        KindFilter.SelectionChanged += (_,_)=>Refresh();
        SizeFilter.SelectionChanged += (_,_)=>Refresh();
        Quality.ValueChanged += (_,_)=>UpdateQuality();
        Category.SelectionChanged += (_, _) => Refresh();
        Ownership.SelectionChanged += (_, _) => Refresh();
        Query.TextChanged += (_, _) => Refresh();
        Rows.SelectionChanged += (_, _) => Show();
        Materials.SelectionChanged += (_, _) => Show();
        FindOre.Click += (_, _) =>
        {
            if (Materials.SelectedItem is not Material material) return;
            owner.MiningPage.IsSelected = true;
            owner.Mining.Find(material.Name);
        };
        FindMaterial.Click += (_, _) =>
        {
            if (Materials.SelectedItem is not Material material) return;
            owner.CargoPage.IsSelected = true;
            owner.Cargo.FindMaterial(material.Name);
        };
        Reload.Click += (_, _) => Sync(0, true);
        Hunt.Click += (_, _) =>
        {
            if (Current is { } item) Edit(new { hunt = item.Key, on = !state.Hunt.Contains(item.Key) });
        };
        Owned.Click += (_, _) =>
        {
            if (Current is { } item) Edit(new { got = item.Key, on = !state.Owned(item, receipts) });
        };
        Up.Click += (_, _) => Move(-1);
        Down.Click += (_, _) => Move(1);
        StandingToggle.Click += (_, _) => StandingPanel.IsVisible = !StandingPanel.IsVisible;
        Scope.SelectionChanged += (_, _) => LoadRank();
        SetRank.Click += (_, _) =>
        {
            if (Scope.SelectedItem is Standing scope && Rank.SelectedIndex >= 0)
                Edit(new { rank = scope.Key, n = Rank.SelectedIndex == 0 ? (int?)null : Rank.SelectedIndex - 1 });
        };
    }

    internal void Attach(MainWindow window) => owner = window;
    internal event Action? ProgressChanged;
    internal IEnumerable<(Recipe Recipe, int Part, Material Material)> Outstanding =>
        catalog?.Outstanding(state) ?? [];
    internal bool CanEdit => connected && !busy;
    internal void CompleteSlot(string key, int index) => Edit(new { tick = key, part = index, on = true });
    internal void Find(IEnumerable<string> names)
    {
        rewards = names.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Mode.SelectedIndex = 4;
        Query.Text = "";
        Ownership.SelectedIndex = Category.SelectedIndex = 0;
        Refresh();
    }

    private void Move(int delta)
    {
        if (Current is { } item) Edit(new { move = item.Key, to = Array.IndexOf(state.Hunt, item.Key) + delta });
    }

    private void LoadRank()
    {
        if (Scope.SelectedItem is not Standing scope) return;
        Rank.ItemsSource = new[] { Appearance.Translate("Unknown") }.Concat(scope.Ranks).ToArray();
        Rank.SelectedIndex = state.Ranks.GetValueOrDefault(scope.Key, -1) + 1;
    }

    private void Busy(bool value)
    {
        busy = value;
        Reload.IsEnabled = !value;
        SetRank.IsEnabled = Actions.IsEnabled = Parts.IsEnabled = connected && !value;
        ProgressChanged?.Invoke();
    }

    private void ReadState(JsonElement data)
    {
        state = data.Field("s").ValueKind == JsonValueKind.Object ?
            data.Field("s").Deserialize<BlueprintState>(JsonSerializerOptions.Web) ?? new() : new();
        connected = true;
        LoadRank();
        Refresh();
        Status.Text = SyncStatus;
    }

    internal async void Sync(long stamp, bool force = false)
    {
        if (busy || owner.Stop.IsCancellationRequested || !force && (connected && stamp <= state.T || Environment.TickCount64 < retryAt)) return;
        Busy(true);
        try
        {
            if (catalog == null)
            {
                Status.Text = Appearance.Translate("Opening catalogue…");
                catalog = await Task.Run(() => new BlueprintCatalog());
                owner.Stop.ThrowIfCancellationRequested();
                Scope.ItemsSource = catalog.Scopes.OrderBy(s => s.Name).ToArray();
                Scope.SelectedIndex = 0;
                Categories();
            }
            if (owner.Feeds.BaseAddress == null) { Status.Text = Appearance.Translate("Offline catalogue"); return; }
            var data = await owner.Feeds.GetFromJsonAsync<JsonElement>("api/bpkeep", owner.Stop);
            owner.Stop.ThrowIfCancellationRequested();
            ReadState(data);
            if (force || receipts.Count == 0)
            {
                var history = await owner.Feeds.GetFromJsonAsync<JsonElement>("api/blueprints/got", owner.Stop);
                receipts = history.Rows("got").Select(r => Normalize(r[0].ToString())).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Status.Text = SyncStatus;
                Refresh();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or HttpRequestException or OperationCanceledException)
        {
            retryAt = Environment.TickCount64 + 5000;
            Status.Text = catalog == null ? Appearance.Translate("Catalogue unavailable.") : Appearance.Translate("Could not sync progress. Refresh to retry.");
        }
        finally { Busy(false); }
    }

    private async void Edit(object edit)
    {
        if (busy || !connected || owner.Stop.IsCancellationRequested) return;
        Busy(true);
        try
        {
            using var response = await owner.Feeds.PostAsJsonAsync("api/desktop/blueprints/edit", edit, owner.Stop);
            response.EnsureSuccessStatusCode();
            ReadState(await response.Content.ReadFromJsonAsync<JsonElement>(owner.Stop));
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or OperationCanceledException)
        {
            Status.Text = Appearance.Translate("Save unconfirmed. Refresh to retry.");
            Show();
        }
        finally { Busy(false); }
    }

    private IEnumerable<Recipe> Items() => Mode.SelectedIndex switch
    {
        2 or 3 => catalog!.Hunt(state),
        4 => catalog!.Items.Values.Where(i => rewards.Contains(Normalize(i.Name))),
        _ => catalog!.Items.Values.Where(i => i.Trade == (Mode.SelectedIndex == 1))
    };

    private void Categories()
    {
        if (catalog == null) return;
        Category.ItemsSource = new[] { Appearance.Translate("All categories") }.Concat(Items().Select(x => x.Category).Distinct().Order()).ToArray();
        Category.SelectedIndex = 0;
        KindFilter.IsVisible = SizeFilter.IsVisible = Mode.SelectedIndex==0;
        KindFilter.ItemsSource = new[] { Appearance.Translate("All types") }.Concat(Items().Select(x=>x.Data.Str("ty")).Where(x=>x!="").Distinct().Order()).ToArray();
        SizeFilter.ItemsSource = new[] { Appearance.Translate("All sizes") }.Concat(Items().Select(x=>x.Data.Str("s")).Where(x=>x!="").Distinct().Order()).ToArray();
        KindFilter.SelectedIndex=SizeFilter.SelectedIndex=0;
        Ownership.IsEnabled = Category.IsEnabled = !Shopping;
        Refresh();
    }

    private void Refresh()
    {
        if (catalog == null) return;
        Rows.IsVisible = !Shopping;
        Materials.IsVisible = Shopping;
        Query.PlaceholderText = Shopping ? Appearance.Translate("Find a material") : Appearance.Translate("Search by name, maker or material");
        if (Shopping)
        {
            var old = Materials.SelectedItem as Material;
            var list = catalog.Shopping(state).Where(x => x.Name.Matches(Query.Text)).ToArray();
            Materials.ItemsSource = list;
            Materials.SelectedItem = list.FirstOrDefault(x => x.Name == old?.Name && x.Scu == old.Scu) ?? list.FirstOrDefault();
            Summary.Text = $"{list.Length} {(list.Length == 1 ? Appearance.Translate("material") : Appearance.Translate("materials"))}   ·   {state.Hunt.Length} {Appearance.Translate("on hunt list")}";
            Empty.IsVisible = list.Length == 0;
            Empty.Text = state.Hunt.Length == 0 ? Appearance.Translate("Add blueprints or Wikelo trades to your hunt list.") : Appearance.Translate("No outstanding materials match.");
            Show();
            return;
        }
        var key = Current?.Key;
        var rows = Items().Where(x => (Category.SelectedIndex <= 0 || Category.SelectedItem?.ToString() == x.Category)
            && (KindFilter.SelectedIndex<=0 || x.Data.Str("ty")==KindFilter.SelectedItem?.ToString())
            && (SizeFilter.SelectedIndex<=0 || x.Data.Str("s")==SizeFilter.SelectedItem?.ToString())
            && (Ownership.SelectedIndex <= 0 || state.Owned(x, receipts) == (Ownership.SelectedIndex == 1)) && x.Search.Matches(Query.Text));
        if (Mode.SelectedIndex is not (2 or 3)) rows = rows.OrderBy(x => x.Name);
        var results = rows.Select(x =>
        {
            bool owned = state.Owned(x, receipts);
            string label = owned ? x.Trade ? "Traded" : "Owned" : "Missing";
            string hunt = state.Hunt.Contains(x.Key) ? $"   ·   Hunt {x.Parts.Where((_, i) => state.Done(x.Key, i)).Count()}/{x.Parts.Length}" : "";
            return new RecipeRow(x, $"{x.Category}   ·   {label}{hunt}");
        }).ToArray();
        Summary.Text = $"{results.Length} {Appearance.Translate("shown")}   ·   {state.Hunt.Length} {Appearance.Translate("on hunt list")}";
        Rows.ItemsSource = results;
        Rows.SelectedItem = results.FirstOrDefault(x => x.Item.Key == key) ?? results.FirstOrDefault();
        Empty.Text = Mode.SelectedIndex switch
        {
            2 or 3 => Appearance.Translate("Add blueprints or Wikelo trades to your hunt list."),
            4 => Appearance.Translate("Open a blueprint reward from Contracts."),
            _ => Appearance.Translate("No matches for these filters.")
        };
        Empty.IsVisible = results.Length == 0;
        Show();
    }

    private void UpdateQuality()
    {
        if(Current is not { } recipe || !QualityPanel.IsVisible) return;
        QualityTitle.Text=Appearance.Translate("Quality of your materials")+"    "+Quality.Value.ToString("0");
        QualityEffects.Text=BlueprintCatalog.QualityEffects(recipe.Data,Quality.Value);
    }

    private void Show()
    {
        Scroll.Offset = default;
        QualityPanel.IsVisible=false;
        Parts.Children.Clear();
        Detail.IsVisible = Current != null || Shopping;
        Actions.IsVisible = !Shopping;
        FindMaterial.IsVisible = Shopping && Materials.SelectedItem is Material { Scu: true };
        FindOre.IsVisible = Shopping && Materials.SelectedItem is Material target && MiningCatalog.ForMaterial(target.Name) != null;
        if (Shopping && catalog != null)
        {
            var material = Materials.SelectedItem as Material;
            Title.Text = material?.Label ?? Appearance.Translate("Shopping list");
            Subtitle.Text = Appearance.Translate("Combined across the hunt list. Slots with alternatives use the first listed options.");
            RecipeTitle.Text = material == null ? "" : Appearance.Translate("REQUIRED BY");
            Sources.Text = "";
            Description.Text = Appearance.Translate("Check a box to complete the whole slot. You can undo that in the hunt list.");
            foreach (var (recipe, part, choice) in catalog.Outstanding(state))
            {
                if (choice.Name != material?.Name || choice.Scu != material.Scu) continue;
                var check = new CheckBox { Content = new TextBlock { Text = $"{recipe.Name}\n{recipe.Parts[part].Label}", TextWrapping = TextWrapping.Wrap } };
                check.Click += (_, _) => Edit(new { tick = recipe.Key, part, on = true });
                Parts.Children.Add(check);
            }
            return;
        }
        if (Current is not { } item || catalog == null) return;
        var index = Array.IndexOf(state.Hunt, item.Key);
        QualityPanel.IsVisible=item.Parts.Any(p=>p.Effects!="");
        UpdateQuality();
        Title.Text = item.Name;
        Subtitle.Text = item.Subtitle;
        Hunt.Content = index < 0 ? Appearance.Translate("Add to hunt") : Appearance.Translate("Remove from hunt");
        Owned.Content = state.Owned(item, receipts) ? Appearance.Translate("Mark missing") : item.Trade ? Appearance.Translate("Mark traded") : Appearance.Translate("Mark owned");
        Up.IsVisible = index > 0;
        Down.IsVisible = index >= 0 && index < state.Hunt.Length - 1;
        RecipeTitle.Text = item.Trade ? Appearance.Translate("WIKELO WANTS") : $"{Appearance.Translate("RECIPE")}   /   {item.Data.Str("t")} {Appearance.Translate("SECONDS")}";
        for (int i = 0; i < item.Parts.Length; i++)
        {
            int part = i;
            var ingredient = item.Parts[i];
            var label = new TextBlock { Text = ingredient.Label, TextWrapping = TextWrapping.Wrap };
            if (index >= 0)
            {
                var check = new CheckBox { Content = label, IsChecked = state.Done(item.Key, i) };
                check.Click += (_, _) => Edit(new { tick = item.Key, part, on = check.IsChecked == true });
                Parts.Children.Add(check);
            }
            else Parts.Children.Add(label);
            if (ingredient.Effects != "") Parts.Children.Add(new TextBlock
                { Text = ingredient.Effects, Classes = { "muted" }, FontSize = 12 });
        }
        var sources = string.Join("\n\n", catalog.Sources(item, state));
        Sources.Text = sources == "" && !item.Trade ? Appearance.Translate("No recorded mission source.") : sources;
        Description.Text = item.Description.Replace("~mission(destination|ListAll)", Appearance.Translate("The mission destination"));
    }
}
