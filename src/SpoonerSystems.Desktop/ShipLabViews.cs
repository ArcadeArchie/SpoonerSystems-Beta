using System.Net.Http.Json;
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
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontSize = heading ? 19 : 15,
        Foreground = heading ? DashboardTheme.Cyan : DashboardTheme.Text
    };

    private static WrapPanel LabRow(params Control[] controls)
    {
        var row = new WrapPanel();
        foreach (var control in controls)
        {
            control.Margin = new(0, 0, 10, 6);
            control.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(control);
        }
        return row;
    }

    private ComboBox ShipPicker(JsonElement table)
    {
        var choices = ShipLab.Choices(table);
        var id = latest.Live?.Vehicle?.ClassName;
        return new ComboBox
        {
            Width = 285,
            ItemsSource = choices,
            SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
        };
    }

    private Dictionary<string, string>? fitData;
    private ShipFits Fits => new(fitData ??= ReadDesk<Dictionary<string, string>>("hangar"));
    private void SaveFits() => Keep("hangar", fitData);
    private Action? refreshSalvage, refreshHangar, checkWreck;

    private Control PortControls(string ship, int n, JsonElement slot, JsonElement item, Action changed)
    {
        var panel = new StackPanel();
        foreach (var port in ShipFits.Ports(slot, item))
        {
            var id = Fits.Get(ship, n, port.Key, port.Stock);
            var pick = new ComboBox { Width = 230, ItemsSource = port.Options, SelectedItem = port.Options.FirstOrDefault(c => c.Id == id) };
            var stats = LabText("");
            void Describe()
            {
                if (pick.SelectedItem is not ShipChoice c) return;
                var m = ShipLab.Items.Field(c.Id);
                var buff = ShipLab.Salvage.Field("ships").Field(ship).Field("buff");
                double Metric(string field) => m.Field(field).Num() * buff.Field(field).Num();
                stats.Text = c.Id == "" ? "" : port.Kind switch
                {
                    "smod" => m.Field("tractor").ValueKind == JsonValueKind.True ? Appearance.Translate("Tractor beam") :
                        $"{2 * Metric("radius"):0.0} {Appearance.Translate("m wide")}   ·   {Appearance.Translate("Speed")} {Metric("speed"):0.00}   ·   {Appearance.Translate("Keeps")} {Math.Min(1, Metric("eff")):P0}",
                    "missile" => $"{item.Str("cap")} × {m.Str("hit")} {Appearance.Translate("damage")}   ·   {m.Str("seek")}",
                    _ => $"{Appearance.Translate("Power")} ×{m.Str("mult")}   ·   {Appearance.Translate("Resistance")} {m.Str("resist")}%"
                };
            }
            Describe();
            pick.SelectionChanged += (_, _) =>
            {
                if (pick.SelectedItem is not ShipChoice c) return;
                Fits.Put(ship, n, port.Key, c.Id, port.Stock);
                SaveFits();
                Describe();
                changed();
            };
            panel.Children.Add(LabRow(LabText(Appearance.Translate(port.Kind == "missile" ? "Missiles" : "Module")), pick, stats));
        }
        return panel;
    }

    private Control BuildHangar()
    {
        var ships = ShipPicker(ShipLab.Ships);
        var fit = new ComboBox { ItemTemplate = Appearance.LocalizedChoice, ItemsSource = ShipFits.Names, SelectedIndex = 0, Width = 110 };
        var compare = new ComboBox { ItemTemplate = Appearance.LocalizedChoice, ItemsSource = new string[] { "Factory" }.Concat(ShipFits.Names).ToArray(), SelectedIndex = 0, Width = 120 };
        var against = ShipPicker(ShipLab.Ships);
        var activate = new Button { Content = Appearance.Translate("Set active") };
        var reset = new Button { Content = Appearance.Translate("Restore stock") };
        var shop = new Button { Content = Appearance.Translate("Find blueprints") };
        var summary = LabText("", true);
        var baseline = LabText("");
        var list = LabText("");
        var slots = new StackPanel { Spacing = 6 };
        var model = new HologramView { Height = 230, IsVisible = !Shell.Lite };
        model.Selector.IsVisible = false;
        var shopping = new List<string>();
        string Ship() => ((ShipChoice)ships.SelectedItem!).Id;
        void Totals()
        {
            if (fit.SelectedIndex < 0 || against.SelectedItem is not ShipChoice other) return;
            var stats = Fits.Stats(Ship(), fit.SelectedIndex);
            var hull = ShipLab.Ships.Field(Ship()).Field("base");
            summary.Text = $"{Appearance.Translate("Hull")} {hull.Field("hull").Num():N0}   ·   {Appearance.Translate("Armor")} {hull.Field("armor").Num():N0}\n{stats}";
            baseline.Text = Fits.Stats(other.Id, compare.SelectedIndex - 1).ToString();
            activate.IsEnabled = Fits.Active(Ship()) != fit.SelectedIndex;
            activate.Content = Appearance.Translate(activate.IsEnabled ? "Set active" : "Active fit");
            shopping = stats.Shopping;
            list.Text = shopping.Count == 0 ? Appearance.Translate("Stock") : string.Join("   ·   ", shopping.GroupBy(s => s).Select(g => $"{g.Count()} × {g.Key}"));
            shop.IsEnabled = shopping.Count > 0;
        }
        void Show()
        {
            if (ships.SelectedItem is not ShipChoice ship || fit.SelectedIndex < 0) return;
            var n = fit.SelectedIndex;
            slots.Children.Clear();
            model.Canvas.Pins.Clear();
            if (!Shell.Lite) model.Inspect(ship.Id);
            foreach (var slot in ShipLab.Ships.Field(ship.Id).Rows("slots"))
            {
                var key = slot.Str("key");
                var items = ShipLab.Compatible(slot);
                var pick = new ComboBox { Width = 235, ItemsSource = items, SelectedItem = items.FirstOrDefault(c => c.Id == Fits.Part(ship.Id, n, slot)), PlaceholderText = Appearance.Translate("Empty") };
                var extra = new StackPanel();
                var info = LabText("");
                void Details()
                {
                    var item = ShipLab.Items.Field(Fits.Part(ship.Id, n, slot));
                    extra.Children.Clear();
                    if (item.ValueKind != JsonValueKind.Object) return;
                    info.Text = string.Join("   ·   ", item.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number && p.Value.Num() != 0).Select(p => $"{p.Name} {p.Value.Num():0.##}"));
                    if (item.Rows("fx").Any())
                    {
                        var quality = new NumericUpDown
                        {
                            Minimum = -1,
                            Maximum = 1000,
                            Increment = 1,
                            Width = 120,
                            Value = int.TryParse(Fits.Get(ship.Id, n, key + "/quality"), out var q) ? q : -1
                        };
                        quality.ValueChanged += (_, _) =>
                        {
                            if (quality.Value is not decimal value) return;
                            Fits.Put(ship.Id, n, key + "/quality", ((int)value).ToString(), "-1");
                            SaveFits(); Totals();
                        };
                        extra.Children.Add(LabRow(LabText(Appearance.Translate("Quality") + "  ·  −1 " + Appearance.Translate("Stock")), quality, LabText(string.Join(", ", item.Rows("fx").Select(x => x.Str("material"))))));
                    }
                    extra.Children.Add(PortControls(ship.Id, n, slot, item, Totals));
                }
                Details();
                pick.SelectionChanged += (_, _) =>
                {
                    if (pick.SelectedItem is not ShipChoice part) return;
                    Fits.Clear(ship.Id, n, key);
                    Fits.Put(ship.Id, n, key, part.Id, slot.Str("id"));
                    SaveFits(); Details(); Totals();
                };
                var expander = new Expander
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Header = LabRow(LabText($"S{slot.Str("size")}  {key.Replace('_', ' ')}"), pick),
                    Content = new StackPanel { Children = { info, extra } }
                };
                slots.Children.Add(expander);
                model.Canvas.Pins[key] = () => { expander.IsExpanded = true; expander.BringIntoView(); };
            }
            Totals();
        }
        void SelectShip()
        {
            if (ships.SelectedItem is not ShipChoice ship) return;
            against.SelectedItem = ship;
            if (fit.SelectedIndex == Fits.Active(ship.Id)) Show(); else fit.SelectedIndex = Fits.Active(ship.Id);
        }
        ships.SelectionChanged += (_, _) => SelectShip();
        fit.SelectionChanged += (_, _) => Show();
        compare.SelectionChanged += (_, _) => Totals();
        against.SelectionChanged += (_, _) => Totals();
        activate.Click += (_, _) => { Fits.Activate(Ship(), fit.SelectedIndex); SaveFits(); Totals(); };
        reset.Click += (_, _) => { Fits.Clear(Ship(), fit.SelectedIndex); SaveFits(); Show(); };
        shop.Click += (_, _) => { BlueprintPage.IsVisible = BlueprintPage.IsSelected = true; Recipes.Find(shopping); };
        refreshHangar = Show;
        SelectShip();
        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 8,
                Children ={
            LabRow(LabText(Appearance.Translate("HANGAR"),true),ships,fit,activate,reset),summary,
            LabRow(LabText(Appearance.Translate("Compare with")),against,compare),baseline,model,
            LabRow(LabText(Appearance.Translate("Shopping list"),true),shop),list,LabText(Appearance.Translate("Expand a hardpoint for component details and modules. Plans are local to the dashboard.")),slots
        }
            }
        };
    }
    private Control BuildSalvage()
    {
        var ships = ShipPicker(ShipLab.Salvage.Field("ships"));
        var targets = ShipPicker(ShipLab.Wrecks);
        var results = LabText("", true);
        var details = LabText("");
        var heads = new StackPanel { Spacing = 6 };
        var commands = new Button { Content = Appearance.Translate("Salvage controls →") };
        void Estimate()
        {
            if (ships.SelectedItem is not ShipChoice ship || targets.SelectedItem is not ShipChoice target) return;
            var rig = ShipLab.Rigs[ship.Id];
            var y = ShipLab.Yield(rig, ShipLab.Wrecks.Field(target.Id));
            var status = !y.Fits ? "Too large to fracture" : y.Radius > rig.Disintegrate ? "Fracture first" : "Within fracture limit";
            results.Text = $"{Appearance.Translate(status)}   ·   {y.Radius:0.##} {Appearance.Translate("m wreck")}   /   {rig.Fracture:0.##} {Appearance.Translate("m limit")}";
            details.Text = $"{Appearance.Translate("Scrape first for about")} {y.Rmc:N2} SCU RMC. " +
                (y.Fits ? $"{Appearance.Translate("Breaking up adds")} {y.Low:N2}–{y.High:N2} {Appearance.Translate("SCU of construction")} {rig.Material} {Appearance.Translate("for refining.")}" : "") +
                $"\n{Appearance.Translate("Depot")} {rig.Depot} SCU   ·   {Appearance.Translate("Hold")} {rig.Hold} SCU   ·   {Appearance.Translate("Up to")} {Math.Ceiling((y.Rmc + y.High) / rig.Depot)} {Appearance.Translate("depot loads")}";
        }
        var seat = new ComboBox { ItemTemplate = Appearance.LocalizedChoice, Width = 200 };
        var auto = new CheckBox { Content = Appearance.Translate("Follow salvage contract"), IsChecked = true };
        var hint = LabText("");
        string? lastTarget = null;
        checkWreck = () =>
        {
            var tracked = latest.Live?.Actor?.Contract;
            var id = ShipFits.Target(new[] { tracked?.Title ?? "", tracked?.Objective ?? "" }.Concat(
                (latest.Helper?.Missions ?? []).SelectMany(m => (m.Objectives ?? []).Append(m.Title))));
            if (lastTarget == id || auto.IsChecked != true) return;
            lastTarget = id;
            var target = targets.Items.OfType<ShipChoice>().FirstOrDefault(c => c.Id == id);
            hint.Text = target == null ? "" : $"{Appearance.Translate("Contract target")} · {target.Label}";
            if (target != null) targets.SelectedItem = target;
        };
        auto.IsCheckedChanged += (_, _) => { lastTarget = null; hint.Text = ""; checkWreck(); };
        commands.Click += (_, _) =>
        {
            deckFavorites.IsChecked = false;
            deckFilter.Text = "";
            deckGroup.SelectedItem = seat.SelectedItem;
            DeckPage.IsVisible = DeckPage.IsSelected = true;
        };
        void Equipment()
        {
            if (ships.SelectedItem is not ShipChoice ship) return;
            string[] seats = ship.Id switch
            {
                "argo_moth" => ["Pilot · fracture", "Front · scrape", "Left · scrape", "Right · scrape"],
                "aegs_reclaimer" => ["Co-pilot · fracture", "Drone · fracture", "Left · scrape", "Right · scrape"],
                _ => ["Salvage"]
            };
            var previous = seat.SelectedItem as string;
            seat.ItemsSource = seats;
            seat.SelectedIndex = Math.Max(0, Array.IndexOf(seats, previous));
            heads.Children.Clear();
            var n = Fits.Active(ship.Id);
            heads.Children.Add(LabText($"{Appearance.Translate("Hangar")} · {Appearance.Translate(ShipFits.Names[n])}   /   {Appearance.Translate("edits update the active fit")}", true));
            foreach (var slot in ShipLab.Ships.Field(ship.Id).Rows("slots").Where(x => x.Str("kind") == "shead"))
            {
                heads.Children.Add(LabText(slot.Str("key").Replace('_', ' ').ToUpperInvariant()));
                heads.Children.Add(PortControls(ship.Id, n, slot, ShipLab.Items.Field(slot.Str("id")), () => { }));
            }
            Estimate();
        }
        refreshSalvage = Equipment;
        ships.SelectionChanged += (_, _) => Equipment();
        targets.SelectionChanged += (_, _) => Estimate();
        Equipment();
        checkWreck();
        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
        {
            LabRow(LabText(Appearance.Translate("SALVAGE SHIP"),true),ships,seat,commands), heads,
            LabRow(LabText(Appearance.Translate("WRECK"),true),targets,auto),hint, results, details,
            LabText(Appearance.Translate("Estimates assume a whole wreck. The field strength you maintain affects the yield."))
        }
            }
        };
    }

    private readonly TextBox deckFilter = new() { PlaceholderText = Appearance.Translate("Find a control or binding"), Width = 270 };
    private readonly ComboBox deckGroup = new() { ItemTemplate = Appearance.LocalizedChoice, Width = 195, ItemsSource = new[] { "All", "Ship", "Flight", "Weapons", "Power", "Mining", "Salvage", "Emotes", "Greet", "Happy", "Upset", "Rest", "On foot", "Pilot · fracture", "Co-pilot · fracture", "Drone · fracture", "Front · scrape", "Left · scrape", "Right · scrape" }, SelectedIndex = 0 };
    private readonly CheckBox deckFavorites = new() { Content = Appearance.Translate("Favorites only") };
    private readonly WrapPanel deckButtons = new();
    private readonly TextBlock deckStatus = LabText("");
    private HashSet<string>? pins;
    private readonly List<Action> deckRefreshers = [];

    private static string ControlLabel(string id, string? label)
    {
        if (!string.IsNullOrWhiteSpace(label) && label != id) return label;
        return id switch
        {
            "v_flightready" => "Flight ready",
            "v_lights" => "Lights",
            "v_toggle_landing_system" => "Landing gear",
            "v_vtol_toggle" => "VTOL",
            "mobiglas" or "v_mobiglas" => "mobiGlas",
            _ => id.Replace("emote_", "").Replace("v_", "").Replace('_',' ')
        };
    }

    internal static bool InDeck(string id, string group)
    {
        var category = id switch
        {
            "toggle_flashlight" or "visor_wipe" or "toggleEquipHelmet" => "On foot",
            "emote_wave" or "emote_greet" or "emote_bow" or "emote_salute" or "emote_come" or "emote_point" => "Greet",
            "emote_sleep" or "emote_sit" or "emote_atease" or "emote_attention" or "emote_wait" => "Rest",
            "emote_agree" or "emote_cheer" or "emote_clap" or "emote_dance" or "emote_laugh" or "emote_flex" or "emote_whistle" or "emote_flirt" => "Happy",
            _ when id.StartsWith("emote_") => "Upset",
            _ when id.Contains("salvage") => "Salvage",
            _ when id.Contains("mining") => "Mining",
            _ when id.Contains("power") || id.Contains("engineering") => "Power",
            _ when id.Contains("weapon") => "Weapons",
            _ => "Flight"
        };
        bool foot = id.StartsWith("emote_") || category == "On foot";
        if (group == "Ship") return !foot;
        if (group == "Emotes") return foot;
        if (group.Contains(" · "))
        {
            if (category != "Salvage") return false;
            if (id.EndsWith("_mode") && !id.Contains("gimbal")) return true;
            bool structural = id.Contains("fracture") || id.Contains("disintegrate") || id.Contains("structural");
            if (group.EndsWith("fracture")) return structural;
            return !structural && !id.Contains("spacing") && !id.EndsWith("_left") && !id.EndsWith("_right");
        }
        return group == "All" || group == category;
    }

    private void RefreshDeck()
    {
        if (DeckPage.Content == null)
        {
            pins = ReadDesk<HashSet<string>>("deck");
            var pop = new Button { Content = Appearance.Translate("Pop out group") };
            pop.Click += (_, _) =>
            {
                var group = deckGroup.SelectedItem as string ?? "All";
                var filter = deckFilter.Text;
                var only = deckFavorites.IsChecked == true;
                var buttons = new WrapPanel();
                var status = LabText("");
                DockPanel.SetDock(status, Dock.Top);
                var window = new Window
                {
                    Title = Appearance.Translate("Deck") + " · " + Appearance.Translate(group),
                    Width = 510,
                    Height = 480,
                    Topmost = Topmost,
                    Content = new DockPanel { Margin = new(10), Children = { status, new ScrollViewer { Content = buttons } } }
                };
                void Refresh() => FillDeck(buttons, status, group, filter, only);
                deckRefreshers.Add(Refresh);
                window.Closed += (_, _) => deckRefreshers.Remove(Refresh);
                window.Show(this);
                DesktopWindows.Exclude(window, Shell.Exclude);
                Refresh();
            };
            var header = new StackPanel { Children = { LabRow(deckGroup, deckFilter, deckFavorites, pop), deckStatus } };
            DockPanel.SetDock(header, Dock.Top);
            DeckPage.Content = new DockPanel { Children = { header, new ScrollViewer { Content = deckButtons } } };
            deckFilter.TextChanged += (_, _) => RefreshDeck();
            deckFavorites.IsCheckedChanged += (_, _) => RefreshDeck();
            deckGroup.SelectionChanged += (_, _) => RefreshDeck();
        }
        FillDeck(deckButtons, deckStatus, deckGroup.SelectedItem as string ?? "All", deckFilter.Text, deckFavorites.IsChecked == true);
        foreach (var refresh in deckRefreshers) refresh();
    }
    internal void RefreshDeckProfiles()
    {
        if (DeckPage.IsSelected || deckRefreshers.Count > 0) RefreshDeck();
    }
    private void WireAction(Button button, TextBlock status, string id, string label)
    {
        long confirmUntil = 0;
        button.Click += async (_, _) =>
        {
            if (!CanSend || client.BaseAddress == null) { status.Text = Appearance.Translate("Connect to the game first."); return; }
            if (id is "v_eject" or "v_emergency_exit" or "v_jettison_volatile_cargo")
            {
                if (Environment.TickCount64 > confirmUntil)
                {
                    confirmUntil = Environment.TickCount64 + 3500;
                    status.Text = string.Format(Appearance.Translate("Press {0} again within {1} seconds to confirm."), Appearance.Translate(label), 3.5);
                    return;
                }
                confirmUntil = 0;
            }
            if (Profile?.Actions.FirstOrDefault(x => x.Id == id) is { } binding)
            { await TriggerAsync(binding); status.Text = KeyStatus.Text; return; }
            sendingKeys = true;
            try
            {
                using var response = await client.PostAsJsonAsync("api/action", new { action = id }, Stop);
                var result = await response.Content.ReadFromJsonAsync<JsonElement>(Stop);
                status.Text = result.Field("ok").ValueKind == JsonValueKind.True ? Appearance.Translate("Sent · ") + label : Appearance.Translate("Unavailable · ") + label;
            }
            catch (Exception ex) when (IsRequestError(ex)) { status.Text = Appearance.Translate("Could not confirm action."); }
            finally { sendingKeys = false; }
        };
    }

    private void FillDeck(WrapPanel panel, TextBlock status, string group, string? filter, bool only)
    {
        panel.Children.Clear();
        bool Pinned(string id) => pins!.Contains(id) || favorites.Contains(id);
        foreach (var id in DashboardServer.DeckActions.Where(id => InDeck(id, group) && (!only || Pinned(id))).OrderByDescending(Pinned))
        {
            var action = Profile?.Actions.FirstOrDefault(x => x.Id == id);
            string label = ControlLabel(id, action?.Label);
            if (!$"{id} {label} {action?.Keys}".Matches(filter)) continue;
            var button = new Button { Width = 172, MinHeight = 68, Content = LabText(Appearance.Translate(label) + "\n" + (action == null ? "Game API" : ActionRow.Format(action.Keys))) };
            WireAction(button, status, id, label);
            var pin = new Button { Content = Pinned(id) ? "★" : "☆", IsEnabled = !favorites.Contains(id), MinHeight = 68 };
            ToolTip.SetTip(pin, pin.IsEnabled ? "Pin to Deck" : "Pinned in Keybinds");
            pin.Click += (_, _) =>
            {
                var next = new HashSet<string>(pins!);
                if (!next.Remove(id)) next.Add(id);
                if (Keep("deck", next)) { pins = next; RefreshDeck(); }
            };
            panel.Children.Add(LabRow(button, pin));
        }
        status.Text = $"{Appearance.Translate(group)}   ·   {panel.Children.Count} {Appearance.Translate("controls")}   ·   {Profile?.Build ?? "Game API"}";
    }
}
