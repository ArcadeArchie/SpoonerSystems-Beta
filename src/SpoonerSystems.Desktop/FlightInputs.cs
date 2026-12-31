using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal sealed record FlightInputs(double Side,double Forward,double Up,double Pitch,double Yaw,double Roll,bool Boost);

internal sealed class InputBindings
{
    private readonly Dictionary<string,DesktopBinding> bindings;
    private readonly string[][] chords;
    internal DesktopBuild Build { get; }

    internal InputBindings(DesktopBuild build)
    {
        Build = build;
        bindings = (build.Catalog ?? build.Actions).Where(a=>a.Map is "spaceship_movement" or "spaceship_general"
            || a.Map?.StartsWith("spaceship_") == true || a.Map == null)
            .OrderByDescending(a=>a.Map == "spaceship_movement").DistinctBy(a=>a.Id).ToDictionary(a=>a.Id);
        chords = bindings.Values.Select(b=>b.Inputs?.GetValueOrDefault("gp1")).OfType<string>()
            .Where(s=>s.Contains('+')).Select(s=>s.Split('+')).ToArray();
    }

    internal static Dictionary<string,double> Centres(IEnumerable<ControllerSample> samples)
    {
        var result = new Dictionary<string,double>();
        foreach (var sample in samples)
        foreach (var (axis,value) in sample.Axes)
        {
            if (Math.Abs(value) > .5 || axis.StartsWith("trigger")) continue;
            result[(sample.ProductId ?? sample.Device)+"/"+axis] = value;
        }
        return result;
    }

    internal FlightInputs Read(List<ControllerSample> devices,Func<string,bool> held,Dictionary<string,double>? centres = null)
    {
        double ReadAction(string id, string? option = null)
        {
            if (bindings.GetValueOrDefault("v_"+id)?.Inputs is not { } inputs) return 0;
            double sum = 0;
            foreach (var (slot,key) in inputs)
            {
                if (slot is "kb1" or "mo1")
                {
                    if (option == null && held(key)) sum++;
                    continue;
                }
                var details = Build.Devices?.GetValueOrDefault(slot);
                var sample = slot == "gp1" ? devices.FirstOrDefault(d=>d.XInput) :
                    details?.ProductId is { Length: 4 } pid ? devices.FirstOrDefault(d =>
                        pid.Equals(d.ProductId,StringComparison.OrdinalIgnoreCase)) :
                    slot == "js1" ? devices.FirstOrDefault(d=>!d.XInput && !d.Device.StartsWith("Gamepad")) : null;
                if (sample == null) continue;
                var chord = key.Split('+');
                if (!chord.SkipLast(1).All(sample.Buttons.Contains)) continue;
                var control = chord[^1];
                if (option != null && sample.Axes.TryGetValue(control,out double v))
                {
                    if (sample.XInput && chord.Length == 1 && chords.Any(c=>c[^1] == control &&
                        c.SkipLast(1).All(sample.Buttons.Contains))) continue;
                    var c = Math.Clamp(centres?.GetValueOrDefault((sample.ProductId ?? sample.Device)+"/"+control) ?? 0,-.5,.5);
                    v = (v-c)/(v >= c ? 1-c : 1+c);
                    sum += details?.Inverted.Contains(option) == true ? -v : v;
                }
                if (option == null && sample.Buttons.Contains(control)) sum++;
            }
            return sum;
        }
        double Axis(string axis,string opt,string neg,string pos) =>
            Math.Round(Math.Clamp(ReadAction(axis,"flight_"+opt)+ReadAction(pos)-ReadAction(neg),-1,1),2);
        return new(Axis("strafe_lateral","move_strafe_lateral","strafe_left","strafe_right"),
            Axis("strafe_longitudinal","strafe_longitudinal","strafe_back","strafe_forward"),
            Axis("strafe_vertical","move_strafe_vertical","strafe_down","strafe_up"),
            Axis("pitch","move_pitch","pitch_down","pitch_up"),Axis("yaw","move_yaw","yaw_left","yaw_right"),
            Axis("roll","move_roll","roll_left","roll_right"),ReadAction("afterburner") > 0);
    }
}
