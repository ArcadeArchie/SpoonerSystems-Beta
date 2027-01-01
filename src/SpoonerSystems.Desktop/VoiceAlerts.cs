using NAudio.Wave;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal sealed class VoiceOptions
{
    public bool Enabled { get; set; }
    public string Pack { get; set; } = "daniel";
    public string Device { get; set; } = "";
    public int Volume { get; set; } = 75;
    public int Pace { get; set; } = 1;
    public int Repeat { get; set; } = 1;
    public bool LowFly { get; set; }
    public HashSet<string> Muted { get; set; } = [];
    public Dictionary<string,string> Custom { get; set; } = [];
}

internal sealed class VoiceAlerts
{
    internal sealed record Warning(string Id, string Title, double Gap, bool Once = false, double Quiet = 12);
    internal static readonly Warning[] Warnings = [
        new("oxygen","Low oxygen",4), new("incoming","Incoming missile",3), new("pull","Pull up",2.5),
        new("lock","Missile lock",6), new("terrain","Terrain",10,true), new("radar","Radar lock",10,true),
        new("hull","Hull critical",15), new("shields","Shields down",12), new("danger","Danger reports",10),
        new("boostout","Boost depleted",30,true,4), new("boost","Low boost",30,true,8),
        new("rrr","Service reminder",3600)
    ];
    private sealed class Timing { public bool Active; public double Next, Gap, Off; }
    private readonly Dictionary<string,Timing> timers = [];
    private bool armed;
    private enum BoostState { Empty, Ready, Low, Depleted, Recovering }
    private BoostState boost;
    private string? ship, body, previous;
    private double? ground, low, descent;
    private double last, distance, brake, serviceUntil, dangerUntil;
    internal string DangerClip { get; private set; } = "danger-net-ahead";
    internal void Danger(double now,string kind,bool nearby)
    {
        var type = kind is "net" or "pirates" or "pvp" or "camp" ? kind : "other";
        DangerClip = $"danger-{type}-{(nearby ? "near" : "ahead")}";
        dangerUntil = now + 6;
    }

    private string? Ground(Flight f, string? location, double now)
    {
        if (body != location)
        {
            body = location;
            ground = low = descent = null;
            previous = null;
            distance = brake = 0;
        }
        var dt = Math.Clamp(now - last, 0, 2);
        last = now;
        distance += (f.Speed ?? 0) * dt;
        if (f.RadarAlt is double radar && f.RadarHeld != true && f.Altitude > 10)
        {
            ground = f.Altitude - radar;
            if (low == null || ground < low) low = ground;
            distance = 0;
        }
        var height = f.RadarAlt ?? (f.Altitude > 10 ? f.Altitude - (distance < 15000 ? ground : low) : null);
        var down = -(f.Vsi ?? 0);
        if (dt > 0)
        {
            brake = descent.HasValue && dt < 1 ? brake + ((descent.Value - down) / dt - brake) * (1 - Math.Exp(-dt/.3)) : 0;
            descent = down;
        }
        if (height == null || f.Speed is not >= 50 || down < (f.RadarAlt != null ? 10 : 40) ||
            height < -20 || brake > 4 && down * down / (2 * brake) < height * .85) return previous = null;
        var seconds = height / down;
        return previous = seconds <= (previous == "pull" ? 3.3 : 3) ? "pull" :
            seconds <= (previous != null ? 11 : 10) ? "terrain" : null;
    }

