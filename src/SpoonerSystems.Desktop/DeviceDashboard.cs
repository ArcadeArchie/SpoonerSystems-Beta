using System.Text.Json;
using Avalonia.Controls;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    private Appearance sharedColors = new();
    private Action<Appearance>? syncAppearance;
    private double nextSync;
    private bool syncing;
    private long acknowledged;
    private string? published;

    private void ChoosePublisher()
    {
        published = null;
        Run(activity, async () => await Request("remote", new { native = !main.Shell.SyncWeb }));
    }

    private void SyncDashboard(Snapshot snapshot, double now)
    {
        if (syncing || now < nextSync) return;
        nextSync = now + .75;
        syncing = true;
        Run(activity, async () =>
        {
            try
            {
                if (snapshot.LookIn > acknowledged)
                {
                    var updates = await Request("desktop/look/in");
                    if (disposed || main.Shell.SyncWeb) return;
                    foreach (var batch in updates.Rows("q"))
                    {
                        var n = (long)batch.Field("n").Num();
                        if (n <= acknowledged) continue;
                        foreach (var change in batch.Rows("ch"))
                        {
                            try { ApplyChange(change); }
                            catch (JsonException) { activity.Text = Appearance.Translate("Invalid dashboard change."); }
                        }
                        acknowledged = n;
                    }
                }
                var state = main.DeviceState(sharedColors, acknowledged);
                var json = JsonSerializer.Serialize(state);
                if (snapshot.LookT != 0 && published == json) return;
                var result = await Request("desktop/look", state);
                if (result.Field("ok").ValueKind == JsonValueKind.True) published = json;
            }
            finally { syncing = false; }
        });
    }

    private void ApplyChange(JsonElement change)
    {
        if (change.Str("c") is "accent" or "lang" or "background")
        {
            var value = change.Str("v");
            var colors = change.Str("c") switch
            {
                "lang" when Appearance.Languages.Contains(value) => sharedColors with { Language = value },
                "accent" when Appearance.Valid(value) => sharedColors with { Accent = value },
                "background" when Appearance.Valid(value) => sharedColors with { Background = value },
                _ => sharedColors
            };
            if (colors != sharedColors && Readable(colors) && main.Keep("appearance", colors))
            {
                sharedColors = colors;
                syncAppearance?.Invoke(colors);
            }
        }
        else main.ApplyDeviceChange(change);
    }
}

public sealed partial class MainWindow
{
    private string manualTab = "flight";
    private bool autoSelecting;
    private IEnumerable<TabItem> SharedTabs => Pages.Items.OfType<TabItem>().Where(tab =>
        tab.IsVisible && tab != SystemsPage && tab != KeysPage && tab != ContractsPage);
    private static string PageId(TabItem tab) => tab.Name == "BlueprintPage" ? "blueprints" : tab.Name![..^4].ToLowerInvariant();
    private void RememberManualTab()
    {
        if (SharedTabs.FirstOrDefault(t => t.IsSelected) is { } tab) manualTab = PageId(tab);
    }

    private static readonly string[] SharedBoards = ["Flight", "Ground", "On Foot", "MFD", "Custom"];
    private static bool Shareable(string key) => key.Contains('.') && (SharedBoards.Contains(DashboardLayout.Page(key)) || DashboardLayout.Named(DashboardLayout.Page(key))) &&
        DashboardLayout.ShapeOf(key) is "Wide" or "Screen" or "Square" or "Tall";

    internal object DeviceState(Appearance colors, long done)
    {
        var key = Shareable(layoutKey) ? layoutKey : "Flight.Screen";
        var board = profilesByShape.GetValueOrDefault(key) ?? new(DashboardLayout.Default(key));
        var cargo = Cargo.SharedManifest;
        return new
        {
            done,
            page = manualTab,
            cfg = new { accent = colors.Accent, lang = colors.Language, background = colors.Background },
            def = new { accent = "#5fd8f5", lang = "en", background = "#04080d" },
            k = new Dictionary<string, string>
            {
                ["psa.flight.ctrlFavs"] = JsonSerializer.Serialize(favorites),
                ["spooner-mining-targets"] = JsonSerializer.Serialize(Mining.SharedTargets),
                ["psa.deck"] = JsonSerializer.Serialize((pins ??= ReadDesk<HashSet<string>>("deck")).Where(id => id.StartsWith("emote_")))
            },
            desktop = new
            {
                key,
                board,
                names = DashboardLayout.Names,
                colors = DashboardLayout.Colors.Keys,
                tabs = SharedTabs.Select(PageId),
                cargo.Capacity,
                cargo.Aboard,
                loads = cargo.Loads.Take(200).Select(s => new { s.Good, s.Origin, s.Destination, s.Loaded, s.Waiting, s.Paused })
            }
        };
    }

