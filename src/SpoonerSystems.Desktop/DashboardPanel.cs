using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace SpoonerSystems.Desktop;

// Keep controls (and pointer focus) alive while the telemetry snapshot changes.
internal sealed class DashboardPanel : Grid
{
    internal static readonly Dictionary<string, string> Screens = new()
    {
        ["self"] = "Self status", ["power"] = "Power", ["config"] = "Configuration", ["weapons"] = "Weapons",
        ["ifcs"] = "IFCS", ["shields"] = "Shields", ["diag"] = "Diagnostics", ["target"] = "Target",
        ["scan"] = "Sightings", ["comms"] = "Comms",
        ["hull3d"] = "Ship hologram", ["pilot3d"] = "Pilot hologram",
        ["landing"] = "Landing", ["flight"] = "Flight", ["quantum"] = "Quantum",
        ["threat"] = "Warnings", ["controls"] = "Controls", ["drive"] = "Ground",
        ["vitals"] = "Vitals", ["environment"] = "Environment", ["personal"] = "Pilot",
        ["kit"] = "Equipment", ["jobs"] = "Contracts", ["events"] = "Activity"
    };
    internal static readonly string[] Defaults = ["self", "power", "config", "weapons"];
    internal string Screen { get; private set; }
    internal ComboBox? Picker { get; }
    private readonly StackPanel body = new() { Spacing = 3, Margin = new Thickness(0, 0, 9, 0) };
    private readonly ScrollViewer scroll = new();
    private readonly TextBlock headline = new() { FontSize = 22, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly List<Row> lines = [];
    private readonly List<Button> actions = [];
    private readonly List<TextBlock> lights = [];
    private readonly InstrumentGraphic? graphic;
    private readonly InstrumentBoard board;
    private readonly string id;
    private bool syncing;
    internal HologramView? Hologram { get; private set; }
    private ShipHeading? heading;

    private sealed class ShipHeading : Grid
    {
        private readonly Compass dial = new();
        private readonly TextBlock bearing = new() { Foreground = DashboardTheme.Cyan, FontSize = 19, FontWeight = FontWeight.SemiBold };
        private readonly TextBlock mode = new() { FontSize = 12 };
        private readonly TextBlock secondary = new() { FontSize = 12 };

        internal ShipHeading()
        {
            IsHitTestVisible = false;
            foreach (var item in new Control[] { bearing, dial, mode, secondary })
            {
                if (item is TextBlock label)
                {
                    label.TextAlignment = TextAlignment.Center;
                    label.TextTrimming = TextTrimming.CharacterEllipsis;
                }
                Children.Add(item);
            }
        }

        internal void Position(bool overlay)
        {
            RowDefinitions = overlay ? new("*") : new("Auto,*,Auto,Auto");
            RowSpacing = overlay ? 0 : 2;
            foreach (var item in Children)
            {
                SetRow(item, overlay ? 0 : Children.IndexOf(item));
                if (item is not TextBlock label) continue;
                label.HorizontalAlignment = !overlay ? HorizontalAlignment.Stretch :
                    item == secondary ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                label.VerticalAlignment = item == bearing ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                label.Margin = overlay ? new Thickness(4) : default;
            }
        }

        internal void ShowHeading(Readings data, bool overlay)
        {
            bearing.Text = data.Bearing;
            dial.Heading = data.Heading;
            dial.Ground = data.Ground;
            if (overlay) dial.ShowRings(data.Faces);
            else dial.ClearRings();
            mode.Text = data.Mode;
            secondary.Text = data.SecondaryLabel + " " + data.SecondaryValue;
        }
    }

    private void UpdateHeading(Readings data, bool overlay)
    {
        if (Hologram != null) Hologram.Canvas.FitDial = overlay;
        if (Screen == "hull3d" && heading == null)
        {
            heading = new ShipHeading();
            ColumnDefinitions = new("*,2*");
            ColumnDefinitions[0].MaxWidth = 128;
            ColumnSpacing = 6;
            SetColumnSpan(Children[0], 2);
            SetColumn(scroll, 1);
        }
        if (heading == null) return;
        bool show = Screen == "hull3d";
        Grid host = overlay ? Hologram! : this;
        if (heading.Parent != host || heading.IsVisible != show)
        {
            if (heading.Parent is Grid previous) previous.Children.Remove(heading);
            heading.Position(overlay);
            SetRow(heading, overlay ? 0 : 1);
            host.Children.Add(heading);
            heading.IsVisible = show;
            ColumnDefinitions[0].Width = show && !overlay ? GridLength.Star : new GridLength(0);
            ColumnSpacing = show && !overlay ? 6 : 0;
        }
        if (show) heading.ShowHeading(data, overlay);
    }

    internal static IBrush ColorFor(Tone tone) => tone switch
    {
        Tone.Good => DashboardTheme.Green, Tone.Caution => DashboardTheme.Amber,
        Tone.Danger => DashboardTheme.Red, _ => DashboardTheme.Text
    };

    internal DashboardPanel(string id, InstrumentBoard board, double graphicHeight = 82)
    {
        this.id = id;
        this.board = board;
        Screen = id;
        if (id == "strip")
        {
            var strip = new UniformGrid { Rows = 1, Columns = 10 };
            for (int i = 0; i < 10; i++)
            {
                var label = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, FontSize = 13, FontWeight = FontWeight.Bold };
                lights.Add(label);
                strip.Children.Add(label);
            }
            Children.Add(strip);
            return;
        }
        RowDefinitions = new("Auto,*");
        RowSpacing = 8;
        if (id.StartsWith("mfd"))
        {
            int index = id[^1] - '1';
            Screen = Defaults[index];
            Picker = new ComboBox
            {
                ItemsSource = Screens.Values.Select(name => $"{index + 1}   /   {Appearance.Translate(name)}").ToArray(),
                SelectedIndex = index, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13
            };
            Picker.SelectionChanged += (_, _) =>
            {
                if (syncing || Picker.SelectedIndex < 0) return;
                board.Owner?.SelectScreen(index, Screens.Keys.ElementAt(Picker.SelectedIndex));
            };
            Children.Add(Picker);
        }
        else Children.Add(new InstrumentTitle { Instrument = id });
        SetRow(scroll, 1);
        Children.Add(scroll);
        scroll.Content = body;
        body.Children.Add(headline);
        if (id is "drive" or "landing" or "shields" || Picker != null)
        {
            graphic = new InstrumentGraphic { Height = graphicHeight };
            body.Children.Add(graphic);
        }
    }

