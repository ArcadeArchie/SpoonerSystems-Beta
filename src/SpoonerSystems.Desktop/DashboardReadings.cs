using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal enum Tone { Normal, Good, Caution, Danger }
internal sealed record InstrumentLine(string Label, string Value, Tone Tone = Tone.Normal, double? Level = null,
    string? Action = null);
internal sealed record InstrumentData(string Headline, InstrumentLine[] Lines, Tone Tone = Tone.Normal);

internal sealed partial class Readings
{
    private readonly Vitals? vitals = snapshot.Live?.Actor?.Vitals;
    private readonly Atmosphere? air = snapshot.Live?.Actor?.Env;
    private readonly Armament? guns = snapshot.Live?.Weapons;
    private readonly Quantum? qt = snapshot.Live?.Vehicle?.Qt;
    private string? Helmet => snapshot.Kit?.GetValueOrDefault("Armor_Helmet")?.Where;
    public bool Ground => ship?.Type is "ground" or "hover" or "gravlev" or "boat";
    public string SecondaryLabel => Ground ? "LIGHTS" : "GEAR";
    public string SecondaryValue => Ground ? Flag(ship?.Lights) : Gear;
    internal bool HasVehicle => ship != null;
    internal string? Locomotion => pilot?.Locomotion;
    internal double? Kph => Ground ? flight?.Speed * 3.6 : null;
    internal double? Clearance => flight?.RadarAlt ?? flight?.AltEst;
    internal double? Descent => flight?.Vsi;
    internal bool ApproachLive => flight != null && !Ground && flight.Landed != true &&
        flight.RadarHeld != true && qt?.State != "traveling" && Clearance is >= 0;
    internal double? ClosingTime => ApproachLive && Descent < -.25 ? Clearance / -Descent : null;
    internal Tone ApproachTone => ClosingTime <= 3 && Descent < -5 ? Tone.Danger :
        ClosingTime <= 10 && (Descent < -5 || Gear is "UP" or "RETRACTED") ? Tone.Caution : Tone.Normal;
    internal double?[] Faces => ship?.Shields?.Faces?.Select(x => Percent(x)).ToArray() ?? [];
    private static string Word(string? name) => Known(name)?.Replace('_', ' ').ToUpperInvariant() ?? "—";
    private static string Unit(double? value, string suffix, string format = "N0") => value == null ? "—" : Number(value, format) + suffix;
    private static string Flag(bool? value) => value switch { true => "ON", false => "OFF", _ => "—" };
    private static Tone Low(double? level) => level switch { <= 15 => Tone.Danger, <= 30 => Tone.Caution, _ => Tone.Normal };
    private static InstrumentLine Bar(string title, double? level) => new(title, new Meter(title, level).Label, Low(level), level);
    private static InstrumentLine Switch(string label, bool? value, string? action = null) =>
        new(label, Flag(value), value == true ? Tone.Good : Tone.Normal, Action: action);
    private static string Time(double seconds) => seconds is >= 0 and < 8640000
        ? TimeSpan.FromSeconds(seconds).ToString(seconds >= 86400 ? @"d\.hh\:mm\:ss" : @"hh\:mm\:ss") : "—";

    internal (string Text, Tone Tone) SuitStatus => (vitals, air) switch
    {
        ({ Intox: >= 2 }, _) => (Appearance.Translate("OVERDOSE"), Tone.Danger),
        (_, { Breathable: false }) when Helmet is "off" or "hook" or "hand" => (Appearance.Translate("HELMET OFF · NO BREATHABLE AIR"), Tone.Danger),
        ({ Oxygen.Percent: < 25 }, _) => (Appearance.Translate("LOW OXYGEN"), Tone.Danger),
        (_, { Radiation: >= 5 }) => (Appearance.Translate("HIGH RADIATION"), Tone.Danger),
        ({ Health.Percent: < 50 }, _) => (Appearance.Translate("INJURED"), Tone.Caution),
        (_, { Breathable: false }) when Helmet != "on" => (Appearance.Translate("CHECK HELMET · NO BREATHABLE AIR"), Tone.Caution),
        ({ Thirst.Percent: <= 25 }, _) => (Appearance.Translate("DEHYDRATED"), Tone.Caution),
        ({ Hunger.Percent: <= 25 }, _) => (Appearance.Translate("LOW NUTRITION"), Tone.Caution),
        ({ Health.Percent: not null, Oxygen.Percent: not null }, _) => (Appearance.Translate("SUIT NOMINAL"), Tone.Good),
        _ => (Appearance.Translate("Awaiting suit vitals"), Tone.Normal)
    };

