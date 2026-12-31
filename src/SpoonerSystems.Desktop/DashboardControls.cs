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
        if (Follow.IsChecked != true || preview || draft != null ||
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
        target.IsSelected = true;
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
        Demo.Content = preview ? Appearance.Translate("EXIT PREVIEW") : foot ? Appearance.Translate("PREVIEW SUIT") : GroundPage.IsSelected ? Appearance.Translate("PREVIEW ROVER") :
            MfdPage.IsSelected ? Appearance.Translate("PREVIEW MFD") : Appearance.Translate("PREVIEW FLIGHT");
        var (hint, tone) = foot ? data.SuitStatus :
            data.Warning ?? (!data.HasVehicle ? ("Board a vehicle to receive instrument data.", Tone.Normal) :
            GroundPage.IsSelected && !data.Ground ? ("Showing the current vehicle. No ground vehicle detected.", Tone.Normal) :
            FlightPage.IsSelected && data.Ground ? ("Ground vehicle detected. Open Ground for driving instruments.", Tone.Normal) :
            ($"{data.Mode}   ·   {data.Pilot}   ·   {data.Position}", Tone.Normal));
        if (!preview && !live) { hint = data.Diagnostic; tone = Tone.Normal; }
        FlightHint.Foreground = tone == Tone.Normal ? DashboardTheme.Dim : DashboardPanel.ColorFor(tone);
        FlightHint.Text = preview ? Appearance.Translate("Preview  ·  ") + hint : hint;
        Avalonia.Controls.ToolTip.SetTip(FlightHint, FlightHint.Text);
    }

    private static readonly Snapshot FlightSample = new(Live: new(
        new("Demo pilot", ["Stanton", "ArcCorp"], new(new(97, 100), new(84, 100), new(68, 100), new(76, 100),
            new(36.8, 42), 82, 1, 101.325, 0), new("Supply run", "Deliver cargo to Baijini Point", "Covalex", 1, 3),
            "seated", "pilot", "Pilot", Uec: 108420, Crimestat: 0, Jurisdiction: "ArcCorp", Armistice: true, Env: new(21, 0, true)),
        new("Drake Cutlass Black", null, "SCM", .94, new(.76, [.84, .71, .8, .69]),
            new(186, 2180, 842, 4.8, 67, .72, .89, "up", false, new(1.7, 4.2), new(false, 0, .87, false),
                "off", Density: .98, Coupled: true, Esp: true, Gsafe: true, Cruise: false, Limiter: true,
                Prox: true, Gcomp: true, More: new() { ["stability"] = true, ["advScm"] = true, ["lightAmp"] = false }),
            new("Baijini Point", "spooling", .73, .48, 36, 1240000), "Drake", "spaceship", true, new("closed", "locked"),
            new() { ["pwr"] = "nominal", ["wpn"] = "nominal", ["thr"] = "nominal", ["shld"] = "nominal",
                ["cool"] = "nominal", ["qdrv"] = "nominal", ["radr"] = "nominal", ["prox"] = "off", ["hit"] = "off", ["misl"] = "off" },
            new() { ["powerplants"] = true, ["engines"] = true, ["shield_generators"] = true, ["weapons"] = true,
                ["shield_emitters"] = true, ["life_support"] = true, ["coolers"] = true, ["sensors"] = true, ["gravity_generators"] = true }),
        null, new(1, "Group A", new() { ["decoy"] = 42, ["noise"] = 5 },
            [new("Laser repeater", true, true, true), new("Ballistic cannon", true, false, false)], false,
            new() { ["precision_lines"] = JsonSerializer.SerializeToElement(true), ["staggered_fire"] = JsonSerializer.SerializeToElement(false),
                ["use_lag_pips"] = JsonSerializer.SerializeToElement(true) })), Kit: new()
        {
            ["Armor_Helmet"] = new("Field helmet", "on", "m_kap_combat_light_helmet_02_01"),
            ["Armor_Torso"] = new("Light core", Mesh: "m_kap_combat_light_core_02_01"),
            ["Armor_Arms"] = new("Light arms", Mesh: "m_kap_combat_light_arms_01"),
            ["Armor_Legs"] = new("Light legs", Mesh: "m_kap_combat_light_legs_01"),
            ["Armor_Undersuit"] = new("Undersuit", Mesh: "m_qrt_mantis_undersuit_01"),
            ["backpack"] = new("Light pack", Mesh: "rrs_combat_light_backpack_01")
        },
        Loadout: new([new("P4-AR", "Rifle", true, Slot: "wep_stocked_2", Item: "behr_rifle_ballistic_01"),
            new("Medgun", "Utility", false, Slot: "utility_attach_1", Item: "crlf_medgun_01")]),
        Events: [new("contract_accepted", "Supply run", null, 0), new("location", "ArcCorp", null, 0)]);

    private static Snapshot PreviewFor(string page)
    {
        var live = FlightSample.Live!;
        var vehicle = live.Vehicle!;
        return page switch
        {
            "On Foot" => FlightSample with { Live = live with { Actor = live.Actor! with { Locomotion = "on_foot", Seat = null },
                Vehicle = null, Weapons = null } },
            "Ground" => FlightSample with { Live = live with { Actor = live.Actor! with { Seat = "Driver" },
                Vehicle = vehicle with { Name = "RSI Ursa Rover", Maker = "RSI", Type = "ground", Mode = "drive", Qt = null,
                    Flight = vehicle.Flight! with { Speed = 17.5, Gear = null, Vsi = 0, RadarAlt = null, QtFuel = null } } } },
            _ => FlightSample
        };
    }
}