    internal void ApplyDeviceChange(JsonElement change)
    {
        if (change.Str("page") is { Length: > 0 } page)
        {
            if (draft == null && !recording && !editing && SharedTabs.FirstOrDefault(t => PageId(t) == page) is { } tab)
            {
                manualTab = page;
                tab.IsSelected = true;
            }
            return;
        }
        if (change.Field("board") is { ValueKind: JsonValueKind.Object } board)
        {
            var key = board.Str("key");
            if (draft != null || key != layoutKey || !Shareable(key) ||
                board.Field("before").ValueKind != JsonValueKind.Object || board.Field("next").ValueKind != JsonValueKind.Object) return;
            var current = profilesByShape.GetValueOrDefault(key) ?? new(DashboardLayout.Default(key));
            var before = board.Field("before").Deserialize<BoardLayout>(JsonSerializerOptions.Web);
            var next = board.Field("next").Deserialize<BoardLayout>(JsonSerializerOptions.Web);
            if (!DashboardLayout.Valid(before) || !DashboardLayout.Valid(next) || before!.Fill != current.Fill ||
                !before.Tiles.SequenceEqual(current.Tiles)) return;
            var backups = RecentBackups();
            if (!backups.ContainsKey(key))
            {
                backups[key] = new(DateTimeOffset.UtcNow, current);
                if (!Keep("device-backups", backups)) return;
            }
            SetDeviceLayouts(new() { [key] = next! });
            return;
        }
        if (change.Field("transfer") is { ValueKind: JsonValueKind.Object } move)
        {
            int index = (int)move.Field("index").Num();
            if (move.Field("index").ValueKind != JsonValueKind.Number || index < 0 ||
                Cargo.SharedManifest.Loads.ElementAtOrDefault(index) is not { } job ||
                job.Good != move.Str("good") || job.Origin != move.Str("origin") || job.Destination != move.Str("destination") ||
                job.Loaded != move.Field("loaded").Num() || job.Waiting != move.Field("waiting").Num() ||
                move.Field("pickup").ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return;
            Cargo.TransferFromDevice(index, (int)move.Field("amount").Num(), move.Field("pickup").GetBoolean());
            return;
        }

        // The dashboard sends array deltas. Preserve concurrent additions from the PC.
        var keyName = change.Str("k");
        if (keyName is not ("psa.flight.ctrlFavs" or "psa.deck" or "spooner-mining-targets")) return;
        foreach (var op in change.Rows("p"))
        {
            if (op.ValueKind != JsonValueKind.Array || op.GetArrayLength() < 5 || op[1].ToString() != "arr" ||
                op[0].ValueKind != JsonValueKind.Array || op[0].GetArrayLength() != 0) continue;
            string[] Values(int i) => op[i].Rows().Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => v.ToString()).Where(v => v.Length is > 0 and <= 100).Distinct().Take(256).ToArray();
            var added = Values(2);
            var removed = Values(3);
            var order = Values(4);
            IEnumerable<string> Merge(IEnumerable<string> source)
            {
                var set = source.Except(removed).Union(added).ToArray();
                return order.Intersect(set).Union(set);
            }
            if (keyName == "spooner-mining-targets")
                Mining.UpdateTargets(Merge(Mining.SharedTargets).Take(256).ToArray());
            else if (keyName == "psa.flight.ctrlFavs")
            {
                var next = Merge(favorites).Where(DashboardServer.IsDashboardAction).Take(6).ToList();
                if (Keep("favorites", next)) { favorites = next; ShowShortcuts(); }
            }
            else
            {
                pins ??= ReadDesk<HashSet<string>>("deck");
                var emotes = Merge(pins.Where(s => s.StartsWith("emote_"))).Where(s => s.StartsWith("emote_"))
                    .Intersect(DashboardServer.DeckActions);
                var next = pins.Where(s => !s.StartsWith("emote_")).Union(emotes).ToHashSet();
                if (Keep("deck", next)) { pins = next; RefreshDeckProfiles(); }
            }
        }
    }

    private sealed record DeviceBackup(DateTimeOffset At, BoardLayout Layout);
    private Dictionary<string, DeviceBackup> RecentBackups() =>
        ReadDesk<Dictionary<string, DeviceBackup>>("device-backups")
        .Where(p => Shareable(p.Key) && p.Value != null && p.Value.At > DateTimeOffset.UtcNow.AddDays(-1) &&
            DashboardLayout.Valid(p.Value.Layout)).ToDictionary();

    private bool SetDeviceLayouts(Dictionary<string, BoardLayout> changes)
    {
        var next = new Dictionary<string, BoardLayout>(profilesByShape);
        foreach (var (key, board) in changes) next[key] = board;
        if (!Keep("layout", next)) return false;
        profilesByShape = next;
        if (Workspace.IsEffectivelyVisible) LoadBoard(true);
        return true;
    }

    internal void RestoreDeviceLayouts()
    {
        if (draft != null) { Feedback("Finish editing first."); return; }
        var changes = RecentBackups().ToDictionary(p => p.Key, p => p.Value.Layout);
        if (changes.Count == 0) { Feedback("No recent device layout edits."); return; }
        if (SetDeviceLayouts(changes) && Keep("device-backups", new Dictionary<string, DeviceBackup>()))
            Feedback("Restored layouts changed by a device.");
    }
}
