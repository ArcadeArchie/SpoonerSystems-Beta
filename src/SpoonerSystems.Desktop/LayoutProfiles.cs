using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal sealed record Tile(string Id, int Width, int Height = 0, int X = 0, int Y = 0, string Accent = "Default")
{
    internal int Rows => Math.Max(Height, DashboardLayout.MinimumRows(Id, Width));
}

internal sealed record Cell(Tile Tile, int Row, int Column)
{
    internal bool Overlaps(Cell other) =>
        Column < other.Column + other.Tile.Width && other.Column < Column + Tile.Width &&
        Row < other.Row + other.Tile.Rows && other.Row < Row + Tile.Rows;
}

internal sealed record BoardLayout(List<Tile> Tiles, bool Fill = true)
{
    // A standalone compass on a newly saved board is an explicit choice.
    public int Version => 2;
}

internal static class DashboardLayout
{
    internal const int MaxHeight = 12;
    internal static int MaxRow => MaxHeight * Names.Count;
    internal static readonly Dictionary<string, string> Names = new()
    {
        ["data"] = "Flight data", ["heading"] = "Heading", ["systems"] = "Ship systems",
        ["nav"] = "Navigation", ["perf"] = "Performance", ["keys"] = "Quick controls",
        ["contract"] = "Tracked contract", ["self"] = "Vehicle status", ["drive"] = "Ground speed",
        ["flight"] = "Thrust and G-load", ["landing"] = "Landing instruments", ["quantum"] = "Quantum travel",
        ["controls"] = "Vehicle controls", ["power"] = "Power management", ["shields"] = "Shield faces",
        ["weapons"] = "Weapons", ["threat"] = "Threats and counters", ["ifcs"] = "Flight controls",
        ["config"] = "Configuration", ["vitals"] = "Suit vitals", ["environment"] = "Environment",
        ["personal"] = "Personal status", ["kit"] = "Armor and loadout", ["events"] = "Event log",
        ["jobs"] = "Active contracts", ["strip"] = "Annunciators",
        ["hull3d"] = "Ship hologram", ["pilot3d"] = "Pilot hologram",
        ["mfd1"] = "MFD 1", ["mfd2"] = "MFD 2", ["mfd3"] = "MFD 3", ["mfd4"] = "MFD 4"
    };
    internal static readonly Dictionary<string, string> Colors = new()
    {
        ["Default"] = "", ["Ice"] = "#78DEFA", ["Jade"] = "#65DEB7",
        ["Amber"] = "#F3BE72", ["Rose"] = "#F38E97", ["Lilac"] = "#BBACFF"
    };

    internal static string Shape(double width, double height) => (width / Math.Max(1, height)) switch
    {
        >= 2.4 => "Wide", >= 1.25 => "Screen", >= 0.8 => "Square", _ => "Tall"
    };

    internal static string Page(string key) => key[..key.LastIndexOf('.')];
    internal static string ShapeOf(string key) => key[(key.LastIndexOf('.') + 1)..];
    internal static bool Named(string page) => page.StartsWith("Custom/", StringComparison.Ordinal) &&
        page.Length is > 7 and <= 35 && !string.IsNullOrWhiteSpace(page[7..]) && !page.Any(char.IsControl);

    internal static List<Tile> Default(string key = "Flight.Screen")
    {
        var shape = ShapeOf(key);
        bool portrait = shape is "Tall" or "Square";
        int width = portrait ? 6 : shape == "Wide" ? 3 : 4;
        IEnumerable<Tile> Cards(params string[] ids) => ids.Select(id => new Tile(id, width));
        return Page(key) switch
        {
            "On Foot" => [new("vitals", width), new("pilot3d", width, 8),
                .. Cards("environment", "personal", "kit", "jobs", "events")],
            "Ground" => [.. Cards("drive", "hull3d", "self", "controls", "power", "jobs"), new("nav", 12)],
            "MFD" => [new("strip", 12), .. Enumerable.Range(1, 4).Select(n => new Tile($"mfd{n}", portrait ? 6 : 3, 6))],
            "Flight" => [.. new[] { "data", "hull3d", "systems", "flight" }.Select(id => new Tile(id, portrait ? 6 : 3)),
                new("nav", 12),
                .. Cards("landing", "quantum", "controls", "power", "weapons", "threat", "shields", "jobs")],
            _ when shape == "Tall" => [new("contract", 12), new("perf", 12), new("keys", 12), new("nav", 12)],
            _ => [new("perf", 6), new("contract", 6), new("keys", 12), new("nav", 12)]
        };
    }

