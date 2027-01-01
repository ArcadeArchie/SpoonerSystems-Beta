using System.Text.Json;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

public sealed partial class MainWindow
{
    internal string[] MfdSlots { get; private set; } = [.. DashboardPanel.Defaults];
    private string? ScreensPath => settingsPath == null ? null : Path.ChangeExtension(settingsPath, "mfd.json");
    private long feedbackUntil;
    private string? lastActivity;

    private void ToggleFollow(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        lastActivity = null;
        ShowSnapshot(latest);
    }

    private bool FollowActivity(Readings data)
    {
        if (Follow.IsChecked != true || draft != null ||
            !(FootPage.IsSelected || FlightPage.IsSelected || GroundPage.IsSelected)) return false;
        if (latest.Live == null) { lastActivity = null; return false; }
        var target = data.Locomotion switch
        {
            "on_foot" or "eva" => FootPage,
            "seated" or null when data.HasVehicle => data.Ground ? GroundPage : FlightPage,
            _ => null
        };
        if (target == null || lastActivity == target.Name) return false;
        lastActivity = target.Name;
        if (target.IsSelected || !target.IsVisible) return false;
        // SelectionChanged repaints the new board using the current snapshot.
        autoSelecting = true;
        try { target.IsSelected = true; }
        finally { autoSelecting = false; }
        return true;
    }

    private string ActiveDashboard => FootPage.IsSelected ? "On Foot" : GroundPage.IsSelected ? "Ground" :
        MfdPage.IsSelected ? "MFD" : CustomPage.IsSelected ? customPage : "Flight";

    private void LoadScreens()
    {
        if (ScreensPath == null || !File.Exists(ScreensPath)) return;
        try
        {
            if (JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(ScreensPath)) is not { Length: 4 } slots) return;
            for (int i = 0; i < slots.Length; i++)
                if (slots[i] != null && DashboardPanel.Screens.ContainsKey(slots[i])) MfdSlots[i] = slots[i];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { Feedback("Could not read the MFD configuration. Using defaults."); }
    }

    internal void SelectScreen(int index, string screen)
    {
        if (MfdSlots[index] != screen && draft == null)
        {
            var next = MfdSlots.ToArray();
            next[index] = screen;
            try
            {
                if (ScreensPath != null) WindowSettings.SaveJson(ScreensPath, next);
                MfdSlots = next;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Feedback("Could not save MFD settings. Check the data folder."); }
        }
        foreach (var board in ActiveBoards()) board.RefreshInstruments();
    }

    internal bool InstrumentsEnabled => CanSend && draft == null && latest.Live?.Vehicle != null &&
        latest.Live.Actor?.Locomotion is not ("on_foot" or "eva");
    internal DesktopBinding? InstrumentBinding(string id) => Profile?.Actions.FirstOrDefault(b => b.Id == id);

    internal async Task SendInstrument(string id)
    {
        if (!InstrumentsEnabled || !DashboardServer.IsDashboardAction(id) || InstrumentBinding(id) is not { } action) return;
        await TriggerAsync(action);
        Feedback(action.Label + "  ·  " + KeyStatus.Text);
    }

    internal void Feedback(string message)
    {
        feedbackUntil = Environment.TickCount64 + 4000;
        Status.Text = message;
    }

    private void UpdateInstrumentHeader(Readings data, bool live)
    {
        bool foot = FootPage.IsSelected;
        VesselName.Text = foot ? data.Pilot == "—" ? Appearance.Translate("On Foot") : data.Pilot : data.Ship;
        var (hint, tone) = foot ? data.SuitStatus :
            data.Warning ?? (!data.HasVehicle ? ("Board a vehicle to receive instrument data.", Tone.Normal) :
            GroundPage.IsSelected && !data.Ground ? ("Showing the current vehicle. No ground vehicle detected.", Tone.Normal) :
            FlightPage.IsSelected && data.Ground ? ("Ground vehicle detected. Open Ground for driving instruments.", Tone.Normal) :
            ($"{data.Mode}   ·   {data.Pilot}   ·   {data.Position}", Tone.Normal));
        if (!live) { hint = data.Diagnostic; tone = Tone.Normal; }
        FlightHint.Foreground = tone == Tone.Normal ? DashboardTheme.Dim : DashboardPanel.ColorFor(tone);
        FlightHint.Text = hint;
        Avalonia.Controls.ToolTip.SetTip(FlightHint, FlightHint.Text);
    }

}
