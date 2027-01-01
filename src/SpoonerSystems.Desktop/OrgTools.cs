using Avalonia.Controls;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    internal static bool ValidParent(Dictionary<string, string> parents, string child, string parent)
    {
        HashSet<string> visited = [child];
        while (parent != "")
        {
            if (!visited.Add(parent)) return false;
            parent = parents.GetValueOrDefault(parent) ?? "";
        }
        return true;
    }

    internal Expander ChartEditor(JsonElement org)
    {
        var chart = org.Field("chart");
        var parents = chart.Field("par").ValueKind == JsonValueKind.Object ?
            chart.Field("par").Deserialize<Dictionary<string, string>>()! : new();
        var off = chart.Rows("off").Select(x => x.ToString()).ToHashSet();
        var branches = chart.Rows("br").Select(x => (id: x.Str("id"), name: x.Str("name"), color: x.Str("color"), want: Yes(x, "want"))).ToList();
        var people = org.Rows("members").Select(m => new Contact(m.Str("fid"), m.Str("name"))).ToList();
        var tree = new OrgDiagram();
        var source = new ComboBox { Width = 180 };
        var target = new ComboBox { Width = 180 };
        var name = Field("Branch name", 30);
        var status = Label(Appearance.Translate("Edit locally, then save the chart."));
        var picking = new CheckBox { Content = Appearance.Translate("Pick new leader") };
        source.SelectionChanged += (_, _) => tree.Select((source.SelectedItem as Contact)?.Id);
        void Move()
        {
            if (source.SelectedItem is not Contact a || target.SelectedItem is not Contact b) return;
            if (!ValidParent(parents, a.Id, b.Id) || off.Contains(b.Id))
            { status.Text = Appearance.Translate("Choose a parent outside this branch."); return; }
            parents[a.Id] = b.Id;
            off.Remove(a.Id);
            picking.IsChecked = false;
            status.Text = $"{a.Name} → {b.Name}";
            Draw();
        }
        void Draw()
        {
            var selected = (source.SelectedItem as Contact)?.Id;
            var boss = (target.SelectedItem as Contact)?.Id;
            var nodes = branches.Select(b => new Contact(b.id, "◆ " + b.name)).Concat(people)
                .Where(n => n.Id.Length > 0).DistinctBy(n => n.Id).ToArray();
            source.ItemsSource = nodes;
            target.ItemsSource = nodes.Where(n => !off.Contains(n.Id)).ToArray();
            tree.Draw(nodes, parents, off, node =>
            {
                if (picking.IsChecked == true && source.SelectedItem != null)
                {
                    if (off.Contains(node.Id)) { status.Text = Appearance.Translate("Not on the chart"); return; }
                    target.SelectedItem = node;
                    Move();
                }
                else source.SelectedItem = node;
            });
            source.SelectedItem = nodes.FirstOrDefault(n => n.Id == selected);
            target.SelectedItem = nodes.FirstOrDefault(n => n.Id == boss);
            tree.Select(selected);
        }
        Draw();
        var edit = Stack(Row(source, Label(Appearance.Translate("reports to")), target, Command("Move under…", Move), picking),
            tree, Row(name, Command("Add branch", () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || target.SelectedItem is not Contact boss) { status.Text = Appearance.Translate("Enter a name and choose who leads this branch."); return; }
            var key = "bn" + Guid.NewGuid().ToString("N")[..6];
            branches.Add((key, name.Text.Trim(), "#5fd8f5", false)); parents[key] = boss.Id; Draw();
        }), Command("Rename", () =>
        {
            if (source.SelectedItem is not Contact a || string.IsNullOrWhiteSpace(name.Text)) return;
            int index = branches.FindIndex(x => x.id == a.Id);
            if (index < 0) return;
            var b = branches[index]; branches[index] = (b.id, name.Text.Trim(), b.color, b.want); Draw();
        }), Command("Remove empty branch", () =>
        {
            if (source.SelectedItem is not Contact a || parents.ContainsValue(a.Id)) return;
            if (branches.RemoveAll(x => x.id == a.Id) > 0) { parents.Remove(a.Id); off.Remove(a.Id); Draw(); }
        })), status, Command("Save chart", () => OrgAction("chart", new
        {
            id = org.Str("id"),
            at = chart.Field("at"),
            par = parents,
            off,
            loose = Yes(chart, "loose"),
            br = branches.Select(b => new { b.id, b.name, b.color, b.want })
        })));
        return new Expander { Header = Appearance.Translate("Edit reporting structure"), Content = edit };
    }

    private void OrgTools(JsonElement org, Func<string, bool> can)
    {
        var id = org.Str("id");
        var goals = org.Field("goals");
        var confirm = Stack();
        Button Confirm(string title, Action send) => Command(title + "…", () =>
        {
            confirm.Children.Clear();
            confirm.Children.Add(Row(Label(title + "?"), Command("Confirm", () => { confirm.Children.Clear(); send(); }), Command("Cancel", confirm.Children.Clear)));
        });
        admin.Children.Add(confirm);
        if (can("chart") && org.Field("chart").Field("at").ValueKind != JsonValueKind.Undefined) admin.Children.Add(ChartEditor(org));
        if (Yes(goals.Field("teamMay"), "org"))
        {
            var title = Field("Team goal", 80);
            var count = new NumericUpDown { Minimum = 0, Maximum = 99999, Value = 1, Width = 110 };
            admin.Children.Add(Row(title, count, Command("Post team goal", () =>
            {
                if (!string.IsNullOrWhiteSpace(title.Text)) OrgAction("team", new { id, act = "add", bid = "", kind = "own", name = title.Text.Trim(), note = "", n = (int)(count.Value ?? 1), open = true, days = 0 });
            })));
        }
        foreach (var goal in goals.Rows("team").Where(g => Yes(g, "edit")))
        {
            var tid = goal.Str("id");
            admin.Children.Add(Row(Label(goal.Str("name")), Command(Yes(goal, "done") ? "Reopen" : "Complete", () => OrgAction("team", new { id, act = "tick", tid })),
                Confirm(Appearance.Translate("Remove ") + goal.Str("name"), () => OrgAction("team", new { id, act = "del", tid }))));
        }
        foreach (var request in goals.Rows("signs").Concat(goals.Rows("reqs").Where(r => Yes(r, "can"))))
        {
            var to = request.Str("fid");
            var g = request.Str("g");
            void Answer(bool yes)
            {
                if (g != "") OrgAction("goalsign", new { id, to, g, yes });
                else OrgAction("promoans", new { id, to, yes });
            }
            var caption = request.Str("name") + " · " + (g == "" ? "Promotion" : request.Str("goal"));
            admin.Children.Add(Row(Label(caption), Confirm(Appearance.Translate("Approve") + " " + caption, () => Answer(true)), Confirm(Appearance.Translate("Decline") + " " + caption, () => Answer(false))));
        }
        if (can("goals") && goals.Field("set").Field("steps").ValueKind == JsonValueKind.Object)
            admin.Children.Add(RankGoals(org));
        var feed = org.Field("feed");
        if (!can("feed") || feed.ValueKind != JsonValueKind.Object) return;
        var panel = Stack(Label(Appearance.Translate("The party service stores the webhook. A test sends a real Discord message.")));
        foreach (var ch in new[] { "lead", "org" })
        {
            var url = Field("Discord webhook URL", 200);
            url.PasswordChar = '●';
            var label = Appearance.Translate(ch == "lead" ? "Officers" : "Organization");
            panel.Children.Add(Row(Label(label), url, Command("Connect", () =>
            {
                var value = url.Text?.Trim() ?? "";
                if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "discord.com" || !uri.AbsolutePath.StartsWith("/api/webhooks/"))
                { orgState.Text = Appearance.Translate("Enter a Discord webhook URL."); return; }
                url.Text = "";
                OrgAction("feedset", new { id, ch, url = value });
            })));
            if (Yes(feed.Field(ch), "on")) panel.Children.Add(Row(Label(Appearance.Translate("Connected · ") + feed.Field(ch).Str("tail")),
                Confirm(Appearance.Translate("Send test to ") + label, () => OrgAction("feedtest", new { id, ch })),
                Confirm(Appearance.Translate("Disconnect ") + label, () => OrgAction("feedset", new { id, ch, off = true }))));
        }
        if (feed.Field("ev").ValueKind == JsonValueKind.Object)
        {
            var events = JsonNode.Parse(feed.Field("ev").GetRawText())!.AsObject();
            foreach (var (key, value) in events)
            {
                if (value is not JsonArray { Count: >= 2 } flags) continue;
                var row = Row(Label(key), Check("Officers", flags[0]?.ToString() == "1", v => flags[0] = v ? 1 : 0));
                if (key is not ("removed" or "banned")) row.Children.Add(Check("Organization", flags[1]?.ToString() == "1", v => flags[1] = v ? 1 : 0));
                panel.Children.Add(row);
            }
            panel.Children.Add(Command("Save notification choices", () => OrgAction("feedon", new { id, ev = events })));
        }
        admin.Children.Add(new Expander { Header = Appearance.Translate("Discord notifications"), Content = panel });
    }

    private Control RankGoals(JsonElement org)
    {
        var ranks = org.Rows("ranks").ToArray();
        var mine = org.Field("mine");
        var level = Array.FindIndex(ranks, r => r.Str("id") == mine.Str("rank"));
        var body = Stack();
        for (int i = 2; i < ranks.Length; i++)
        {
            if (!Yes(mine, "leader") && (level < 0 || i - 1 <= level)) continue;
            var step = ranks[i].Str("id");
            var rules = org.Field("goals").Field("set").Field("steps").Field(step);
            var goals = rules.Rows("goals").Select(g => JsonNode.Parse(g.GetRawText())!.AsObject()).ToList();
            var list = Stack();
            void Refresh()
            {
                list.Children.Clear();
                foreach (var goal in goals)
                {
                    var text = (goal["name"] ?? goal["kind"])?.ToString();
                    list.Children.Add(Row(Label($"{text}   {goal["n"]}"), Command("Remove", () => { goals.Remove(goal); Refresh(); })));
                }
            }
            Refresh();
            var title = Field("New requirement", 80);
            string[] kinds = ["own", "days", "ops", "led", "beacons", "contracts"];
            var kind = Choice("Requirement", kinds, 0, _ => { });
            var count = new NumericUpDown { Minimum = 1, Maximum = 9999, Value = 1, Width = 100 };
            var review = Stack();
            var mode = Choice("Promotion", ["Request approval", "Automatic"], rules.Str("mode") == "auto" ? 1 : 0, _ => { });
            var need = new NumericUpDown { Minimum = 0, Maximum = 100, Value = (decimal)Math.Clamp(rules.Field("need").Num(), 0, 100), Width = 95 };
            var pending = Label("");
            var editor = Stack(list, Row(kind, title, count, Command("Add", () =>
            {
                var type = kinds[kind.SelectedIndex];
                if (type == "own" && string.IsNullOrWhiteSpace(title.Text)) { pending.Text = Appearance.Translate("Name the requirement."); return; }
                var goal = new JsonObject { ["kind"] = type, ["n"] = (int)(count.Value ?? 1) };
                if (type == "own")
                {
                    goal["name"] = title.Text!.Trim(); goal["who"] = "boss"; goal["proof"] = "none";
                    goal["n"] = 0;
                }
                goals.Add(goal); title.Text = ""; Refresh();
            })), Row(mode, Label(Appearance.Translate("Required count · 0 means all")), need), pending, review);
            editor.Children.Add(Command("Review rank changes", () =>
            {
                review.Children.Clear();
                if (need.Value > goals.Count) { pending.Text = Appearance.Translate("Required count exceeds the list."); return; }
                var data = new
                {
                    id = org.Str("id"),
                    step,
                    goals = goals.Select(g => g.DeepClone()).ToArray(),
                    need = (int)(need.Value ?? 0),
                    mode = mode.SelectedIndex == 0 ? "ask" : "auto",
                    levels = rules.Field("levels").ValueKind == JsonValueKind.Array ?
                    rules.Field("levels") : JsonSerializer.SerializeToElement(new[] { new { n = 1, rank = ranks[1].Field("id") } })
                };
                review.Children.Add(Row(Label(goals.Count == 0 ? Appearance.Translate("Remove all requirements?") : $"{Appearance.Translate("Save")} {goals.Count} {Appearance.Translate("requirements")} · {mode.SelectedItem}?"),
                    Command("Confirm", () => { review.Children.Clear(); OrgAction("goalset", data); }), Command("Cancel", review.Children.Clear)));
            }));
            body.Children.Add(new Expander { Header = ranks[i].Str("name") + " → " + ranks[i - 1].Str("name"), Content = editor });
        }
        return new Expander { Header = Appearance.Translate("Rank requirements"), Content = body };
    }
}
