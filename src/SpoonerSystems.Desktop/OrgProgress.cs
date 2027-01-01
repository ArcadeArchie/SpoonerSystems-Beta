using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    internal static IEnumerable<string> ReportingLines(JsonElement org)
    {
        var chart = org.Field("chart");
        var nodes = chart.Rows("br").Concat(org.Rows("members")).ToArray();
        var names = new Dictionary<string, string>();
        foreach (var node in nodes)
        {
            var key = node.Str("fid") is { Length: > 0 } fid ? fid : node.Str("id");
            if (key.Length > 0) names[key] = node.Str("name");
        }
        foreach (var (key, name) in names)
        {
            var parent = chart.Field("par").Str(key);
            if (names.TryGetValue(parent, out var boss)) yield return $"{name}   →   {boss}";
        }
    }

    private void ShowOrgProgress(JsonElement org)
    {
        var lines = ReportingLines(org).ToArray();
        if (lines.Length > 0)
        {
            var chart = Stack();
            foreach (var line in lines) chart.Children.Add(Label(line));
            admin.Children.Add(new Avalonia.Controls.Expander { Header = Appearance.Translate("Reporting structure"), Content = chart });
        }
        var goals = org.Field("goals");
        var personal = goals.Field("me");
        var id = org.Str("id");
        foreach (var (team, entries) in new[] { (true, goals.Rows("team")), (false, personal.Rows("goals")) })
        {
            if (!entries.Any()) continue;
            admin.Children.Add(Label(Appearance.Translate(team ? "Team goals" : "Rank goals"), "section"));
            foreach (var goal in entries)
            {
                var done = Yes(goal, "done");
                var key = goal.Str("id");
                var progress = goal.Field("n").Num() > 0 ? $"   ·   {goal.Str("have")} / {goal.Str("n")}" : "";
                var row = Row(Label((done ? "✓  " : "") + goal.Str("name") + progress));
                if (!team && !done && goal.Str("kind") == "own" && goal.Str("who") != "self")
                {
                    var evidence = Field("Evidence for reviewer", 120);
                    row.Children.Add(evidence);
                    row.Children.Add(Command("Request sign-off", () => OrgAction("goalask", new { id, g = key, note = evidence.Text ?? "" })));
                }
                if (!team && goal.Str("kind") == "own" && goal.Str("who") == "self" && progress == "")
                    row.Children.Add(Command(done ? "Undo" : "Mark done", () => OrgAction("goaltick", new { id, g = key, off = done })));
                if (team && !done && Yes(goal, "add"))
                    row.Children.Add(Command("Add one", () => OrgAction("team", new { id, act = "plus", tid = key, d = 1 })));
                admin.Children.Add(row);
                if (goal.Str("note") is { Length: > 0 } note) admin.Children.Add(Label(note));
            }
        }
        if (Yes(personal, "ready") && personal.Str("mode") == "ask" && personal.Field("req").ValueKind is JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined)
            admin.Children.Add(Command("Request promotion", () => OrgAction("promoask", new { id })));
    }
}
