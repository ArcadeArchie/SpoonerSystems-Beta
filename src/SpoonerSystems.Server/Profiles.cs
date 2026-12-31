using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace SpoonerSystems.Server;

internal sealed record BindingDefinition(string Map, string Id, string Label, string Mode, string? Keyboard,
    string Section, string Group, string? Mouse, string? Stick, string? Pad, bool Axis);

internal sealed class BindingCatalog(string? list)
{
    public readonly BindingDefinition[] Definitions = Load(list);
    public HashSet<(string Map, string Id)> Known => field ??= Definitions.Select(d => (d.Map, d.Id)).ToHashSet();

    private static BindingDefinition[] Load(string? path)
    {
        if (path == null) return [];
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var result = new List<BindingDefinition>();
        foreach (var group in doc.RootElement.GetProperty("groups").EnumerateArray())
        foreach (var action in group.GetProperty("actions").EnumerateArray())
        {
            string? Field(string key) => action.TryGetProperty(key, out var item) ? item.GetString() : null;
            var id = Field("id")!;
            result.Add(new(group.GetProperty("id").GetString()!, id, (Field("label") ?? id).Replace("\\n", " ").Replace('\n', ' '),
                Field("mode") ?? "", Field("kb"),
                group.TryGetProperty("section", out var section) ? section.GetString() ?? "Other" : "Other",
                group.TryGetProperty("label", out var label) ? label.GetString() ?? "" : "",
                Field("mo"), Field("js"), Field("gp"), action.TryGetProperty("axis", out var axis) && axis.ToString() == "1"));
        }
        return result.ToArray();
    }
}

internal sealed record Profiles(string Name, XElement Content)
{
    private const int MaxSize = 4194304;
    public static string Folder(string dir) => Path.Combine(dir, "user", "client", "0", "Controls", "Mappings");

    public static XElement? Default(XElement root) =>
        root.Elements("ActionProfiles").FirstOrDefault(p => (string?)p.Attribute("profileName") == "default") ?? root.Element("ActionProfiles");

    public static XElement Parse(byte[] xml)
    {
        if (xml.Length > MaxSize) throw new InvalidDataException("too big");
        using var stream = new MemoryStream(xml);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XElement.Load(reader);
        if (root.Name != "ActionMaps") throw new InvalidDataException("not a keybind file");
        return root;
    }

    public static Profiles Source(string dir, string? file, string? xml)
    {
        byte[] raw;
        if (!string.IsNullOrEmpty(file))
        {
            if (!Regex.IsMatch(file, @"^[\w .()-]+\.xml\z", RegexOptions.IgnoreCase))
                throw new InvalidDataException("no such profile");
            var path = Path.Combine(Folder(dir), file);
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget != null) throw new InvalidDataException("no such profile");
            if (info.Length > MaxSize) throw new InvalidDataException("too big");
            raw = File.ReadAllBytes(path);
        }
        else if (!string.IsNullOrWhiteSpace(xml)) raw = Encoding.UTF8.GetBytes(xml);
        else throw new InvalidDataException("nothing to read");
        var root = Parse(raw);
        var name = (string?)root.Attribute("profileName") ??
            (string?)root.Element("CustomisationUIHeader")?.Attribute("label") ?? Path.GetFileNameWithoutExtension(file) ?? "";
        return new(name, Default(root) ?? root);
    }

    public static object Read(string dir, string build, string? list)
    {
        var path = Folder(dir);
        var profiles = new List<object>();
        var folder = Directory.Exists(path);
        if (!folder) return new { build, folder, profiles };
        var catalog = new BindingCatalog(list);
        foreach (var file in Directory.GetFiles(path, "*.xml").Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var item = Source(dir, Path.GetFileName(file), null);
                profiles.Add(item.Summary(catalog, file));
            }
            catch (Exception e) when (e is IOException or XmlException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return new { build, folder, profiles };
    }

    private record Device(string Inst, string Product, string Pid);
    private IEnumerable<Device> Devices() => Content.Elements("options").Where(o => (string?)o.Attribute("type") == "joystick"
        && !string.IsNullOrWhiteSpace((string?)o.Attribute("Product"))).Select(o =>
    {
        string product = o.Attribute("Product")!.Value;
        return new Device((string?)o.Attribute("instance") ?? "", product.Split('{')[0].Trim(),
            Regex.Match(product, @"\{([0-9A-Fa-f]{4})").Groups[1].Value.ToLowerInvariant());
    });

    public object Summary(BindingCatalog catalog, string? file = null)
    {
        var kinds = new Dictionary<string, int>();
        int actions = 0, binds = 0, unknown = 0;
        foreach (var map in Content.Elements("actionmap"))
        foreach (var action in map.Elements("action"))
        {
            if (!catalog.Known.Contains(((string?)map.Attribute("name") ?? "", (string?)action.Attribute("name") ?? "")))
            {
                unknown++;
                continue;
            }
            actions++;
            foreach (var rebind in action.Elements("rebind"))
            {
                var match = Regex.Match((string?)rebind.Attribute("input") ?? "", @"^(kb|mo|js|gp)\d_");
                if (!match.Success) continue;
                var kind = match.Groups[1].Value;
                kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
                binds++;
            }
        }
        var devices = Devices().ToArray();
        if (file == null) return new { ok = true, name = Name, actions, binds, kinds, unknown, devices };
        return new { name = Name, actions, binds, kinds, unknown, devices, file = Path.GetFileName(file), saved = Files.Timestamp(file) };
    }

    public static byte[] Serialize(XElement root) => Encoding.UTF8.GetBytes(root.ToString().ReplaceLineEndings("\r\n"));

    public byte[] Export(string name)
    {
        string[] categories = ["@ui_CCSeatGeneral", "@ui_CCSpaceFlight", "@ui_CCTurrets", "@ui_CGLightControllerDesc", "",
            "@ui_CCFPS", "@ui_CCEVA", "@ui_CCVehicle", "@ui_CGUIGeneral", "@ui_CGOpticalTracking", "@ui_CGInteraction", "@ui_CCCamera"];
        var header = new XElement("CustomisationUIHeader", new XAttribute("label", name), new XAttribute("description", ""),
            new XAttribute("image", ""), new XElement("devices", new XElement("keyboard", new XAttribute("instance", 1)),
                new XElement("mouse", new XAttribute("instance", 1)), Devices().Where(d => Regex.IsMatch(d.Inst, "^[1-8]$"))
                    .Select(d => new XElement("joystick", new XAttribute("instance", d.Inst)))),
            new XElement("categories", categories.Select(c => new XElement("category", new XAttribute("label", c)))));
        return Serialize(new XElement("ActionMaps", new XAttribute("version", 1), new XAttribute("optionsVersion", 2),
            new XAttribute("rebindVersion", 2), new XAttribute("profileName", name), header,
            Content.Elements().Where(e => e.Name.LocalName is "deviceoptions" or "options" or "modifiers" or "actionmap")));
    }
}
