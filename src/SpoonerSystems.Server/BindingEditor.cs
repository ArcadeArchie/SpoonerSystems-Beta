using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SpoonerSystems.Server;

internal static class BindingEditor
{
    private static bool ValidInput(string value) =>
        Regex.IsMatch(value, @"^[a-z0-9_]{1,24}(?:\+[a-z0-9_]{1,24}){0,3}\z");
    private static bool Identifier(string name) => Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]{0,40}\z");

    private static XElement Ensure(XElement parent, string tag, string id)
    {
        if (parent.Elements(tag).FirstOrDefault(e => (string?)e.Attribute("name") == id) is { } existing) return existing;
        var child = new XElement(tag, new XAttribute("name", id));
        parent.Add(child);
        return child;
    }

    public static void Set(XElement profile, BindingCatalog catalog, JsonNode? changes)
    {
        if (changes is not JsonArray { Count: >= 1 and <= 8 } edits) throw new InvalidDataException("bad request");
        foreach (var edit in edits)
        {
            if (edit is not JsonObject change) throw new InvalidDataException("bad request");
            var map = change["map"].Text() ?? "";
            var action = change["action"].Text() ?? "";
            var kind = change["kind"].Text();
            if (!catalog.Known.Contains((map, action)) || kind is not ("kb" or "mo" or "gp" or "js"))
                throw new InvalidDataException("unknown action");
            int instance = 1;
            if (kind == "js" && change["inst"] != null && !int.TryParse(change["inst"]!.ToString(), out instance))
                throw new InvalidDataException("bad device");
            var input = change["input"].Text();
            if (instance is < 1 or > 8 || input == null && change["input"] != null || input?.Length > 0 && !ValidInput(input))
                throw new InvalidDataException("bad input");
            Rebind(profile, map, action, kind, instance, input,
                onlySlot: kind == "js" && change["onlySlot"]?.ToString() == "true");
        }
    }

    public static void Rebind(XElement profile, string map, string action, string kind, int instance, string? input,
        bool automatic = false, bool onlySlot = false)
    {
        var group = Ensure(profile, "actionmap", map);
        var node = Ensure(group, "action", action);
        var old = node.Elements("rebind").Where(r => Regex.IsMatch((string?)r.Attribute("input") ?? "",
            automatic ? "^kb1_" : onlySlot ? $"^js{instance}_" : "^" + kind + @"\d*_")).ToArray();
        var mode = old.Attributes("activationMode").FirstOrDefault()?.Value;
        old.Remove();
        if (input != null)
        {
            var rebind = new XElement("rebind", new XAttribute("input", $"{kind}{instance}_{(input == "" ? " " : input)}"));
            if (!automatic && mode != null && input.Length > 0) rebind.SetAttributeValue("activationMode", mode);
            node.Add(rebind);
        }
        if (!node.HasElements) node.Remove();
        if (!group.HasElements) group.Remove();
    }

    private static XElement? Clean(XElement node, int depth = 0)
    {
        if (depth > 3 || !Identifier(node.Name.ToString())) return null;
        return new XElement(node.Name, node.Attributes().Where(a => !a.IsNamespaceDeclaration && Identifier(a.Name.ToString()) &&
            Regex.IsMatch(a.Value, @"^[A-Za-z0-9_.\- ]{0,40}\z")), node.Elements().Take(64).Select(c => Clean(c, depth + 1)));
    }

    private static Dictionary<string, string> Swap(JsonNode? swaps)
    {
        var result = new Dictionary<string, string>();
        if (swaps == null) return result;
        if (swaps is not JsonObject pairs) throw new InvalidDataException("bad request");
        foreach (var (key, value) in pairs)
        {
            if (!int.TryParse(key, out var from) || !int.TryParse(value?.ToString(), out var to))
                throw new InvalidDataException("bad device");
            if (from is >= 1 and <= 8 && to is >= 0 and <= 8) result[from.ToString()] = to.ToString();
        }
        return result;
    }

    // Only copy supported XML into the destination. A shared file may contain arbitrary elements.
    public static (int Took, int Skipped) Import(XElement source, XElement target, BindingCatalog? catalog, string mode,
        JsonNode? swaps, bool requireBindings = false)
    {
        bool install = mode == "install";
        var swap = Swap(swaps);
        if (mode == "replace") target.Elements("actionmap").Remove();
        if (mode != "add")
        {
            foreach (var option in source.Elements().Where(e => e.Name == "options" || e.Name == "deviceoptions"))
            {
                var children = option.Elements().Take(200).Select(c => Clean(c));
                if (install)
                {
                    target.Add(new XElement(option.Name, option.Attributes().Where(a =>
                        a.Name.LocalName is "type" or "instance" or "Product" or "name" && a.Name.Namespace == XNamespace.None &&
                        Regex.IsMatch(a.Value, @"^[A-Za-z0-9_.\- (){},]{0,120}\z")), children));
                    continue;
                }
                if (option.Name != "options") continue;
                var type = (string?)option.Attribute("type");
                var instance = (string?)option.Attribute("instance") ?? "1";
                if (type == "joystick") instance = swap.GetValueOrDefault(instance, instance);
                if (instance == "0") continue;
                target.Elements("options").FirstOrDefault(o => (string?)o.Attribute("type") == type &&
                    ((string?)o.Attribute("instance") ?? "1") == instance)?.ReplaceNodes(children);
            }
            if (install && source.Element("modifiers") is { } modifiers) target.Add(Clean(modifiers));
        }

        int took = 0, skipped = 0;
        foreach (var group in source.Elements("actionmap").Take(install ? 200 : int.MaxValue))
        {
            var map = (string?)group.Attribute("name") ?? "";
            if (install && !Identifier(map)) continue;
            foreach (var a in group.Elements("action").Take(install ? 400 : int.MaxValue))
            {
                var id = (string?)a.Attribute("name") ?? "";
                if (install ? !Regex.IsMatch(id, @"^[A-Za-z0-9_]{1,80}\z") : !catalog!.Known.Contains((map, id)))
                {
                    skipped++;
                    continue;
                }
                var node = new XElement("action", new XAttribute("name", id));
                foreach (var r in a.Elements("rebind").Take(install ? 8 : int.MaxValue))
                {
                    var match = Regex.Match((string?)r.Attribute("input") ?? "", @"^(kb|mo|js|gp)([1-8])_(.*)\z");
                    if (!match.Success) continue;
                    var kind = match.Groups[1].Value;
                    var instance = match.Groups[2].Value;
                    var rest = match.Groups[3].Value;
                    if (rest != " " && !ValidInput(rest)) continue;
                    if (kind == "js") instance = swap.GetValueOrDefault(instance, instance);
                    if (instance == "0") continue;
                    var rebind = new XElement("rebind", new XAttribute("input", $"{kind}{instance}_{rest}"));
                    if ((string?)r.Attribute("activationMode") is string activation && Regex.IsMatch(activation, @"^[a-z_]{1,40}\z"))
                        rebind.SetAttributeValue("activationMode", activation);
                    node.Add(rebind);
                }
                if (!node.HasElements && (mode != "replace" || requireBindings)) { if (requireBindings) skipped++; continue; }
                Ensure(Ensure(target, "actionmap", map), "action", id).ReplaceWith(node);
                took++;
            }
        }
        if (requireBindings && took == 0) throw new InvalidDataException("No compatible assignments after filtering.");
        return (took, skipped);
    }
}
