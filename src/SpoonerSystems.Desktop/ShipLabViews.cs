using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Text.Json;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

public sealed partial class MainWindow
{
    internal void SetLite(bool enabled)
    {
        Shell.Lite = enabled;
        SaveShell();
        HangarPage.Content = null;
        ShowSnapshot(latest);
    }

    private static TextBlock LabText(string text, bool heading = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = heading ? 19 : 15,
        Foreground = heading ? DashboardTheme.Cyan : DashboardTheme.Text
    };

    private static WrapPanel LabRow(params Control[] controls)
    {
        var row = new WrapPanel();
        foreach (var control in controls)
        {
            control.Margin = new(0,0,10,6);
            control.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(control);
        }
        return row;
    }

    private ComboBox ShipPicker(JsonElement table)
    {
        var choices = ShipLab.Choices(table);
        var id = latest.Live?.Vehicle?.ClassName;
        return new ComboBox { Width = 285, ItemsSource = choices,
            SelectedIndex = Math.Max(0,Array.FindIndex(choices,c => c.Id.Equals(id,StringComparison.OrdinalIgnoreCase))) };
    }

    private Control BuildHangar()
    {
        var ships = ShipPicker(ShipLab.Ships);
        var saved = ReadDesk<Dictionary<string,string>>("hangar");
        var reset = new Button { Content = "Restore stock" };
        var summary = LabText("",true);
        var slots = new StackPanel { Spacing = 5 };
        var model = new HologramView { Height = 245, IsVisible = !Shell.Lite };
        model.Selector.IsVisible = false;
        void Show()
        {
            if (ships.SelectedItem is not ShipChoice ship) return;
            var data = ShipLab.Ships.Field(ship.Id);
            var hull = data.Field("base");
            var parts = new Dictionary<string,JsonElement>();
            if (!Shell.Lite) model.Inspect(ship.Id);
            slots.Children.Clear();
            void Totals()
            {
                double Sum(string field) => parts.Values.Sum(p => p.Field(field).Num());
                summary.Text = $"Hull {hull.Field("hull").Num():N0}   ·   Armor {hull.Field("armor").Num():N0}   ·   Shields {Sum("shield"):N0}   ·   Burst {Sum("burst"):N0} DPS";
            }
            foreach (var slot in data.Rows("slots"))
            {
                var key = ship.Id + "/" + slot.Str("key");
                var items = ShipLab.Compatible(slot);
                var stock = slot.Str("id");
                var choice = items.FirstOrDefault(c => c.Id == saved.GetValueOrDefault(key)) ?? items.FirstOrDefault(c => c.Id == stock);
                var picker = new ComboBox { Width = 250, ItemsSource = items, SelectedItem = choice, PlaceholderText = "Empty" };
                var info = LabText("");
                info.MaxWidth = 340;
                void Describe()
                {
                    if (picker.SelectedItem is not ShipChoice part) return;
                    var item = parts[key] = ShipLab.Items.Field(part.Id);
                    info.Text = string.Join("   ·   ",item.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number &&
                        p.Name is not ("size" or "grade") && p.Value.Num() != 0).Take(6).Select(p => $"{p.Name} {p.Value.Num():0.##}"));
                }
                Describe();
                picker.SelectionChanged += (_,_) =>
                {
                    if (picker.SelectedItem is not ShipChoice part) return;
                    if (part.Id == stock) saved.Remove(key); else saved[key] = part.Id;
                    Keep("hangar",saved);
                    Describe();
                    Totals();
                };
                var title = LabText($"S{slot.Str("size")}  {slot.Str("key").Replace('_',' ')}");
                title.Width = 210;
                slots.Children.Add(LabRow(title,picker,info));
            }
            Totals();
        }
        ships.SelectionChanged += (_,_) => Show();
        reset.Click += (_,_) =>
        {
            if (ships.SelectedItem is not ShipChoice ship) return;
            foreach (var key in saved.Keys.Where(k => k.StartsWith(ship.Id + "/",StringComparison.Ordinal)).ToArray()) saved.Remove(key);
            Keep("hangar",saved);
            Show();
        };
        Show();
        return new ScrollViewer { Content = new StackPanel { Spacing = 10, Children =
        {
            LabRow(LabText("HANGAR",true),ships,reset), summary, model,
            LabText("Plan a loadout locally. Changes are saved per ship and do not equip items in game."), slots
        }}};
    }

    private Control BuildSalvage()
    {
        var ships = ShipPicker(ShipLab.Salvage.Field("ships"));
        var targets = ShipPicker(ShipLab.Wrecks);
        var results = LabText("",true);
        var details = LabText("");
        var heads = new StackPanel { Spacing = 6 };
        var commands = new Button { Content = "Salvage controls →" };
        commands.Click += (_,_) => { deckFavorites.IsChecked = false; deckFilter.Text = "salvage"; DeckPage.IsSelected = true; };
        void Estimate()
        {
            if (ships.SelectedItem is not ShipChoice ship || targets.SelectedItem is not ShipChoice target) return;
            var rig = ShipLab.Rigs[ship.Id];
            var y = ShipLab.Yield(rig,ShipLab.Wrecks.Field(target.Id));
            var status = !y.Fits ? "Too large to fracture" : y.Radius > rig.Disintegrate ? "Fracture first" : "Within fracture limit";
            results.Text = $"{status}   ·   {y.Radius:0.##} m wreck   /   {rig.Fracture:0.##} m limit";
            details.Text = $"Scrape first for about {y.Rmc:N2} SCU of RMC. " +
                (y.Fits ? $"Breaking up adds {y.Low:N2}–{y.High:N2} SCU of construction {rig.Material} for refining." : "") +
                $"\nDepot {rig.Depot} SCU   ·   Hold {rig.Hold} SCU   ·   Up to {Math.Ceiling((y.Rmc+y.High)/rig.Depot)} depot loads";
        }
        void Equipment()
        {
            if (ships.SelectedItem is not ShipChoice ship) return;
            var data = ShipLab.Salvage.Field("ships").Field(ship.Id);
            var buff = data.Field("buff");
            heads.Children.Clear();
            foreach (var head in data.Rows("heads"))
            foreach (var id in head.Rows("mods"))
            {
                var mod = ShipLab.Salvage.Field("mods").Field(id.ToString());
                double Value(string k) => mod.Field(k).Num() * buff.Field(k).Num();
                var stats = mod.Str("kind") == "tractor" ? "Tractor beam" :
                    $"{2*Value("radius"):0.0} m wide   ·   Speed {Value("speed"):0.00}   ·   Keeps {Math.Min(1,Value("eff")):P0}";
                heads.Children.Add(LabText($"{head.Str("side")}   /   {head.Str("head")}   /   {mod.Str("name")}      {stats}"));
            }
            Estimate();
        }
        ships.SelectionChanged += (_,_) => Equipment();
        targets.SelectionChanged += (_,_) => Estimate();
        Equipment();
        return new ScrollViewer { Content = new StackPanel { Spacing = 16, Children =
        {
            LabRow(LabText("SALVAGE SHIP",true),ships,commands), heads,
            LabRow(LabText("WRECK",true),targets), results, details,
            LabText("Estimates assume a whole wreck. The field strength you maintain affects the yield.")
        }}};
    }

    private readonly TextBox deckFilter = new() { PlaceholderText = "Find a control or binding", Width = 270 };
    private readonly WrapPanel deckButtons = new();
    private readonly TextBlock deckStatus = LabText("");
    private readonly CheckBox deckFavorites = new() { Content = "Favorites only" };

    private void RefreshDeck()
    {
        if (DeckPage.Content == null)
        {
            deckFilter.TextChanged += (_,_) => RefreshDeck();
            deckFavorites.IsCheckedChanged += (_,_) => RefreshDeck();
            var header = new StackPanel { Spacing = 6, Children =
                { LabRow(LabText("DECK",true),deckFilter,deckFavorites), deckStatus } };
            DockPanel.SetDock(header,Dock.Top);
            DeckPage.Content = new DockPanel { Children = { header, new ScrollViewer { Content = deckButtons } } };
        }
        deckButtons.Children.Clear();
        deckStatus.Text = Profile == null ? "Choose a profile in Keybinds." : $"{Profile.Build}   ·   Manage favorites in Keybinds.";
        foreach (var action in (Profile?.Actions ?? []).Where(a => DashboardServer.IsDashboardAction(a.Id) &&
            (deckFavorites.IsChecked != true || favorites.Contains(a.Id)) &&
            $"{a.Id} {a.Label} {a.Keys}".Matches(deckFilter.Text)).OrderByDescending(a => favorites.Contains(a.Id)).ThenBy(a => a.Label))
        {
            var button = new Button { Width = 205, MinHeight = 75, Margin = new(4), Content =
                LabText($"{(favorites.Contains(action.Id) ? "★ " : "")}{action.Label}\n{ActionRow.Format(action.Keys)}") };
            button.Click += async (_,_) =>
            {
                if (!CanSend) { deckStatus.Text = "Controls need a running game and an active profile."; return; }
                await TriggerAsync(action);
                deckStatus.Text = KeyStatus.Text;
            };
            deckButtons.Children.Add(button);
        }
        if (Profile != null && deckButtons.Children.Count == 0) deckStatus.Text = "No matching controls.";
    }
}
