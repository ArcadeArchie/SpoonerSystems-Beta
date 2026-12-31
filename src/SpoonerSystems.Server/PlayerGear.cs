using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed class PlayerGear(LogCatalog catalog, ServerOptions options)
{
    private static readonly string[] Limbs = ["head", "torso", "armL", "armR", "legL", "legR"];
    private static readonly string[] Parts = ["optics_attach", "underbarrel_attach", "barrel_attach", "magazine_attach", "module_attach"];
    private static readonly string[] Body = ["Armor_Undersuit", "Armor_Torso", "Armor_Arms", "Armor_Legs", "Armor_Helmet", "backpack"];
    private sealed record Item(string Class, string Port, string? Home, Dictionary<string,string> Parts);
    private readonly Dictionary<string, string> kit = [];
    private readonly Dictionary<string, Item> items = [];
    private string? helmet, last;
    private string where = "on";

    public bool Parse(string line, LogState state)
    {
        if (line.Contains("Injury Detected") && line.Contains("Added notification"))
        {
            var match = Regex.Match(line, @"Injury Detected - ([A-Za-z ]+?) - Tier ([0-9])");
            var part = match.Groups[1].Value.Trim().ToLowerInvariant() switch
            {
                "head" => "head", "torso" => "torso", "left arm" => "armL", "right arm" => "armR",
                "left leg" => "legL", "right leg" => "legR", _ => null
            };
            if (part == null) return false;
            int tier = int.Parse(match.Groups[2].Value);
            if (tier >= state.Injuries.GetValueOrDefault(part, 9)) return false;
            state.Injuries[part] = tier;
            return true;
        }
        if (line.Contains("<MED BED HEAL>"))
        {
            var heal = Regex.Match(line, @"Actor: (\S+).*?Perform surgery event Success.*?head: (\w+) torso: (\w+) leftArm: (\w+) rightArm: (\w+) leftLeg: (\w+) rightLeg: (\w+)");
            if (!heal.Success || state.Handle != null && !heal.Groups[1].Value.Equals(state.Handle, StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = 0; i < Limbs.Length; i++)
                if (heal.Groups[i + 2].Value == "true") state.Injuries.Remove(Limbs[i]);
            return true;
        }
        if (helmet != null && line.Contains("<StoreItem>") &&
            Regex.Match(line, @"Request\[\d+\] store '[^']*' \[(\d+)\]").Groups[1].Value == helmet)
        {
            where = "off";
            return true;
        }
        if (!line.Contains("<AttachmentReceived>")) return false;
        var attach = Regex.Match(line, @"Player\[([^\]]+)\] Attachment\[[^,\]]+, (\w+), (\d+)\].*?Port\[(\w+)\]");
        if (!attach.Success || state.Handle != null && !attach.Groups[1].Value.Equals(state.Handle, StringComparison.OrdinalIgnoreCase)) return false;
        string cls = attach.Groups[2].Value, id = attach.Groups[3].Value, port = attach.Groups[4].Value;
        if (port == "Body_ItemPort")
        {
            state.Injuries.Clear();
            items.Clear();
            kit.Clear();
            last = helmet = null;
            return true;
        }
        if (Body.Contains(port) && cls != "Default") kit[port] = cls;
        var held = port.StartsWith("weapon_attach_hand");
        if (port == "Armor_Helmet" && cls != "Default") { helmet = id; where = "on"; }
        else if (helmet == id) where = port.StartsWith("helmethook") ? "hook" : held ? "hand" : "off";

        if (Regex.IsMatch(port, @"^(wep_stocked_\d+|wep_sidearm|wep_melee|utility_attach_\d+|weapon_attach_hand_(right|left))$"))
        {
            var old = items.GetValueOrDefault(id);
            if (old?.Port == port) return false;
            foreach (var other in items.Where(x => x.Value.Port == port).Select(x => x.Key).ToArray()) items.Remove(other);
            items[id] = new(cls, port, held && old != null && !old.Port.StartsWith("weapon_attach_hand") ? old.Port : old?.Home, old?.Parts ?? []);
            last = id;
        }
        else if (Parts.Contains(port) && last != null && items.TryGetValue(last, out var item)) item.Parts[port] = cls;
        else if (!items.Remove(id) && !Body.Contains(port) && helmet != id) return false;
        return true;
    }

    private string[]? Weapon(string cls)
    {
        var key = cls.ToLowerInvariant();
        while (true)
        {
            if (catalog.Weapons.TryGetValue(key, out var info)) return info;
            int end = key.LastIndexOf('_');
            if (end < 0) return null;
            key = key[..end];
        }
    }

    public void Publish(LogState state)
    {
        var armor = new Dictionary<string, object>();
        foreach (var (port, cls) in kit)
        {
            var path = catalog.Kit.GetValueOrDefault(cls);
            string? mesh = path != null && Path.GetExtension(path).ToLowerInvariant() is ".skin" or ".cga"
                ? Path.GetFileNameWithoutExtension(path) : null;
            bool ready = mesh != null && File.Exists(Path.Combine(DashboardServer.ResourcesFor(options.Distribution), "pilot", "items", mesh + ".glb"));
            var entry = new Dictionary<string, object?> { ["class"] = cls, ["mesh"] = mesh, ["ready"] = ready, ["job"] = null };
            if (port == "Armor_Helmet") entry["where"] = where;
            armor[port] = entry;
        }
        state.Kit = armor.Count == 0 ? null : armor;
        string? hand = null;
        var slots = items.Values.Select(item =>
        {
            var info = Weapon(item.Class) ?? [item.Class, "", "", "", "", "", ""];
            bool held = item.Port.StartsWith("weapon_attach_hand");
            var slot = held ? item.Home ?? item.Port : item.Port;
            if (held) hand = slot;
            var parts = new List<object>();
            foreach (var kind in Parts)
                if (item.Parts.TryGetValue(kind, out var part) && Weapon(part) is { } p)
                    parts.Add(new { kind = kind.Split('_')[0], name = p[0], cap = p[4] });
            return new { slot, item = item.Class, name = info[0], maker = info[1], type = info[2],
                cls = info[3], cap = info[4], rof = info[5], range = info[6], parts, held };
        }).OrderBy(x => x.slot.StartsWith("wep_stocked") ? 0 : x.slot == "wep_sidearm" ? 1 :
            x.slot.StartsWith("utility") ? 2 : 3).ThenBy(x => x.slot, StringComparer.Ordinal).ToArray();
        state.Loadout = slots.Length == 0 ? null : new { hand, slots };
    }
}
