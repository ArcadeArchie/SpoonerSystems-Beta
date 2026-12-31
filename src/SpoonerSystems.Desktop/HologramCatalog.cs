using System.Numerics;
using System.Text.Json;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal enum Surface { Hull, Body, Suit, Armor, Tool, Injury, Bones }
internal sealed record ModelPart(HologramMesh Mesh, Matrix4x4 Pose, Surface Finish);
internal sealed record HologramModel(string Label, ModelPart[] Parts, string[] Missing);
internal sealed record ShipChoice(string Id, string Label)
{
    public override string ToString() => Label;
}

internal sealed class HologramCatalog
{
    internal static readonly Lazy<HologramCatalog> Shared = new(() => new(DashboardServer.DistributionDirectory));
    private readonly string pilotRoot;
    private readonly Dictionary<string,string> ships, armor, guns, shipNames;
    private readonly Dictionary<string,string[]> gunMap;
    private readonly Dictionary<string,JsonElement> holds;
    private readonly Dictionary<string,float[]> packs, hooks;
    private readonly Dictionary<string,Dictionary<string,float[]>> gear;
    internal readonly ShipChoice[] Choices;
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly SemaphoreSlim Decoder = new(1);
    private readonly Dictionary<string,HologramMesh> cache = [];
    private readonly Queue<string> recent = [];

    internal HologramCatalog(string distribution)
    {
        pilotRoot = Path.Combine(DashboardServer.ResourcesFor(distribution),"pilot");
        Dictionary<string,string> Files(string path)
        {
            return Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.glb")
                .ToDictionary(f => Path.GetFileNameWithoutExtension(f), IgnoreCase) : new(IgnoreCase);
        }
        Dictionary<string,T> Table<T>(string path)
        {
            if (!File.Exists(path)) return new(IgnoreCase);
            // Some attachment tables contain both upper- and lowercase spellings.
            Dictionary<string,T> result = new(IgnoreCase);
            foreach (var (nameKey, value) in JsonSerializer.Deserialize<Dictionary<string,T>>(File.ReadAllBytes(path))!)
                result[nameKey] = value;
            return result;
        }
        ships = Files(Path.Combine(distribution,"models","holo"));
        armor = Files(Path.Combine(pilotRoot,"items"));
        guns = Files(Path.Combine(pilotRoot,"guns"));
        shipNames = Table<string>(Path.Combine(distribution,"server","ship_names.json"));
        gunMap = Table<string[]>(Path.Combine(pilotRoot,"guns","gun_map.json"));
        holds=Table<JsonElement>(Path.Combine(pilotRoot,"guns","gun_holds.json"));
        var custom=Path.Combine(Path.GetDirectoryName(WindowSettings.FilePath)!,"gun_holds.json");
        try { foreach(var (id,value) in Table<JsonElement>(custom)) holds[id]=value; }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
        packs = Table<float[]>(Path.Combine(pilotRoot,"backpack_at.json"));
        hooks = Table<float[]>(Path.Combine(pilotRoot,"hook_at.json"));
        gear = Table<Dictionary<string,float[]>>(Path.Combine(pilotRoot,"gear_at.json"));
        Choices = ships.Keys.Where(id => !id.StartsWith("salvage_head_", StringComparison.OrdinalIgnoreCase)).Order().Select(id => new ShipChoice(id, id.Replace('_',' ').ToUpperInvariant())).ToArray();
    }

    internal string? Match(Vehicle? vehicle)
    {
        return MatchNames(vehicle?.ClassName, vehicle?.Name);
    }