    private static readonly (string Key, string Label)[] Indicators =
    [
        ("pwr", "PWR"), ("wpn", "WPN"), ("thr", "THR"), ("shld", "SHLD"), ("cool", "COOL"),
        ("qdrv", "QTM"), ("radr", "RADR"), ("prox", "PROX"), ("hit", "HIT"), ("misl", "MISL")
    ];

    internal InstrumentLine[] Alerts => Indicators.Select(x =>
    {
        string? value = ship?.Ann?.GetValueOrDefault(x.Key);
        return new InstrumentLine(x.Label, Word(value), value switch
        {
            "major_flashing" or "major_on" => Tone.Danger,
            "minor_flashing" or "minor_on" => Tone.Caution,
            "nominal" => Tone.Good, _ => Tone.Normal
        });
    }).ToArray();

    internal (string Text, Tone Tone)? Warning
    {
        get
        {
            var active = Alerts.Where(a => a.Tone >= Tone.Caution).OrderByDescending(a => a.Tone).ToList();
            if (active.Count > 0) return (string.Join("  ·  ", active.Select(a => a.Label + " " + a.Value)), active[0].Tone);
            if (flight?.Boost?.Critical == true) return (Appearance.Translate("BOOST CRITICAL"), Tone.Danger);
            return null;
        }
    }

    private bool? Power(string system) => ship?.Power != null && ship.Power.TryGetValue(system, out var value) ? value : null;
    private bool? Setting(string name) => guns?.Settings != null && guns.Settings.TryGetValue(name, out var v) &&
        v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    private bool? More(string name) => flight?.More?.GetValueOrDefault(name);
    private string Count(string kind) => guns?.Cm == null ? "—" : Number(guns.Cm.GetValueOrDefault(kind));
    private InstrumentLine Counter(string kind) => new(Word(kind), Count(kind), Count(kind) == "0" ? Tone.Caution : Tone.Normal,
        Action: $"v_weapon_countermeasure_{kind}_launch");

