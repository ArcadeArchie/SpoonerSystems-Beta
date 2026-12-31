using System.Diagnostics;
using Sc.Game.Telemetry.V1;

namespace SpoonerSystems.Server;

// One estimator per stream. Use monotonic time for derivatives and wall time only for the dashboard.
internal sealed class FlightEstimator(LandingData data)
{
    private Landing? landing;
    private readonly Queue<(double Time, double Distance)> samples = [];
    private string? ship, staleMissile, destination;
    private double? ground, startHeading, startAltitude;
    private double groundTime, previousTime, lastDistance, longest;
    private int sequence;

    public double? Altitude { get; private set; }
    public double? Radar { get; private set; }
    public double? Height { get; private set; }
    public bool Held { get; private set; }
    public bool OnPad => landing?.OnPad == true;
    public double? Speed { get; private set; }
    private bool traveling;
    public bool QuantumSpeedSource { get; private set; }
    public string? Missile { get; private set; }
    public object? Hop { get; private set; }

    public void Update(VehicleState vehicle)
    {
        double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        var i = vehicle.Flight?.Instruments;
        if (ship != vehicle.ClassName)
        {
            ship = vehicle.ClassName;
            landing = new Landing(ship, data);
            ground = Height = null;
            traveling = false;
            samples.Clear();
            staleMissile = null;
        }
        EstimateHeight(i, vehicle.Flight?.State?.IsLanded == true, now,
            vehicle.Flight?.State is { } state ? Telemetry.Label(state.Gear) : null);
        var q = vehicle.QuantumTravel;
        bool jumping = q?.State == QuantumTravelState.Traveling;
        Hop = null;
        Speed = i != null && float.IsFinite(i.Speed) ? i.Speed : null;
        QuantumSpeedSource = false;
        if (jumping)
        {
            if (!traveling)
            {
                startHeading = i?.Heading;
                startAltitude = Altitude;
                destination = null;
                longest = 0;
            }
            if (q!.Destination?.DisplayName is { Length: > 0 } name) destination = name;
            if (i != null && q.HasRemainingDistanceM && double.IsFinite(q.RemainingDistanceM) && q.RemainingDistanceM >= 0)
            {
                QuantumSpeedSource = true;
                longest = Math.Max(longest, q.RemainingDistanceM);
                Speed = QuantumSpeed(now, q.RemainingDistanceM);
            }
            else samples.Clear();
        }
        else if (traveling)
        {
            samples.Clear();
            Hop = new { n = ++sequence, d = longest / 1000, dest = destination, hdg = i?.Heading,
                t = Files.Now, h0 = startHeading, a0 = startAltitude, alt = Altitude };
        }
        traveling = jumping;

        // The game can keep showing the same missile warning after a jump.
        Missile = vehicle.Annunciators is { } a ? Telemetry.Label(a.Misl) : null;
        if (jumping) staleMissile = Missile;
        if (Missile != staleMissile) staleMissile = null;
        if (staleMissile != null && (staleMissile.StartsWith("minor") || staleMissile.StartsWith("major")))
            Missile = "nominal";
    }

    private double? QuantumSpeed(double now, double distance)
    {
        if (distance > lastDistance) samples.Clear();
        if (samples.Count == 0 || distance < lastDistance) samples.Enqueue((now, distance));
        lastDistance = distance;
        while (samples.Count > 2 && now - samples.ElementAt(1).Time >= 1.5) samples.Dequeue();
        var first = samples.Peek();
        var elapsed = now - first.Time;
        return elapsed >= 0.4 && first.Distance > distance ? (first.Distance - distance) / elapsed : null;
    }

    private void EstimateHeight(VehicleFlightInstruments? i, bool landed, double now, string? gear)
    {
        Held = false;
        if (i == null)
        {
            ground = Radar = Altitude = Height = null;
            landing = new Landing(ship!, data);
            return;
        }
        Altitude = Math.Abs(i.Altitude) <= 1e30 ? i.Altitude : null;
        Radar = i.RadarAltitude is >= 0 and < 1_000_000 ? i.RadarAltitude : null;
        // Outside radar range the game sometimes duplicates sea-level altitude.
        if (Altitude is double sea && sea > 50 && Radar is double reading &&
            Math.Abs(reading - sea) <= Math.Max(3, sea * .001)) Radar = null;
        Radar = landing!.Update(landed, Radar, Altitude, float.IsFinite(i.Speed) ? i.Speed : 0,
            float.IsFinite(i.VerticalSpeedIndicator) ? i.VerticalSpeedIndicator : 0, now, gear);
        Held = landing.Held;
        if (Altitude != null && (landed || Radar != null))
        {
            ground = Altitude - (landed ? 0 : Radar);
            groundTime = now;
        }
        else if (Radar == null && Altitude != null && ground != null && now - groundTime < 20)
        {
            Radar = Math.Max(0, Altitude.Value - ground.Value);
            Held = true;
        }

        var dt = now - previousTime;
        previousTime = now;
        if (landed) Height = 0;
        else if (Radar != null) Height = Radar;
        else if (dt >= 3) Height = null;
        else if (Height != null && dt > 0 && float.IsFinite(i.VerticalSpeedIndicator))
            Height = Math.Max(0, Height.Value + i.VerticalSpeedIndicator * dt);
    }
}