    private Button Command(string text, string action)
    {
        var b = new Button
        {
            Content = text, Tag = action, FontSize = 12, Padding = new Thickness(7, 4),
            MinHeight = 26, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
        };
        b.Click += async (_, _) =>
        {
            if (board.Owner != null && b.Tag is string command) await board.Owner.SendInstrument(command);
        };
        actions.Add(b);
        return b;
    }

    private sealed record Row(TextBlock Label, TextBlock Value, ProgressBar? Level, Button? Button);

    private Row AddLine(InstrumentLine line)
    {
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6, MinHeight = 18 };
        var label = new TextBlock { Classes = { "muted" }, FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2 };
        var value = new TextBlock
        {
            FontFamily = DashboardTheme.Mono, FontSize = 12, TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 124, TextWrapping = TextWrapping.Wrap, MaxLines = 2
        };
        row.Children.Add(label);
        Button? button = null;
        if (line.Action != null)
        {
            button = Command("", line.Action);
            button.Content = value;
            button.MinWidth = 65;
        }
        Control control = (Control?)button ?? value;
        SetColumn(control, 1);
        row.Children.Add(control);
        body.Children.Add(row);
        ProgressBar? bar = null;
        if (line.Level != null)
        {
            bar = new ProgressBar { Height = 5, Margin = new Thickness(0, -2, 0, 0) };
            body.Children.Add(bar);
        }
        if (Screen == "power" && line.Action is "v_power_toggle_thrusters" or "v_power_toggle_shields" or "v_power_toggle_weapons")
        {
            string target = line.Action == "v_power_toggle_thrusters" ? "engine" : line.Action["v_power_toggle_".Length..];
            var group = new UniformGrid { Rows = 1, Columns = 3 };
            foreach (var (title, suffix) in new[] { ("−", "decrease"), ("+", "increase"), ("MAX", "max") })
            {
                var command = Command(title, $"v_engineering_assignment_{target}_{suffix}");
                command.Margin = new Thickness(1, 0);
                group.Children.Add(command);
            }
            body.Children.Add(group);
        }
        return new(label, value, bar, button);
    }

    private void ClearLines()
    {
        int keep = graphic == null ? 1 : 2;
        while (body.Children.Count > keep) body.Children.RemoveAt(body.Children.Count - 1);
        actions.Clear();
        lines.Clear();
    }

    internal void Update(Readings data, MainWindow owner)
    {
        if (id == "strip")
        {
            var alerts = data.Alerts;
            for (int i = 0; i < alerts.Length; i++)
            {
                lights[i].Text = alerts[i].Label;
                lights[i].Foreground = ColorFor(alerts[i].Tone);
                lights[i].Opacity = alerts[i].Tone == Tone.Normal ? .42 : 1;
                ToolTip.SetTip(lights[i], alerts[i].Value);
            }
            return;
        }
        if (Picker != null)
        {
            string current = owner.MfdSlots[id[^1] - '1'];
            if (current != Screen)
            {
                Screen = current;
                ClearLines();
                scroll.Offset = default;
            }
            syncing = true;
            Picker.SelectedIndex = Screens.Keys.ToList().IndexOf(current);
            syncing = false;
        }
        if (!owner.Shell.Lite && Screen is ("hull3d" or "pilot3d"))
        {
            if (Hologram == null)
            {
                Hologram = new();
                SetRow(Hologram, 1);
                Children.Add(Hologram);
            }
            UpdateHeading(data, Screen == "hull3d");
            if (heading != null) SetColumn(Hologram, 1);
            scroll.IsVisible = false;
            Hologram.IsVisible = true;
            Hologram.Update(Screen == "pilot3d", data.Frame);
            return;
        }
        UpdateHeading(data, false);
        if (Hologram?.IsVisible == true)
        {
            Hologram.Stop();
            Hologram.IsVisible = false;
            scroll.IsVisible = true;
        }
        var card = data.Instrument(Screen switch { "hull3d" => "self", "pilot3d" => "kit", _ => Screen });
        headline.Text = card.Headline;
        headline.Foreground = ColorFor(card.Tone);
        ToolTip.SetTip(headline, card.Headline);
        if (graphic != null) graphic.Show(Screen, data);
        var entries = card.Lines.Length == 0 ? new[] { new InstrumentLine("No recent data", "") } : card.Lines;
        if (lines.Count != entries.Length || entries.Where((e, i) => (e.Level != null) != (lines[i].Level != null)
            || (e.Action != null) != (lines[i].Button != null)).Any())
        {
            ClearLines();
            foreach (var line in entries) lines.Add(AddLine(line));
        }
        for (int i = 0; i < lines.Count; i++)
        {
            var (label, value, bar, button) = lines[i];
            var e = entries[i];
            label.Text = Appearance.Translate(e.Label);
            ToolTip.SetTip(label, label.Text);
            value.Text = e.Value;
            ToolTip.SetTip(value, e.Value);
            value.Foreground = ColorFor(e.Tone);
            if (bar != null)
            {
                bar.Value = Math.Clamp(e.Level ?? 0, 0, 100);
                bar.Foreground = e.Tone == Tone.Normal ? DashboardTheme.Teal : ColorFor(e.Tone);
            }
            if (button != null) button.Tag = e.Action;
        }
        EnableCommands(owner);
    }

    internal void EnableCommands(MainWindow owner)
    {
        foreach (var button in actions)
        {
            var binding = owner.InstrumentBinding((string)button.Tag!);
            button.IsEnabled = owner.InstrumentsEnabled && binding != null;
            ToolTip.SetTip(button, binding == null ? "Action unavailable" : binding.Label + " · " + ActionRow.Format(binding.Keys));
        }
    }
}
