using Avalonia.Controls;
using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    private readonly CheckBox automaticParties = new() { Content = Appearance.Translate("Automatically host scheduled operation parties this session") };
    private readonly HashSet<(string Org, string Op)> hosted = [];

    private Control Diplomacy(JsonElement org, bool manage)
    {
        var id = org.Str("id");
        var dip = org.Field("dip");
        var rows = Stack();
        var confirmation = Stack();
        void Add(StackPanel panel, JsonElement other, string relation)
        {
            var target = other.Str("id");
            if (target == "" || target == id) return;
            var name = other.Str("tag") + " · " + other.Str("name");
            var row = Row(Label(name));
            void Action(string title, string act) => row.Children.Add(Command(title, () =>
            {
                var data = new { id, other = target, act };
                if (act is not ("end" or "hostile")) { OrgAction("dip", data); return; }
                confirmation.Children.Clear();
                confirmation.Children.Add(Row(Label(title + " · " + name + "?"), Command("Confirm", () => OrgAction("dip", data)), Command("Cancel", confirmation.Children.Clear)));
                confirmation.BringIntoView();
            }));
            if (manage) switch (relation)
                {
                    case "ally": Action("End alliance", "end"); break;
                    case "hostile": Action("Clear hostile status", "clear"); break;
                    case "ask": Action("Withdraw request", "withdraw"); break;
                    case "asked": Action("Accept alliance", "accept"); Action("Decline", "decline"); break;
                    default: Action("Request alliance", "ask"); Action("Mark hostile", "hostile"); break;
                }
            panel.Children.Add(row);
        }
        foreach (var (key, title, relation) in new[]{("asks","Incoming requests","asked"),("asked","Waiting for reply","ask"),
            ("allies","Allies","ally"),("hostile","Hostile organizations","hostile")})
        {
            if (!dip.Rows(key).Any()) continue;
            rows.Children.Add(Label(Appearance.Translate(title), "cyan"));
            foreach (var other in dip.Rows(key)) Add(rows, other, relation);
        }
        if (rows.Children.Count == 0) rows.Children.Add(Label("No relationships listed."));
        if (manage)
        {
            var query = Field("Name or tag", 32);
            var results = Stack();
            rows.Children.Add(Row(query, Command("Find organization", () => Run(orgState, async () =>
            {
                var data = await relay.Call("org/find", new { dip = true, from = id, q = query.Text?.Trim() ?? "", sort = "online" });
                results.Children.Clear();
                foreach (var other in data.Rows("orgs")) Add(results, other, other.Str("rel"));
                if (results.Children.Count == 0) results.Children.Add(Label("No other organizations found."));
            }))));
            rows.Children.Add(results);
            rows.Children.Add(confirmation);
        }
        return new Expander { Header = Appearance.Translate("Diplomacy"), Content = rows };
    }

    private void HostOperation(string id, string op, TextBlock status)
    {
        if (id == "" || op == "" || !hosted.Add((id, op))) return;
        Run(status, async () =>
        {
            try
            {
                await relay.OperationParty(id, op, false);
                status.Text = Appearance.Translate("Operation party started. Invitations sent.");
                if (status == orgState) LoadOrgs(true);
            }
            catch { hosted.Remove((id, op)); throw; }
        });
    }

    private void OperationRequest(JsonElement message)
    {
        var id = message.Str("id");
        var op = message.Str("op");
        if (id == "" || op == "" || hosted.Contains((id, op))) return;
        if (automaticParties.IsChecked == true) { HostOperation(id, op, socialStatus); return; }
        var prompt = Row(Label(message.Str("tag") + " · Scheduled party ready"));
        prompt.Children.Add(Command("Host and invite attendees", () => { HostOperation(id, op, socialStatus); inbox.Children.Remove(prompt); }));
        prompt.Children.Add(Command("Dismiss", () => inbox.Children.Remove(prompt)));
        inbox.Children.Add(prompt);
    }

    private Control OperationRoster(JsonElement item, string id, DateTime at)
    {
        var panel = Stack();
        var people = item.Rows("rs").ToArray();
        var roles = item.Rows("roles").Select(r => r.Str("name")).ToArray();
        var op = item.Str("id");
        var me = people.FirstOrDefault(p => Yes(p, "me")).Str("st");
        foreach (var (state, heading) in new[] { ("yes", "Going"), ("standby", "Standby"), ("maybe", "Maybe"), ("no", "Declined") })
        {
            var names = people.Where(p => p.Str("st") == state).OrderBy(p => p.Field("at").Num()).Select(p =>
            {
                var role = p.Field("slot") is { ValueKind: JsonValueKind.Number } s && s.TryGetInt32(out int n) && n >= 0 && n < roles.Length ? " · " + roles[n] : "";
                return p.Str("name") + role + (Yes(p, "me") ? " (you)" : "");
            }).ToArray();
            if (names.Length > 0) panel.Children.Add(Label(Appearance.Translate(heading) + "   " + string.Join(" / ", names)));
        }
        if (Yes(item, "pon"))
        {
            var row = Row(Label("Party hosted by " + item.Str("phost")));
            if (Yes(item, "pin")) row.Children.Add(Label("You are in this party."));
            else if (me is not ("" or "no")) row.Children.Add(Command("Join operation party", () => Run(orgState, async () =>
            {
                await relay.OperationParty(id, op, true);
                Select("Social");
            })));
            panel.Children.Add(row);
        }
        else if (Yes(item, "edit") || me == "yes")
        {
            if (Yes(item, "party")) panel.Children.Add(Label("Scheduled party · 15 minutes before start"));
            if (at <= DateTime.Now.AddHours(1)) panel.Children.Add(Command("Host now and invite attendees", () => HostOperation(id, op, orgState)));
        }
        return panel;
    }
}
