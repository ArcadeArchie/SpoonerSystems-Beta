using System.Globalization;

namespace SpoonerSystems.Desktop;

// Bind only the subset of /api/state used by this window. A missing reading is distinct from zero.
internal sealed record Snapshot(Telemetry? Telemetry = null, Live? Live = null, Helper? Helper = null,
    Pc? Pc = null, Game? Perf = null, GameStatus? GameSays = null, string? Handle = null,
    KeyState? Keybinds = null, Dictionary<string, int>? Injuries = null, Dictionary<string, Armor>? Kit = null,
    PersonalGear? Loadout = null, Place? Place = null, DashboardEvent[]? Events = null, Jump? Hop = null,
    Route? Nav = null, Boarding? Aboard = null, long? AtcAt = null, Dictionary<string, System.Text.Json.JsonElement[]>? Ships = null,
    long BpT = 0, RefineryEvent[]? Refined = null, long MksT = 0, LocationFix? Fix = null,
    string? LocAs = null, long? Loc = null, DeviceRequest? Devkey = null, int Watched = 0, MemorySample? Memory = null,
    string? Shard = null, long LookIn = 0, long LookT = 0, bool Paired = false);
internal sealed record MemorySample(long? PhysMb,long? PhysFreeMb,long? LimitMb,long? FreeMb,long? OurMb,bool Low);
internal sealed record LocationFix(double X, double Y, double Z, double T);
internal sealed record KeyState(bool Game, Dictionary<string, double?>? Files);
internal sealed record Telemetry(string Status, string? Addr, string? Error, long Frames);
internal sealed record GameStatus(string? Say);
internal sealed record Link(string? Host, string? Using, bool Typed, string? Error);
internal sealed record Live(Actor? Actor, Vehicle? Vehicle, Game? Game, Armament? Weapons = null);
internal sealed record Game(double? Fps, double? Ping, double? ServerFps, string? Shard,
    double? Loss = null, double? NetIn = null, double? NetOut = null, double? Hitches = null,
    double? FrameMs = null, double? MainMs = null, double? RenderMs = null, double? GpuMs = null,
    double? SMin = null, double? SMax = null, double? Low = null);
internal sealed record Pc(double? Cpu, double? Gpu, double[]? Ram);
internal sealed record Actor(string? Name, string[]? Location, Vitals? Vitals, Tracked? Contract,
    string? Locomotion = null, string? Role = null, string? Seat = null, string? Operator = null,
    long? Uec = null, uint? Crimestat = null, string? Jurisdiction = null, bool? Armistice = null, Atmosphere? Env = null,
    string[]? PlaceIds = null);
internal sealed record Vitals(Gauge? Health, Gauge? Oxygen, Gauge? Hunger = null, Gauge? Thirst = null,
    Gauge? BodyTemp = null, double? HeartRate = null, double? Gravity = null, double? Pressure = null, int? Intox = null);
internal sealed record Atmosphere(double? Temp, double? Radiation, bool? Breathable);
internal sealed record Armor(string? Class, string? Where = null, string? Mesh = null);
internal sealed record PersonalGear(Equipment[]? Slots);
internal sealed record Equipment(string? Name, string? Type, bool Held, Attachment[]? Parts = null, string? Slot = null, string? Item = null);
internal sealed record Attachment(string? Name);
internal sealed record Place(string? Name, string? System, string? Jurisdiction, bool? Armistice, string? Id = null);
internal sealed record DashboardEvent(string? Type, string? Name, string? Reason, double T);
internal sealed record Jump(string? Dest, double? D, double? T = null);
internal sealed record Route(string? To, double? Fuel);
internal sealed record Boarding(string? Ship, string? Owner);
internal sealed record Gauge(double Cur, double Max)
{
    public double? Percent => Max > 0 ? 100 * Cur / Max : null;
}
internal sealed record Vehicle(string? Name, string? ClassName, string? Mode, double? Health,
    Shields? Shields, Flight? Flight, Quantum? Qt, string? Maker = null, string? Type = null, bool? Lights = null,
    Doors? Doors = null, Dictionary<string, string?>? Ann = null, Dictionary<string, bool>? Power = null, bool? Spooled = null);
internal sealed record Doors(string? Open, string? Lock);
internal sealed record Shields(double? Level, double[]? Faces = null);
internal sealed record Quantum(string? Dest, string? State = null, double? Spool = null, double? Calib = null,
    double? Eta = null, double? Dist = null);
internal sealed record Armament(int? Preset, string? PresetName, Dictionary<string, uint>? Cm, Gun[]? List,
    bool? GimbalsLocked, Dictionary<string, System.Text.Json.JsonElement>? Settings = null);
