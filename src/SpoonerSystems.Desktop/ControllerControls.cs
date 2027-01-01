using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop;

internal sealed class ControllerCapture
{
    private readonly Dictionary<string, ControllerSample> baseline = [];

    internal string? Detect(ControllerSample sample, bool pad, bool axis)
    {
        // XInput supplies standard gamepad names. HID button numbers alone
        // cannot identify the equivalent A/B/X/Y layout on a generic pad.
        if (pad != sample.XInput) return null;
        if (!baseline.TryGetValue(sample.Device, out var initial))
        {
            baseline[sample.Device] = sample with { Buttons = [.. sample.Buttons] };
            if (pad) return null;
            initial = sample with { Buttons = [] };
        }
        var button = sample.Buttons.Except(initial.Buttons).FirstOrDefault();
        initial.Buttons.IntersectWith(sample.Buttons);
        if (!axis && button != null) return button;
        foreach (var (name, value) in sample.Axes)
        {
            if (!initial.Axes.TryGetValue(name, out double start) || Math.Abs(value - start) < .38) continue;
            if (!pad || axis) return name;
            if (name.StartsWith("thumb"))
                return name[..^1] + "_" + (name.EndsWith('x') ? value < 0 ? "left" : "right" : value < 0 ? "down" : "up");
        }
        return axis ? null : button;
    }
}

public sealed partial class MainWindow
{
    private ControllerReader? reader;
    private readonly DispatcherTimer controllerTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private ControllerCapture detector = new();
    private readonly Dictionary<string, ControllerMeter> readings = [];

    private void InitializeControllers()
    {
        controllerTimer.Tick += (_, _) =>
        {
            if (reader == null) return;
            var samples = reader.Read();
            if (stripListening) stripSamples = samples;
            if (recording)
            {
                foreach (var sample in samples)
                    if (detector.Detect(sample, Slot == "gp1", !finding && Selected?.Axis == true) is string name)
                    {
                        Stage(name);
                        if (staged) PendingKey.Text += "  ·  " + sample.Device;
                        break;
                    }
            }
            else if (KeysPage.IsSelected && KeyView.SelectedIndex == 2) DisplaySamples(samples);
        };
        Closing += (_, _) => StopControllers();
        MouseZone.PointerPressed += (_, e) =>
        {
            if (!recording || Slot != "mo1") return;
            var button = e.GetCurrentPoint(MouseZone).Properties.PointerUpdateKind switch
            {
                PointerUpdateKind.LeftButtonPressed => "mouse1", PointerUpdateKind.RightButtonPressed => "mouse2",
                PointerUpdateKind.MiddleButtonPressed => "mouse3", PointerUpdateKind.XButton1Pressed => "mouse4",
                PointerUpdateKind.XButton2Pressed => "mouse5", _ => null
            };
            if (button != null) Stage(button);
            e.Handled = true;
        };
        MouseZone.PointerWheelChanged += (_, e) =>
        {
            if (!recording || Slot != "mo1" || e.Delta.Y == 0) return;
            Stage(e.Delta.Y > 0 ? "mwheel_up" : "mwheel_down");
            e.Handled = true;
        };
    }

    private void StopControllers()
    {
        controllerTimer.Stop();
        reader?.Dispose();
        reader = null;
        readings.Clear();
        ControllerRows.Children.Clear();
    }

    private void MonitorControllers()
    {
        bool needed = KeysPage.IsSelected && (KeyView.SelectedIndex == 2 ||
            recording && (Slot == "gp1" || Slot.StartsWith("js")));
        if (!needed && !stripListening && !calibrating) { if (reader != null) StopControllers(); return; }
        reader ??= new ControllerReader(this);
        controllerTimer.Start();
    }

    internal void DisplaySamples(List<ControllerSample> samples)
    {
        if (samples.Count == 0)
        {
            if (readings.Count == 0 && ControllerRows.Children.Count == 1) return;
            readings.Clear();
            ControllerRows.Children.Clear();
            ControllerRows.Children.Add(new TextBlock { Classes = { "cyan" }, Text = reader?.Listening == true ?
                Appearance.Translate("Waiting for a controller report…") : Appearance.Translate("Raw Input unavailable. Checking XInput gamepads…") });
            return;
        }
        if (readings.Count != samples.Count || samples.Any(s => !readings.TryGetValue(s.Device, out var m) || !m.Matches(s)))
        {
            ControllerRows.Children.Clear();
            readings.Clear();
            foreach (var sample in samples)
            {
                var meter = new ControllerMeter(sample);
                ControllerRows.Children.Add(meter);
                readings.Add(sample.Device, meter);
            }
        }
        foreach (var sample in samples)
        {
            var slots = sample.XInput ? ["gp1"] : Profile?.Devices?.Where(d =>
                !string.IsNullOrEmpty(sample.ProductId) && d.Value.ProductId.Equals(sample.ProductId,StringComparison.OrdinalIgnoreCase))
                .Select(d=>d.Key).ToArray() ?? [];
            if (slots.Length==0 && !sample.XInput && samples.Count(s=>!s.XInput)==1) slots=["js1"];
            readings[sample.Device].Update(sample,Profile?.Catalog,slots);
        }
    }

    private void BeginInputCapture()
    {
        detector = new();
        MouseZone.IsVisible = Slot == "mo1";
        PendingKey.Text = Slot switch
        {
            "kb1" => Appearance.Translate("Press a key combination. Escape cancels."),
            "mo1" => Appearance.Translate("Use the highlighted area. Escape cancels."),
            _ => (Slot == "gp1" ? Appearance.Translate("Use an XInput gamepad. ") : $"{Appearance.Translate("Recording for")} {Slot}. ") +
                (Selected?.Axis == true ? Appearance.Translate("Move an axis.") : Appearance.Translate("Press a button or move a control.")) + Appearance.Translate(" Escape cancels.")
        };
        MonitorControllers();
        if (MouseZone.IsVisible) Dispatcher.UIThread.Post(() => MouseZone.BringIntoView());
    }

    private IEnumerable<string> InputOptions(string slot)
    {
        if (slot == "kb1") return [];
        string[] basic = slot switch
        {
            "mo1" => ["mouse1", "mouse2", "mouse3", "mouse4", "mouse5", "mwheel_up", "mwheel_down", "maxis_x", "maxis_y", "maxis_z"],
            "gp1" => [.. ControllerReader.PadButtons, "thumblx", "thumbly", "thumbrx", "thumbry", "triggerl_btn", "triggerr_btn"],
            _ => ["x", "y", "z", "rotx", "roty", "rotz", "slider1", "slider2", "hat1_up", "hat1_down", "hat1_left",
                "hat1_right", .. Enumerable.Range(1, 128).Select(i => "button" + i)]
        };
        return basic.Concat(VisibleActions.SelectMany(a => a.Inputs ?? []).Where(p => p.Key.StartsWith(slot[..2]))
            .Select(p => p.Value)).Where(s => s != "").Distinct().ToArray();
    }

    private void StageInput(object? sender, RoutedEventArgs e)
    {
        string value = InputName.Text?.Trim().ToLowerInvariant() ?? "";
        if (!Regex.IsMatch(value, @"^[a-z0-9_]{1,24}(?:\+[a-z0-9_]{1,24}){0,3}\z"))
        {
            DiscardEdit();
            PendingKey.Text = Appearance.Translate("Enter an input name such as button2, x or shoulderl+a.");
            return;
        }
        Stage(value);
    }
}
