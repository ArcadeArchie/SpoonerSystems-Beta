using System.Text.Json.Nodes;

namespace SpoonerSystems.Server;

internal sealed class ContractVisibility(LogData data)
{
    private sealed class Removed
    {
        public List<string> Mids { get; set; } = [];
        public List<string[]> Titles { get; set; } = [];
    }

    private readonly Removed removed = data.Read<Removed>("contracts-removed");
    private static string Title(Dictionary<string, object> job) => ((string)job["title"]).ToLowerInvariant();
    private bool Hidden(Dictionary<string, object> job) => removed.Mids.Contains((string)job["mid"]);
    private string[] Off(MissionList list) => list.Missions.Where(Hidden).Select(Title)
        .Concat(removed.Titles.Where(pair => pair.Length == 2 && pair[0] == list.Session).Select(pair => pair[1])).ToArray();

    public IResult Change(MissionList list, JsonObject request)
    {
        var mid = request["mid"].Text() ?? "";
        var title = request["title"].Text()?.Trim().ToLowerInvariant() ?? "";
        if (request["back"]?.GetValueKind() == System.Text.Json.JsonValueKind.True)
        {
            removed.Mids.RemoveAll(id => list.Missions.Any(job => (string)job["mid"] == id));
            removed.Titles.RemoveAll(pair => pair.Length == 2 && pair[0] == list.Session);
        }
        else if (Guid.TryParseExact(mid, "D", out _))
        {
            if (!removed.Mids.Contains(mid)) removed.Mids.Add(mid);
            removed.Mids = removed.Mids.TakeLast(300).ToList();
        }
        else if (title != "")
        {
            title = title[..Math.Min(200, title.Length)];
            if (!removed.Titles.Any(pair => pair.SequenceEqual([list.Session, title])))
                removed.Titles.Add([list.Session, title]);
            removed.Titles = removed.Titles.TakeLast(50).ToList();
        }
        else return Results.BadRequest(new { ok = false, why = "which contract?" });
        data.Save("contracts-removed", removed);
        return Results.Ok(new { ok = true, removed = Off(list).Length });
    }

    public object Helper(MissionList list, bool game)
    {
        var titles = Off(list);
        return new
        {
            ok = true, source = "log", missions = game ? list.Missions.Where(m => !Hidden(m)).ToArray() : [],
            tracked = (string?)null, game, removed = new { n = titles.Length, titles }, list.Ended
        };
    }
}