internal sealed record Gun(string? Name, bool? Powered, bool? Ready, bool? InPreset);
internal sealed record Boost(bool? Engaged, double? Output, double? Reserves, bool? Critical);
internal sealed record Flight(double? Speed, double? Altitude, double? RadarAlt, double? Vsi, double? Heading,
    double? H2, double? QtFuel, string? Gear, bool? Landed, Gauge? G = null, Boost? Boost = null,
    string? Vtol = null, double? AltEst = null, double? Density = null, bool? RadarHeld = null,
    bool? RadarPad = null, string? SpeedFrom = null, bool? Coupled = null, bool? Esp = null, bool? Gsafe = null,
    bool? Cruise = null, bool? Limiter = null, bool? Prox = null, bool? Gcomp = null, Dictionary<string, bool?>? More = null);
internal sealed record Helper(Mission[]? Missions, Removed? Removed, bool Game);
internal sealed record Removed(int N);
internal sealed record Tracked(string? Title, string? Objective, string? Giver = null, int? Done = null, int? Total = null, long? EndsAt = null);
internal sealed partial record Mission(string Mid, string Title, string? Category, string? Giver,
    string? Accepted, string[]? Objectives, bool Derived = false, string? Recalled = null, MissionPin[]? Pins = null,
    System.Text.Json.JsonElement? Pays = null)
{
    public string Detail => string.Join("  /  ", new[] { Category, Giver, Accepted }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string Steps => string.Join(Environment.NewLine, Objectives ?? []);
}

internal sealed record Meter(string Name, double? Percent)
{
    public double Value => Math.Clamp(Percent ?? 0, 0, 100);
    public string Label => Percent == null ? "—" : $"{Value:0}%";
}

internal sealed partial class Readings(Snapshot snapshot)
{
    internal Snapshot Frame => snapshot;
    private readonly Vehicle? ship = snapshot.Live?.Vehicle;
    private readonly Flight? flight = snapshot.Live?.Vehicle?.Flight;
    private readonly Actor? pilot = snapshot.Live?.Actor;
    private static double? Percent(double? value) => value <= 1.0001 ? value * 100 : value;
    private static string Number(double? value, string format = "N0") =>
        value?.ToString(format, CultureInfo.InvariantCulture) ?? "—";
    private static string? Known(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public string Ship => Known(ship?.Name) ?? Known(ship?.ClassName) ??
        (snapshot.Live == null ? "Awaiting telemetry" : "No vehicle linked");
    public string Pilot => Known(pilot?.Name) ?? Known(snapshot.Handle) ?? "—";
    public string ContractTitle => Known(pilot?.Contract?.Title) ?? "No tracked contract";
    public string ContractStep => Known(pilot?.Contract?.Objective) ?? "—";
    public string Speed => Number(flight?.Speed);
    public string Altitude => Number(flight?.Altitude);
    public string Vertical => Number(flight?.Vsi, "+0.0;-0.0;0.0");
    public string Radar => Number(flight?.RadarAlt);
    public string Mode => flight?.Landed == true ? "LANDED" : ship?.Mode?.ToUpperInvariant() ?? "—";
    public string Gear => flight?.Gear?.ToUpperInvariant() ?? "—";
    public double? Heading => flight?.Heading is double h ? (h % 360 + 360) % 360 : null;
    public string Bearing => Heading is double h ? $"{Math.Round(h) % 360:000}°" : "—";
    public string Position => pilot?.Location is { Length: > 0 } path ? string.Join("  /  ", path) : Known(snapshot.Place?.Name) ?? "—";
    public string Destination => Known(ship?.Qt?.Dest) ?? Known(snapshot.Nav?.To) ?? "—";
    public Meter[] Systems =>
    [
        new("Hull", Percent(ship?.Health)), new("Shields", Percent(ship?.Shields?.Level)),
        new("Hydrogen", Percent(flight?.H2)), new("Quantum fuel", Percent(flight?.QtFuel))
    ];
    public string Health => new Meter("Health", pilot?.Vitals?.Health?.Percent).Label;
    public string Oxygen => new Meter("Oxygen", pilot?.Vitals?.Oxygen?.Percent).Label;
    public string Fps => Number(snapshot.Live?.Game?.Fps ?? snapshot.Perf?.Fps);
    public string Ping => Number(snapshot.Live?.Game?.Ping);
    public string ServerFps => Number(snapshot.Live?.Game?.ServerFps, "0.0");
    public string Shard => Known(snapshot.Live?.Game?.Shard) ?? "—";
    public string Cpu => new Meter("CPU", snapshot.Pc?.Cpu).Label;
    public string Gpu => new Meter("GPU", snapshot.Pc?.Gpu).Label;
    public string Ram => snapshot.Pc?.Ram is [var used, var total] ? $"{used / 1024:0.0} / {total / 1024:0.0} GiB" : "—";
    public string Address => snapshot.Telemetry?.Addr ?? "—";
    public string Frames => snapshot.Telemetry?.Frames.ToString("N0") ?? "—";
    public string Diagnostic => snapshot.Telemetry?.Error ?? snapshot.GameSays?.Say ??
        (snapshot.Live != null ? "Receiving game telemetry." : "Start Star Citizen and enable game telemetry to connect.");
}