    private string? MatchNames(params string?[] names)
    {
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            var id = shipNames.GetValueOrDefault(name.Trim(), name.Trim()).ToLowerInvariant().Replace(' ', '_');
            if (id.StartsWith("argo_atls_geo_ikti")) id = "argo_atls_ikti";
            if (ships.ContainsKey(id)) return id;
            // Many paint variants share the same manufacturer and hull.
            var words = id.Split('_');
            var best = ships.Keys.Select(s => (Id:s, Common:s.Split('_').Zip(words).TakeWhile(w => w.First == w.Second).Count()))
                .Where(x => x.Common >= 2).OrderByDescending(x => x.Common).ThenBy(x => x.Id.Length).FirstOrDefault();
            if (best.Id != null) return best.Id;
        }
        return null;
    }

    private HologramMesh Load(string file, int budget, string? layer = null)
    {
        string key = file + layer;
        if (cache.TryGetValue(key, out var item)) return item;
        var mesh = HologramMesh.Load(file, budget, layer);
        if (recent.Count >= 16) cache.Remove(recent.Dequeue());
        recent.Enqueue(key);
        return cache[key] = mesh;
    }

    // Serialize the memory-intensive decode step across the dashboard and pop-outs.
    internal async Task<HologramModel> Build(Snapshot frame, bool pilot, string choice, CancellationToken token)
    {
        await Decoder.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (pilot) return Pilot(frame, choice, token);
                var vehicle = frame.Live?.Vehicle;
                var id = choice == "" ? Match(vehicle) : choice;
                if (id != null && !ships.ContainsKey(id))
                    id = MatchNames(id);
                if (id == null || !ships.TryGetValue(id, out var file))
                    return new HologramModel(vehicle == null && choice == "" ? "Choose a ship to inspect" : "No matching hull", [], []);
                return new HologramModel(id.Replace('_',' ').ToUpperInvariant(),
                    [new(Load(file, 85000), Matrix4x4.Identity, Surface.Hull)], []);
            }, token).ConfigureAwait(false);
        }
        finally { Decoder.Release(); }
    }

    private HologramModel Pilot(Snapshot frame, string choice, CancellationToken token)
    {
        var parts = new List<ModelPart>();
        var missing = new List<string>();
        var kit = frame.Kit ?? [];
        string Item(string slot) => kit.GetValueOrDefault(slot)?.Mesh ?? "";
        var file = Path.Combine(pilotRoot, "pilot.glb");
        var identity = Matrix4x4.Identity;
        bool bones = choice == "Skeleton";
        bool equipped = choice == "Loadout";
        var pose = bones ? "bones_" : "body_";
        if (frame.Injuries is { Count: > 0 } injuries)
        {
            foreach (var limb in new[] { "head","torso","armL","armR","legL","legR" })
                parts.Add(new(Load(file, 12000, pose + limb), identity, injuries.ContainsKey(limb) ? Surface.Injury :
                    bones ? Surface.Bones : Surface.Body));
        }
        else parts.Add(new(Load(file, 36000, pose), identity, bones ? Surface.Bones : Surface.Body));
        if (!equipped) return new(choice, parts.ToArray(), []);
        var torso = Item("Armor_Torso");
        var suit = Item("Armor_Undersuit");
        const string defaultSuit = "m_qrt_mantis_undersuit_01";
        HologramMesh? pack = null;
        var packPose = identity;
        foreach (var (slot, piece) in kit)
        {
            token.ThrowIfCancellationRequested();
            if (slot == "Armor_Helmet" && piece.Where == "off") continue;
            if (!armor.TryGetValue(Item(slot), out var path)) { missing.Add(piece.Class ?? slot); continue; }
            var part = Load(path, 16000);
            var transform = identity;
            if (slot == "backpack")
            {
                var mount = packs.GetValueOrDefault(torso) ?? packs.GetValueOrDefault(suit) ??
                    packs.GetValueOrDefault("m_kap_combat_light_core_02_01");
                if (mount == null) { missing.Add(slot); continue; }
                pack = part;
                transform = packPose = HologramMesh.Matrix(mount);
            }
            if (slot == "Armor_Helmet" && piece.Where is "hook" or "hand")
            {
                var hook = hooks.GetValueOrDefault(suit) ?? hooks.GetValueOrDefault(torso) ?? hooks.GetValueOrDefault(defaultSuit);
                var at = piece.Where == "hook" && hook != null ? new Vector3(hook[0]-.14f,hook[1]-.01f,hook[2]+.07f)
                    : new Vector3(.35f,.7f,-.08f);
                transform = Matrix4x4.CreateTranslation(0,-1.71f,.04f) * Matrix4x4.CreateRotationY(1.57f)
                    * Matrix4x4.CreateTranslation(at);
            }
            parts.Add(new(part, transform, slot == "Armor_Undersuit" ? Surface.Suit : Surface.Armor));
        }
        foreach (var weapon in frame.Loadout?.Slots ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (weapon.Item == kit.GetValueOrDefault("Armor_Helmet")?.Class && weapon.Item != null) continue;
            var id = weapon.Item ?? "";
            while (!gunMap.ContainsKey(id) && id.LastIndexOf('_') is > 0) id = id[..id.LastIndexOf('_')];
            if (gunMap.GetValueOrDefault(id) is not [var gun, ..] || !guns.TryGetValue(gun, out var path))
            { missing.Add(weapon.Name ?? "Weapon"); continue; }
            var mesh = Load(path, 9500);
            Matrix4x4 transform;
            if (weapon.Held)
            {
                // Logs give hand occupancy, not joint angles. Use a lowered carry pose.
                bool left = weapon.Slot == "weapon_attach_hand_left";
                if (!Matrix4x4.Invert(mesh.Mounts.GetValueOrDefault("grip", identity), out var grip)) grip = identity;
                var calibration=holds.GetValueOrDefault(gun);
                var pitch=(float)Math.Clamp(calibration.Field("pitch").Num(),-90,90)*MathF.PI/180;
                var offset=calibration.Rows("left").Take(3).Select(v=>(float)Math.Clamp(v.Num(),-30,30)*.01f).ToArray();
                var shift=left && offset.Length==3 ? new Vector3(offset[0],offset[1],offset[2]) : Vector3.Zero;
                var angle=gunMap[id].ElementAtOrDefault(1)=="rifle" ? -.98f : -.72f;
                transform=grip * Matrix4x4.CreateRotationX(angle+pitch)
                    * Matrix4x4.CreateTranslation(new Vector3(left ? -.32f : .32f,.87f,-.10f)+shift);
            }
            else
            {
                string anchor = weapon.Slot switch
                {
                    "wep_stocked_2" => "wep_stocked_attach_2_override",
                    "wep_stocked_3" => "wep_stocked_attach_3_override",
                    "wep_sidearm" => "wep_sidearm_attach_override",
                    _ => weapon.Slot + "_override"
                };
                if (pack != null && pack.Mounts.TryGetValue(anchor, out var mount)) transform = mount * packPose;
                else
                {
                    var socket = new[] { torso, suit, defaultSuit }.Select(s => gear.GetValueOrDefault(s)?.GetValueOrDefault(anchor))
                        .FirstOrDefault(x => x != null);
                    if (socket == null) { missing.Add(weapon.Name ?? gun); continue; }
                    transform = HologramMesh.Matrix(socket);
                }
                if (weapon.Slot is "wep_stocked_2" or "utility_attach_1" or "utility_attach_2")
                    transform = mesh.Mounts.GetValueOrDefault("right", identity) * transform;
            }
            parts.Add(new(mesh, transform, Surface.Tool));
        }
        return new(kit.Count == 0 ? "No armor reported" : "Equipped gear", parts.ToArray(), missing.ToArray());
    }
}
