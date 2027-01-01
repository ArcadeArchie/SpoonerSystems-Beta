using Avalonia.Controls;
using Avalonia.Layout;

namespace SpoonerSystems.Desktop;

internal sealed record Loadouts
{
    public string Ship { get; init; } = "Prospector";
    public Dictionary<string, LaserFit[]> Fits { get; init; } = [];
}

public sealed partial class LaserView : UserControl
{
    private MainWindow owner = null!;
    private Loadouts saved = new();
    private MiningShip ship = MiningShip.Ships[0];
    private LaserFit[] fit = [];
    private MiningShip? detected;
    private LaserPart? SelectedGadget => LaserSolver.Gadgets.ElementAtOrDefault(Gadget.SelectedIndex - 1);

    public LaserView()
    {
        InitializeComponent();
        Ship.ItemsSource = MiningShip.Ships;
        Gadget.ItemsSource = new[] { Appearance.Translate("No gadget") }.Concat(LaserSolver.Gadgets.Select(x => x.Name)).ToArray();
        Gadget.SelectedIndex = 0;
        Ship.SelectionChanged += (_, _) =>
        {
            if (Ship.SelectedItem is not MiningShip choice) return;
            ship = choice;
            fit = ship.Fit(saved.Fits.GetValueOrDefault(ship.Name));
            if (owner == null) { RenderSeats(); Solve(); }
            else UpdateFit();
        };
        Stock.Click += (_, _) => { fit = ship.Fit(); UpdateFit(); };
        foreach (var box in new[] { Mass, Resistance, Instability }) box.TextChanged += (_, _) => Solve();
        Adjusted.IsCheckedChanged += (_, _) => Solve();
        Gadget.SelectionChanged += (_, _) => Solve();
    }

    internal void Attach(MainWindow window)
    {
        saved = window.ReadDesk<Loadouts>("mining-lasers");
        if (saved.Fits == null) saved = new();
        Ship.SelectedItem = MiningShip.Ships.FirstOrDefault(x => x.Name == saved.Ship) ?? ship;
        owner = window;
    }

    internal void Detect(Vehicle? vehicle)
    {
        var match = MiningShip.Ships.FirstOrDefault(s =>
            $"{vehicle?.ClassName} {vehicle?.Name}".Contains(s.Name, StringComparison.OrdinalIgnoreCase));
        if (detected == match) return;
        detected = match;
        Detection.Text = match == null ? "" : $"{Appearance.Translate("Detected")} {match.Name}. {Appearance.Translate("Check the fitted heads and modules manually.")}";
        if (match != null) Ship.SelectedItem = match;
    }

    private void UpdateFit(bool render = true)
    {
        saved = saved with { Ship = ship.Name };
        saved.Fits[ship.Name] = fit;
        owner.Keep("mining-lasers", saved);
        if (render) RenderSeats();
        Solve();
    }

    private static TextBlock Hint(string text) => new() { Text = text, Classes = { "muted" }, FontSize = 12 };
    private void RenderSeats()
    {
        Seats.Children.Clear();
        foreach (var i in Enumerable.Range(0, fit.Length))
        {
            var head = LaserSolver.Heads.First(h => h.Name == fit[i].Head);
            var stack = new StackPanel { Spacing = 6 };
            var enabled = new CheckBox { Content = ship.Seats[i] + Appearance.Translate(" laser"), IsChecked = fit[i].Enabled };
            enabled.IsCheckedChanged += (_, _) =>
            {
                fit[i] = fit[i] with { Enabled = enabled.IsChecked == true };
                UpdateFit(false);
            };
            var heads = new ComboBox { ItemsSource = LaserSolver.Heads.Where(h => ship.Sizes.Contains(h.Size.ToString())).ToArray(),
                SelectedItem = head, HorizontalAlignment = HorizontalAlignment.Stretch };
            heads.SelectionChanged += (_, _) =>
            {
                if (heads.SelectedItem is not LaserPart choice) return;
                fit[i] = fit[i] with { Head = choice.Name };
                fit = ship.Fit(fit);
                UpdateFit();
            };
            stack.Children.Add(enabled);
            stack.Children.Add(heads);
            stack.Children.Add(Hint($"{head.Power:N0} {Appearance.Translate("power")}   ·   {head.Min}% {Appearance.Translate("minimum")}   ·   {Appearance.Translate("Full range")} {head.Full}\n{head.Stats}"));
            foreach (int j in Enumerable.Range(0, head.Slots))
            {
                var options = new[] { $"Empty module {j + 1}" }.Concat(LaserSolver.Modules.Select(m => m.Name)).ToArray();
                var module = new ComboBox { ItemsSource = options, HorizontalAlignment = HorizontalAlignment.Stretch,
                    SelectedIndex = Math.Max(0, Array.IndexOf(options, fit[i].Modules[j])) };
                var info = Hint(LaserSolver.Modules.ElementAtOrDefault(module.SelectedIndex - 1)?.Stats ?? "");
                info.IsVisible = info.Text != "";
                module.SelectionChanged += (_, _) =>
                {
                    var part = LaserSolver.Modules.ElementAtOrDefault(module.SelectedIndex - 1);
                    fit[i].Modules[j] = part?.Name ?? "";
                    info.Text = part?.Stats ?? "";
                    info.IsVisible = part != null;
                    UpdateFit(false);
                };
                stack.Children.Add(module);
                stack.Children.Add(info);
            }
            Seats.Children.Add(stack);
        }
    }

    // The operator may have kept a different rock in the manual calculator.
    internal BreakResult SolveScan(Scanning.RockReader.Rock rock) =>
        LaserSolver.Solve(ship,fit,rock.mass,rock.res,rock.side != 0,SelectedGadget);

    private void Solve()
    {
        var gadget = SelectedGadget;
        GadgetStats.Text = gadget?.Stats;
        GadgetStats.IsVisible = gadget != null;
        Gauge.IsVisible = false;
        Power.Text = "";
        if (!MiningData.Number(Mass.Text, 9999999, out double mass) || mass <= 0 ||
            !MiningData.Number(Resistance.Text, 100, out double resistance) ||
            !MiningData.Number(string.IsNullOrWhiteSpace(Instability.Text) ? "0" : Instability.Text, 99999, out double instability))
        {
            Verdict.Text = Appearance.Translate("Awaiting scan");
            Advice.Text = Appearance.Translate("Enter positive mass and resistance from 0 to 100. Instability is optional.");
            return;
        }
        var result = LaserSolver.Solve(ship, fit, mass, resistance, Adjusted.IsChecked == true, gadget);
        Verdict.Text = result.Verdict;
        Gauge.IsVisible = result.Setting.HasValue;
        Gauge.Value = result.Setting ?? 0;
        Advice.Text = result.Advice;
        var lines = new List<string> { $"Base resistance {result.Resistance:0.#}%   ·   Need {result.Need:N0} power" };
        if (Adjusted.IsChecked == true) lines.Add("Corrected using the first enabled head.");
        if (!string.IsNullOrWhiteSpace(Instability.Text))
            lines.Add($"Instability {instability * (1 + (gadget?.Inst ?? 0) / 100):0.#}" +
                (instability > 400 && gadget == null ? "   ·   Consider BoreMax" : ""));
        foreach (var laser in result.Lasers)
            lines.Add($"{laser.Seat}   ·   {laser.Power:N0} power   ·   " +
                (laser.Power > 0 ? $"{laser.Throttle:0.#}% to hold alone" : "No power through"));
        Power.Text = string.Join("\n", lines);
    }
}