    internal InstrumentData Instrument(string id)
    {
        var boost = flight?.Boost;
        var body = vitals?.BodyTemp?.Cur;
        if (body > 150) body -= 273.15;
        var pressure = vitals?.Pressure;
        if (pressure > 20) pressure /= 101.325;
        var contract = pilot?.Contract;
        var jobs = snapshot.Helper?.Missions ?? [];
        return id switch
        {
            "vitals" => new(SuitStatus.Text,
            [
                Bar("Health", vitals?.Health?.Percent), Bar("Oxygen", vitals?.Oxygen?.Percent),
                Bar("Hydration", vitals?.Thirst?.Percent), Bar("Nutrition", vitals?.Hunger?.Percent),
                new("Body temp", Unit(body, " °C", "0.0"), body is < 35 or > 38.5 ? Tone.Caution : Tone.Normal),
                new("Pulse", Unit(vitals?.HeartRate, " bpm")), new("Intoxication", Number(vitals?.Intox))
            ], SuitStatus.Tone),
            "environment" => new(Appearance.Translate(air?.Breathable switch { true => "Breathable", false => "Not breathable", _ => "Atmosphere unknown" }),
            [
                new("Helmet", Word(Helmet)), new("Outside", Unit(air?.Temp, " °C", "0.0")),
                new("Pressure", Unit(pressure, " atm", "0.00")), new("Gravity", Unit(vitals?.Gravity, " G", "0.00")),
                new("Radiation", Unit(air?.Radiation, " rad/s", "0.00"), air?.Radiation switch
                    { >= 5 => Tone.Danger, > .5 => Tone.Caution, _ => Tone.Normal }),
                new("Zone", (pilot?.Armistice ?? snapshot.Place?.Armistice) switch { true => "ARMISTICE", false => "OPEN", _ => "—" })
            ], air?.Breathable == false ? Tone.Caution : Tone.Normal),
            "personal" => new(Pilot,
            [
                new("Location", Position), new("Jurisdiction", pilot?.Jurisdiction ?? snapshot.Place?.Jurisdiction ?? "—"),
                new("Movement", Word(pilot?.Locomotion)), new("Credits", Unit(pilot?.Uec, " aUEC")),
                new("CrimeStat", Number(pilot?.Crimestat), pilot?.Crimestat > 0 ? Tone.Caution : Tone.Normal),
                .. (snapshot.Injuries ?? []).Select(x => new InstrumentLine(Word(x.Key), $"T{x.Value} injury", Tone.Caution))
            ]),
            "kit" => new(snapshot.Loadout?.Slots?.FirstOrDefault(s => s.Held)?.Name ?? "Equipped gear",
            [
                .. (snapshot.Loadout?.Slots ?? []).SelectMany(s => new InstrumentLine[] { new(s.Held ? "In hand" : s.Type ?? "Gear", s.Name ?? "—") }
                    .Concat((s.Parts ?? []).Select(p => new InstrumentLine("Attachment", p.Name ?? "—")))),
                .. (snapshot.Kit ?? []).Select(x => new InstrumentLine(Word(x.Key.Replace("Armor_", "")), x.Value.Class ?? "—"))
            ]),
            "events" => new("Recent activity", (snapshot.Events ?? []).Reverse().Select(e =>
                new InstrumentLine(Word(e.Type), string.Join(" · ", new[] { e.Name, e.Reason }.Where(x => !string.IsNullOrEmpty(x))) is { Length: > 0 } text
                    ? text : Clock(e.T))).ToArray()),
            "jobs" => new(ContractTitle,
            [
                .. contract == null ? Array.Empty<InstrumentLine>() : new InstrumentLine[]
                {
                    new("Objective", ContractStep), new("Giver", contract.Giver ?? "—"),
                    new("Progress", contract.Total > 0 ? $"{contract.Done} / {contract.Total}" : "—"),
                    new("Remaining", contract.EndsAt > 0 ? Time(Math.Max(0, contract.EndsAt.Value / 1000d - DateTimeOffset.UtcNow.ToUnixTimeSeconds())) : "—")
                },
                .. jobs.Select(j => new InstrumentLine(j.Title, Known(j.Steps) ?? j.Giver ?? "Active"))
            ]),
            "drive" when !Ground && ship != null => new("No ground vehicle", [new("Vehicle", Ship)]),
            "drive" => new(Unit(Kph, " km/h"),
            [
                new("Speed", Unit(flight?.Speed, " m/s", "0.0")), new("G-load", Unit(flight?.G?.Cur, " G", "0.0")),
                new("Driver", Pilot), new("Seat", Known(pilot?.Seat) ?? Word(pilot?.Role))
            ]),
            "flight" => new(Unit(flight?.G?.Cur, " G", "0.0"),
            [
                new("Peak", Unit(flight?.G?.Max, " G", "0.0")), Bar("Boost", Percent(boost?.Reserves)),
                new("Output", Unit(Percent(boost?.Output), "%")), Switch("Engaged", boost?.Engaged),
                Switch("Coupled", flight?.Coupled, "v_ifcs_vector_decoupling_toggle"),
                Switch("Cruise", flight?.Cruise, "v_ifcs_throttle_swap_mode")
            ], boost?.Critical == true ? Tone.Danger : Tone.Normal),
            "landing" => new(flight?.Landed == true ? "Landed" : Unit(Clearance, " m AGL"),
            [
                new("Source", flight?.RadarHeld == true ? "HELD" : flight?.RadarPad == true ? "PAD" :
                    flight?.RadarAlt != null ? "RADAR" : flight?.AltEst != null ? "ESTIMATE" : "—"),
                new("Vertical", Unit(flight?.Vsi, " m/s", "+0.0;-0.0;0.0")),
                new("To ground at rate", Unit(ClosingTime, " s", "0.0"), ApproachTone),
                new("Gear", Gear, ClosingTime <= 10 && Gear is "UP" or "RETRACTED" ? Tone.Caution : Tone.Normal,
                    Action: "v_toggle_landing_system"), new("VTOL", Word(flight?.Vtol), Action: "v_vtol_toggle"),
                new("Density", Number(flight?.Density, "0.000"))
            ], ApproachTone),
            "quantum" => new(Destination,
            [
                new("Drive", Word(qt?.State)), Bar("Spool", Percent(qt?.Spool)), Bar("Calibration", Percent(qt?.Calib)),
                new("Velocity", Unit(flight?.Speed / 1000, " km/s", "N2")),
                new("Velocity source", flight?.SpeedFrom == "qt" ? "QT DISTANCE" : flight?.Speed != null ? "INSTRUMENTS" : "—"),
                new("Distance", Unit(qt?.Dist / 1000, " km")), new("ETA", qt?.Eta is double eta ? Time(eta) : "—"),
                new("Route fuel", Number(snapshot.Nav?.Fuel, "0.00")),
                new("Last jump", snapshot.Hop is { } hop ? $"{hop.Dest}  ·  {Unit(hop.D, " km")}" : "—")
            ]),
            "self" => new(Ship,
            [
                new("Vehicle", Known(ship?.Maker) ?? Word(ship?.Type)), Bar("Hull", Percent(ship?.Health)),
                Bar("Shields", Percent(ship?.Shields?.Level)), new("Mode", Mode), new("Speed", Unit(flight?.Speed, " m/s")),
                new("Doors", Word(ship?.Doors?.Open)), new("Locks", Word(ship?.Doors?.Lock)),
                new("Seat", Known(pilot?.Seat) ?? Word(pilot?.Role)), new("Owner", snapshot.Aboard?.Owner ?? "—")
            ]),
            "controls" when Ground => new("Ground controls",
            [
                Switch("Lights", ship?.Lights, "v_lights"), Switch("Power", Power("powerplants"), "v_power_toggle"),
                Switch("Shields", Power("shield_generators"), "v_power_toggle_shields"),
                Switch("Weapons", Power("weapons"), "v_power_toggle_weapons"),
                new("Starmap", "OPEN", Action: "v_starmap"), new("mobiGlas", "OPEN", Action: "mobiglas")
            ]),
            "controls" => new(Mode,
            [
                Switch("Lights", ship?.Lights, "v_lights"), new("Gear", Gear, Action: "v_toggle_landing_system"),
                new("VTOL", Word(flight?.Vtol), Action: "v_vtol_toggle"), new("Flight ready", "SET", Action: "v_flightready"),
                new("Starmap", "OPEN", Action: "v_starmap"), new("mobiGlas", "OPEN", Action: "mobiglas")
            ]),
            "power" => new("Power systems",
            [
                Switch("Power plant", Power("powerplants"), "v_power_toggle"),
                Switch("Engines", Power("engines"), "v_power_toggle_thrusters"),
                Switch("Shields", Power("shield_generators"), "v_power_toggle_shields"),
                Switch("Weapons", Power("weapons"), "v_power_toggle_weapons"),
                Switch("Emitters", Power("shield_emitters")), Switch("Coolers", Power("coolers")),
                Switch("Life support", Power("life_support")), Switch("Gravity", Power("gravity_generators")),
                Switch("Sensors", Power("sensors")), new("Distribution", "RESET", Action: "v_engineering_assignment_reset")
            ]),
            "shields" => new(new Meter("Shields", Percent(ship?.Shields?.Level)).Label,
            [
                Switch("Generator", Power("shield_generators"), "v_power_toggle_shields"),
                Switch("Emitters", Power("shield_emitters")),
                .. Faces.Select((value, i) => Bar($"Face {i + 1}", value))
            ]),
            "weapons" => new(Known(guns?.PresetName) ?? (guns?.Preset is int preset ? $"Preset {preset}" : "No weapon data"),
            [
                Counter("decoy"), Counter("noise"), Switch("Gimbal lock", guns?.GimbalsLocked, "v_weapon_gimbals_state_toggle"),
                .. (guns?.List ?? []).OrderByDescending(g => g.InPreset).Select(g => new InstrumentLine(
                    (g.InPreset == true ? "● " : "") + g.Name, g.Powered == false ? "OFF" : g.Ready == true ? "READY" : "WAIT",
                    g.Ready == true ? Tone.Good : Tone.Normal))
            ]),
            "threat" => new(Warning?.Text ?? Appearance.Translate(ship?.Ann == null ? "Awaiting sensors" : "No active warnings"),
                [Counter("decoy"), Counter("noise"), .. Alerts.Reverse()], Warning?.Tone ?? Tone.Normal),
            "ifcs" => new(Mode,
            [
                Switch("Coupled", flight?.Coupled, "v_ifcs_vector_decoupling_toggle"),
                Switch("Cruise", flight?.Cruise, "v_ifcs_throttle_swap_mode"),
                Switch("ESP", flight?.Esp, "v_ifcs_toggle_esp"),
                Switch("G-safe", flight?.Gsafe, flight?.Gsafe == true ? "v_ifcs_gsafe_off" : "v_ifcs_gsafe_on"),
                Switch("Limiter", flight?.Limiter, "v_ifcs_speed_limiter_toggle"),
                Switch("Proximity", flight?.Prox, "v_ifcs_proximity_assist_toggle"),
                Switch("Gravity comp.", flight?.Gcomp, "v_ifcs_gravity_compensation_toggle"),
                Switch("Stability", More("stability"), "v_ifcs_stability_toggle"),
                Switch("Auto slowdown", null, "v_auto_precision_mode_toggle"),
                Switch("IFCS core", More("core")), Switch("Wind comp.", More("wind")), Switch("Landing assist", More("proxLanding")),
                Switch("Brake boost", More("brakeBoost")), Switch("Boost overrides G-safe", More("boostNoGsafe"))
            ]),
            "config" => new("HUD & gunnery",
            [
                Switch("Light amp", More("lightAmp"), "v_light_amplification_toggle"),
                Switch("Advanced HUD", More(ship?.Mode is "nav" or "navigation" ? "advNav" : "advScm"), "v_flight_advanced_hud_toggle"),
                Switch("Precision", Setting("precision_lines"), "v_weapon_pip_prec_line_toggle"),
                Switch("Stagger fire", Setting("staggered_fire"), "v_weapon_staggered_fire_toggle"),
                Switch("Lag pips", Setting("use_lag_pips"), "v_weapon_pip_toggle_lead_lag"),
                Switch("Single pips", Setting("use_single_pips"), "v_weapon_pip_combination_type_toggle"),
                Switch("Pip fade", Setting("use_fading_pips"), "v_weapon_pip_fade_toggle"),
                Switch("Magnify", Setting("magnified_ui"), "v_weapon_ui_scale_toggle"),
                Switch("Course prediction", More("coursePred")), Switch("Labels", More("advLabels"))
            ]),
            "diag" => new("Diagnostics", [Bar("Hull", Percent(ship?.Health)), .. Alerts,
                new("Repair all", "REQUEST", Action: "v_mfd_quick_action_repair_all")]),
            "target" => new("Target unavailable", [new("Feed", "Target telemetry unavailable")]),
            "scan" => new("Logged sightings", (snapshot.Ships ?? []).Where(p => p.Value.Length >= 3)
                .Select(p => new InstrumentLine(p.Key, $"{p.Value[0]} · {p.Value[1]} s ago")).ToArray()),
            "comms" => new("Communications", [new("Call sign", Pilot), new("Shard", Shard),
                new("Last ATC", snapshot.AtcAt is > 0 ? Clock(snapshot.AtcAt.Value) : "—")]),
            _ => new("—", [])
        };
    }

    private static string Clock(double seconds) => seconds is >= 0 and < 253402300800
        ? DateTimeOffset.FromUnixTimeSeconds((long)seconds).ToLocalTime().ToString("HH:mm:ss") : "—";
}