    internal string? Tick(Live? live, VoiceOptions options, double now, bool service, string? playing)
    {
        if (live == null || !options.Enabled)
        {
            timers.Clear();
            armed = false;
            ship = previous = null;
            boost = BoostState.Empty;
            ground = low = descent = null;
            serviceUntil = dangerUntil = 0;
            return null;
        }
        var v = live.Vehicle;
        var f = v?.Flight;
        var actor = live.Actor;
        var name = v?.ClassName ?? v?.Name;
        if (name != ship)
        {
            armed = false;
            previous = null;
            ground = low = descent = null;
            ship = name;
            boost = BoostState.Empty;
            timers.Remove("boost");
            timers.Remove("boostout");
        }
        bool flying = f?.Landed != true && v?.Qt?.State is not ("traveling" or "cooldown");
        bool power = v?.Power?.GetValueOrDefault("powerplants", true) != false;
        var missile = v?.Ann?.GetValueOrDefault("misl") ?? "";
        static bool Alert(string value) => value.StartsWith("major") || value.StartsWith("minor");
        var active = new HashSet<string>();
        // Empty tanks on entry are not a depletion event. Charge above 40% to re-arm low boost.
        if (!power || f?.Landed == true || f?.Boost?.Reserves is not double reserve) boost = BoostState.Empty;
        else if (reserve > 40) boost = BoostState.Ready;
        else if (reserve < 1)
        {
            if (boost != BoostState.Empty) boost = BoostState.Depleted;
        }
        else if (boost == BoostState.Depleted)
        {
            if (reserve > 10) boost = BoostState.Recovering;
        }
        else if (boost != BoostState.Recovering)
        {
            if (reserve >= 5 && boost == BoostState.Empty) boost = BoostState.Ready;
            if (reserve < 25 && boost == BoostState.Ready) boost = BoostState.Low;
        }
        if (boost == BoostState.Low) active.Add("boost");
        if (boost == BoostState.Depleted) active.Add("boostout");
        if (actor?.Env?.Breathable == false && actor.Vitals?.Oxygen?.Percent < 50) active.Add("oxygen");
        if (Alert(missile)) active.Add(missile == "major_flashing" ? "incoming" : "lock");
        if (v != null && power && flying && v.Ann?.GetValueOrDefault("pwr") != "off" &&
            Alert(v.Ann?.GetValueOrDefault("radr") ?? "")) active.Add("radar");
        if (f?.Landed != true && power && v?.Health is double hp && hp > 0 && (hp <= 1 ? hp * 100 : hp) <= 35) active.Add("hull");
        if (!power || v?.Type != "spaceship" || v.Mode != "scm" || v.Qt?.State is "traveling" or "cooldown") armed = false;
        else if (v.Shields is { Level: double level } shields)
        {
            if (level >= 1 || shields.Faces?.Any(x => x >= 1) == true) armed = true;
            else if (armed && flying) active.Add("shields");
        }
        if (v?.Type == "spaceship" && flying && f != null)
        {
            if (Ground(f, string.Join('|', (actor?.Location ?? []).Take(3)), now) is { } warning && !options.LowFly)
                active.Add(warning);
        }
        else previous = null;
        if (service) serviceUntil = now + 6;
        if (now < serviceUntil) active.Add("rrr");
        if (now < dangerUntil) active.Add("danger");

        var pace = options.Pace switch { 0 => 2, 2 => .5, _ => 1 };
        string? chosen = null;
        foreach (var item in Warnings)
        {
            if (!timers.TryGetValue(item.Id, out var t)) timers[item.Id] = t = new();
            if (!active.Contains(item.Id) || options.Muted.Contains(item.Id))
            {
                if (t.Active) t.Off = now;
                t.Active = false;
                continue;
            }
            if (!t.Active && (t.Next == 0 || now - t.Off > (item.Once ? item.Quiet : 2.5)))
            {
                t.Next = now;
                t.Gap = item.Gap * pace;
            }
            t.Active = true;
            if (item.Id == "radar" && Alert(missile)) t.Next = double.PositiveInfinity;
            if (now < t.Next || chosen != null || playing != null &&
                Array.FindIndex(Warnings, x => x.Id == playing) <= Array.IndexOf(Warnings, item)) continue;
            chosen = item.Id;
            t.Next = options.Repeat == 3 || item.Once ? double.PositiveInfinity : now + t.Gap;
            t.Gap = Math.Clamp(t.Gap * (options.Repeat switch { 0 => 1.6, 2 => .75, _ => 1 }), Math.Max(1.2,item.Gap * pace * .4), Math.Max(60,item.Gap * pace));
        }
        return chosen;
    }
}

internal sealed class VoicePlayer : IDisposable
{
    private WaveOutEvent? output;
    private AudioFileReader? source;
    internal string? Playing => output?.PlaybackState == PlaybackState.Playing ? current : null;
    private string? current;
    internal static string Root => Path.Combine(DashboardServer.ResourcesFor(DashboardServer.DistributionDirectory), "voice");
    internal static string[] Packs => Directory.Exists(Root) ? Directory.GetDirectories(Root)
        .Where(d => File.Exists(Path.Combine(d, "oxygen.mp3"))).Select(d => Path.GetFileName(d)).Order().ToArray() : [];
    internal static string[] Devices()
    {
        try { return Enumerable.Range(0, WaveOut.DeviceCount).Select(i => WaveOut.GetCapabilities(i).ProductName).ToArray(); }
        catch (Exception ex) when (ex is NAudio.MmException or DllNotFoundException) { return []; }
    }
    internal static string? Clip(VoiceOptions options, string id, string dangerClip = "danger-net-ahead")
    {
        if (!VoiceAlerts.Warnings.Any(x => x.Id == id)) return null;
        if (options.Custom.TryGetValue(id, out var path) && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") &&
            Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".wav" && File.Exists(path)) return path;
        var pack = Packs.FirstOrDefault(x => x == options.Pack) ?? "daniel";
        return Path.Combine(Root,pack,(id == "danger" ? dangerClip : id) + ".mp3");
    }
    internal string? Play(VoiceOptions options, string id, string dangerClip = "danger-net-ahead")
    {
        Dispose();
        try
        {
            if (Clip(options,id,dangerClip) is not string path || !File.Exists(path)) return Appearance.Translate("Voice clip unavailable.");
            if (Environment.GetEnvironmentVariable("SPOONER_TEST_ROOT") != null) return Appearance.Translate("Test mode · playback disabled");
            source = new(path) { Volume = Math.Clamp(options.Volume, 0, 100) / 100f };
            output = new() { DeviceNumber = Array.IndexOf(Devices(), options.Device), DesiredLatency = 120 };
            output.Init(source);
            current = id;
            output.Play();
            return null;
        }
        catch (Exception ex)
        {
            Dispose();
            return $"{Appearance.Translate("Audio unavailable")} · {ex.Message}";
        }
    }
    public void Dispose()
    {
        output?.Dispose();
        source?.Dispose();
        output = null;
        source = null;
        current = null;
    }
}
