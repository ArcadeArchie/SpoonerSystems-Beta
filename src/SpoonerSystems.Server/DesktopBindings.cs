using System.Xml;
using System.Xml.Linq;

namespace SpoonerSystems.Server;

public sealed record DesktopBinding(string Id, string? Map, string Label, string Mode,
    string? Keys, bool Yours, string[] Pads, string[] Clash,
    string Section = "", string Group = "", bool Axis = false, Dictionary<string, string>? Inputs = null,
    string[]? Overrides = null);

public sealed record DesktopBuild(string Build, string? Executable, double? Saved, bool CanEdit,
    string? Error, DesktopBinding[] Actions, DesktopBinding[]? Catalog = null,
    Dictionary<string, string>? Sticks = null, bool CanWrite = false,
    Dictionary<string, StickDetails>? Devices = null);

public sealed record StickDetails(string ProductId, string[] Inverted);

// The original /binds payload stays compatible with the bundled client. The
// native editor also needs the action map, write permission and profile timestamp.
internal sealed partial class GameFiles
{
    private static DesktopBinding[] AllBindings(BindingCatalog catalog, XElement? profile)
    {
        var actions = (profile?.Elements("actionmap").Elements("action") ?? [])
            .ToLookup(a => ((string?)a.Parent!.Attribute("name"), (string?)a.Attribute("name")));
        return catalog.Definitions.Select(d =>
        {
            var inputs = new Dictionary<string, string>();
            var changed = new HashSet<string>();
            void Set(string slot, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value)) inputs[slot] = value.Trim().ToLowerInvariant();
                else inputs.Remove(slot);
            }
            Set("kb1", d.Keyboard);
            Set("mo1", d.Mouse);
            Set("gp1", d.Pad);
            Set("js1", d.Stick);
            string mode = d.Mode;
            foreach (var binding in actions[(d.Map, d.Id)].Elements("rebind"))
            {
                if ((string?)binding.Attribute("input") is not { Length: >= 4 } raw || raw[3] != '_') continue;
                var slot = raw[..3];
                Set(slot, raw[4..]);
                changed.Add(slot);
                if (slot == "kb1") mode = (string?)binding.Attribute("activationMode") ?? d.Mode;
            }
            return new DesktopBinding(d.Id, d.Map, d.Label, mode, inputs.GetValueOrDefault("kb1"),
                changed.Contains("kb1"), [], [], d.Section, d.Group, d.Axis, inputs, [.. changed]);
        }).ToArray();
    }

    private DesktopBuild[] DesktopBindings(bool? catalog)
    {
        lock (gate)
        {
            var builds = Builds();
            bool defaults = builds.Count == 0;
            if (defaults) builds.Add("LIVE", "");
            var result = new List<DesktopBuild>();
            foreach (var (build, dir) in builds)
            {
                try
                {
                    var path = defaults ? null : Bindings(dir);
                    var saved = File.Exists(path) ? Files.Timestamp(path) : (double?)null;
                    var root = saved != null ? Profiles.Parse(File.ReadAllBytes(path!)) : null;
                    if (root != null && Profiles.Default(root) == null)
                        throw new InvalidDataException();
                    var list = new BindingCatalog(ListPath(build));
                    var plan = new BindingPlan(list, root);
                    var profile = root == null ? null : Profiles.Default(root);
                    var sticks = new Dictionary<string, string>();
                    var devices = new Dictionary<string, StickDetails>();
                    foreach (var device in profile?.Elements("options") ?? [])
                        if ((string?)device.Attribute("type") == "joystick" && (string?)device.Attribute("Product") is string product)
                        {
                            var slot = "js" + ((string?)device.Attribute("instance") ?? "1");
                            sticks[slot] = product.Split('{')[0].Trim();
                            var pid = System.Text.RegularExpressions.Regex.Match(product, @"\{([\da-fA-F]{4})[\da-fA-F]{4}-").Groups[1].Value;
                            devices[slot] = new(pid, device.Descendants().Where(x => (string?)x.Attribute("invert") == "1")
                                .Select(x => x.Name.LocalName).ToArray());
                        }
                    result.Add(new(build, defaults ? null : Path.Combine(dir, "Bin64", "StarCitizen.exe"), saved,
                        CanEdit && saved != null && (!GameRunning() || Unlocked), null, plan.DesktopActions(list),
                        catalog == true ? AllBindings(list, profile) : null, sticks, CanEdit && !defaults, devices));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or XmlException)
                {
                    result.Add(new(build, null, null, false, "Cannot read this build's action maps.", []));
                }
            }
            return result.ToArray();
        }
    }
}