    internal static int Minimum(string id) => id switch { "strip" => 12, "nav" or "keys" => 6, _ => 3 };
    internal static int MinimumRows(string id, int width) => id switch
    {
        "nav" or "strip" => 1, "keys" when width == 12 => 2, "contract" => 3, _ => 4
    };

    internal static bool Valid(BoardLayout? board) =>
        board?.Tiles is { Count: > 0 } tiles && tiles.Count <= Names.Count &&
        tiles.All(t => t?.Id != null && Names.ContainsKey(t.Id) && t.Width >= Minimum(t.Id) &&
            t.Width <= 12 && t.Height is >= 0 and <= MaxHeight && t.X >= 0 && t.X <= 12 - t.Width &&
            t.Y >= 0 && t.Y <= MaxRow && t.Accent != null && Colors.ContainsKey(t.Accent)) &&
        tiles.DistinctBy(t => t.Id).Count() == tiles.Count;

    internal static Dictionary<string, BoardLayout> Load(string? path)
    {
        Dictionary<string, BoardLayout> result = [];
        if (path == null) return result;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Array) ReadProfile("Flight.Screen", root);
            else if (root.ValueKind == JsonValueKind.Object)
                foreach (var item in root.EnumerateObject())
                    if (item.Name.Contains('.') && (Page(item.Name) is "Flight" or "On Foot" or "Ground" or "MFD" or "Custom" || Named(Page(item.Name))) &&
                        ShapeOf(item.Name) is "Wide" or "Screen" or "Square" or "Tall")
                        ReadProfile(item.Name, item.Value);

            void ReadProfile(string key, JsonElement value)
            {
                try
                {
                    var board = value.ValueKind == JsonValueKind.Array
                        ? new BoardLayout(value.Deserialize<List<Tile>>() ?? []) : value.Deserialize<BoardLayout>();
                    if (!Valid(board)) return;
                    if (Page(key) is "Flight" or "Ground" && board!.Tiles.Any(t => t.Id == "hull3d") &&
                        (value.ValueKind == JsonValueKind.Array || !value.TryGetProperty("Version", out _)))
                        board.Tiles.RemoveAll(t => t.Id == "heading");
                    result[key] = board!;
                }
                catch (JsonException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return result;
    }

    // Grow one cell per panel and pass so neighboring panels share each gap.
    internal static List<Tile> FillSpace(List<Tile> tiles)
    {
        var result = tiles.ToArray();
        int bottom = result.Max(t => t.Y + t.Rows);
        bool changed;
        do
        {
            changed = false;
            for (int i = 0; i < result.Length; i++)
            {
                var t = result[i];
                Tile[] choices =
                [
                    t with { Width = t.Width + 1, Height = t.Rows },
                    t with { Height = t.Rows + 1 },
                    t with { Width = t.Width + 1, X = t.X - 1, Height = t.Rows },
                    t with { Height = t.Rows + 1, Y = t.Y - 1 }
                ];
                foreach (var next in choices)
                {
                    if (next.X < 0 || next.Y < 0 || next.X + next.Width > 12 ||
                        next.Rows > MaxHeight || next.Y + next.Rows > bottom) continue;
                    var cell = new Cell(next, next.Y, next.X);
                    if (result.Any(r => r.Id != t.Id && cell.Overlaps(new(r, r.Y, r.X)))) continue;
                    result[i] = next;
                    changed = true;
                    break;
                }
            }
        } while (changed);
        return [.. result];
    }

    // Reserve the moved panel first. Other panels keep their columns and slide
    // down on collisions. Automatic packing instead scans for the first free area.
    internal static Cell[] Pack(List<Tile> tiles, bool fill, int priority = -1)
    {
        List<Cell> placed = [];
        var result = new Cell[tiles.Count];
        foreach (var index in Enumerable.Range(0, tiles.Count).OrderByDescending(i => !fill && i == priority))
        {
            var tile = tiles[index];
            int x = fill ? 0 : tile.X, y = fill ? 0 : tile.Y;
            var cell = new Cell(tile, y, x);
            while (placed.Any(cell.Overlaps))
            {
                if (fill && x + tile.Width < 12) x++;
                else
                {
                    if (fill) x = 0;
                    y++;
                    // A corrupted or fully stretched manual layout can leave no
                    // contiguous slot. A packed board always fits the row limit.
                    if (y > MaxRow && !fill) return Pack(tiles, true);
                }
                cell = new(tile, y, x);
            }
            result[index] = cell;
            placed.Add(cell);
        }
        return result;
    }
}
