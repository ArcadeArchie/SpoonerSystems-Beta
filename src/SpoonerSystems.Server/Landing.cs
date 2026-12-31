using System.Text;
using System.Text.Json;

namespace SpoonerSystems.Server;

// Keep per-ship measurements across connections. Transient pad and radar history belongs to one ship.
internal sealed class LandingData(ServerOptions options, ILogger<LandingData> logger)
{
    private readonly Dictionary<string, double> gear = Load(options.Data, "gear-heights-2.json", 20);
    private readonly Dictionary<string, double> bias = Load(options.Data, "gear-bias.json", 15);
    private readonly Queue<string> trace = new();
    private double lastSample, lastSave;

    private static Dictionary<string, double> Load(string data, string file, double max)
    {
        var result = new Dictionary<string, double>();
        var path = Path.Combine(data, file);
        if (!File.Exists(path)) return result;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var item in doc.RootElement.EnumerateObject())
                    if (item.Value.ValueKind == JsonValueKind.Number && item.Value.TryGetDouble(out double n) &&
                        n >= 0 && n <= max && n < 20) result[item.Name] = n;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return result;
    }

    private void Save(string file, byte[] bytes)
    {
        try { Files.Replace(Path.Combine(options.Data, file), bytes); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not save {File}", file);
        }
    }

    public double Bias(string ship) => bias.GetValueOrDefault(ship);
    public void SetBias(string ship, double value)
    {
        bias[ship] = Math.Clamp(value, 0, 15);
        Save("gear-bias.json", JsonSerializer.SerializeToUtf8Bytes(bias));
    }

    public void Calibrate(string ship, double height)
    {
        if (Math.Abs(gear.GetValueOrDefault(ship, -9) - height) <= .05) return;
        gear[ship] = height;
        Save("gear-heights-2.json", JsonSerializer.SerializeToUtf8Bytes(gear));
    }

    public void Trace(string ship, double now, double raw, double? sea, bool landed, string? gearState, double vsi, double speed)
    {
        if (ship == "" || (!landed && raw >= 120) || now - lastSample < .2) return;
        lastSample = now;
        var safe = new string(ship.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(120).ToArray());
        trace.Enqueue(FormattableString.Invariant($"{Files.Now % 100000:F1},{safe},{(landed ? 1 : 0)},{gearState},{raw:F2},{gear.GetValueOrDefault(ship, -1):F2},{sea:F2},{vsi:F2},{speed:F1}"));
        if (trace.Count > 3000) trace.Dequeue();
        if (now - lastSave <= 3) return;
        lastSave = now;
        const string header = "time,ship,landed,gear,radar_sent,gear_height,sea_level,climb,speed\n";
        Save("landing-trace.csv", Encoding.UTF8.GetBytes(header + string.Join('\n', trace) + "\n"));
    }
}

internal sealed class Landing(string ship, LandingData data)
{
    private double? stillSince, pad, lastSea, lift;
    private double low, high, distance, frozen, previous;
    private RadarTrack? track;
    private sealed class RadarTrack(double value, double time, double good, bool lifting)
    {
        public double Value = value, Time = time, Good = good;
        public bool Lifting = lifting, Held;
        public double? Baseline;
    }

    public bool Held { get; private set; }
    public bool OnPad { get; private set; }

    private void Calibrate(bool landed, double? raw, double speed, double vsi, double now)
    {
        if (ship == "" || !landed || raw is not (>= 0 and < 40) || Math.Abs(speed) >= .5 || Math.Abs(vsi) >= .3)
        {
            stillSince = null;
            return;
        }
        if (stillSince == null || Math.Max(high, raw.Value) - Math.Min(low, raw.Value) > .15)
        {
            stillSince = now;
            low = high = raw.Value;
        }
        low = Math.Min(low, raw.Value);
        high = Math.Max(high, raw.Value);
        if (now - stillSince >= 2) data.Calibrate(ship, (low + high) / 2);
    }

    public double? Update(bool landed, double? raw, double? sea, double speed, double vsi, double now, string? gear)
    {
        Held = OnPad = false;
        if (raw != null) data.Trace(ship, now, raw.Value, sea, landed, gear, vsi, speed);
        Calibrate(landed, raw, speed, vsi, now);
        var dt = previous == 0 ? 0 : now - previous;
        previous = now;
        if (landed)
        {
            lift = dt is > 0 and < 3 && Math.Abs(vsi) > .1 ? Math.Clamp((lift ?? 0) + vsi * dt, 0, 8) : 0;
            pad = sea is > 1 or < -1 ? sea : null;
            distance = frozen = 0;
            track = null;
            return raw == null ? null : 0;
        }

        // A reliable sea-level delta is preferable while still above the departure pad.
        if (pad != null)
        {
            if (dt is > 0 and < 3) distance += Math.Sqrt(Math.Max(0, speed * speed - vsi * vsi)) * dt;
            var height = sea is > 1 or < -1 ? sea - pad : null;
            frozen = lastSea == sea && Math.Abs(vsi) > .5 ? frozen + dt : 0;
            lastSea = sea;
            if (height is >= -5 and <= 200 && dt < 3 && frozen <= .6 && distance <= 150)
            {
                track = null;
                OnPad = true;
                return Math.Max(0, height.Value);
            }
            pad = null;
        }

        var bias = data.Bias(ship);
        if (track != null && now - track.Time >= 3) track = null;
        if (track == null)
        {
            if (lift == null)
            {
                if (raw != null) track = new(raw.Value + bias, now, now, false);
                return raw + bias;
            }
            track = new(lift.Value, now - (dt is > 0 and < 3 ? dt : 0), now, true);
            lift = null;
        }

        var j = track;
        double predicted = Math.Max(0, j.Value + vsi * (now - j.Time));
        bool recent = now - j.Good < (predicted < 60 ? 8 : 2);
        if (raw == null && !recent)
        {
            track = null;
            return null;
        }
        if (raw is double reading)
        {
            double candidate = reading + bias;
            bool plausible = !(candidate - predicted > 40 && predicted < 30);
            if (plausible && j.Lifting && j.Held && reading < predicted - 2 && reading < 30 && now - j.Good < 10)
            {
                data.SetBias(ship, predicted - reading);
                candidate = reading + data.Bias(ship);
            }
            if (plausible || !recent)
            {
                track = new(candidate, now, now, false);
                return candidate;
            }
            // When the radar jumps to a distant surface, keep just its relative movement.
            if (j.Baseline == null || Math.Abs(reading - j.Baseline.Value - predicted) > 3)
                j.Baseline = reading - predicted;
            predicted = Math.Max(0, reading - j.Baseline.Value);
            j.Held = true;
        }
        j.Time = now;
        j.Value = predicted;
        Held = true;
        return Math.Max(predicted, .3);
    }
}
