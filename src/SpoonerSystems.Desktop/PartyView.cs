using Avalonia.Controls;
using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    private readonly CheckBox away = new() { Content = Appearance.Translate("Away") };
    private readonly TextBlock speech = Label("", "cyan");
    private readonly HashSet<string> awayFriends = [];
    private string? partyShape;
    private readonly List<Action<Dictionary<string, JsonElement>>> meters = [];
    private double nextPublish, nextIdle;

    private void UpdateParty(Snapshot snapshot, double now)
    {
        if (!relay.Online) return;
        if (now >= nextIdle)
        {
            nextIdle = now + 5;
            relay.Away = away.IsChecked == true || SocialClient.Idle();
        }
        if (relay.PartyCode == null || now < nextPublish) return;
        nextPublish = now + 1;
        relay.SharedState = SocialClient.State(snapshot, shareFleet.IsChecked == true, relay.Away);
    }

    private void ReceiveSpeech(string from, int index, string to)
    {
        var roster = relay.Roster.Rows("members").ToArray();
        var sender = roster.FirstOrDefault(p => p.Str("id") == from).Str("name");
        if (sender == "") return;
        var target = roster.FirstOrDefault(p => p.Str("id") == to).Str("name");
        speech.Text = sender + (target == "" ? "" : " → " + target) + " · " + Appearance.Translate(SocialClient.Messages[index]);
        main.Feedback(speech.Text);
    }

    // Only combine crew when the owner and ship match. Two pilots in the
    // same model at the same port may be in different vehicles.
    internal static string CrewKey(JsonElement person)
    {
        var aboard = person.Field("state").Field("aboard");
        return aboard.Str("owner") != "" && aboard.Str("ship") != "" ?
            JsonSerializer.Serialize(new[] { aboard.Str("owner"), aboard.Str("ship") }).ToLowerInvariant() : person.Str("id");
    }

    private Control CrewBoard(JsonElement[] people)
    {
        var panel = Stack();
        var ids = people.Select(m => m.Str("id")).ToArray();
        var state = people.Select(m => m.Field("state")).FirstOrDefault(s => s.Str("model") != "" || s.Field("aboard").Str("model") != "");
        var model = state.Str("model") != "" ? state.Str("model") : state.Field("aboard").Str("model");
        var ship = state.Str("ship") != "" ? state.Str("ship") : state.Field("aboard").Str("ship");
        if (ship != "") panel.Children.Add(Label(ship + "   ·   " + string.Join(" / ", people.Select(p => p.Str("name"))), "cyan"));
        var gauges = Row();
        var bars = new List<(TextBlock Text, ProgressBar Bar)>();
        void Gauge(string name, double value, int i)
        {
            if (i == bars.Count)
            {
                var bar = new ProgressBar { Width = 98, Maximum = 100 };
                var text = Label("");
                var gauge = Stack(text, bar);
                gauge.Margin = new Avalonia.Thickness(0, 0, 12, 4);
                gauges.Children.Add(gauge);
                bars.Add((text, bar));
            }
            var (title, meter) = bars[i];
            meter.Value = Math.Clamp(value, 0, 100);
            meter.Foreground = value < 25 ? DashboardTheme.Red : value < 55 ? DashboardTheme.Amber : DashboardTheme.Teal;
            title.Text = $"{name} {meter.Value:0}%";
        }
        meters.Add(roster =>
        {
            var live = ids.Select(id => roster[id]).Where(m => !Yes(m, "off")).Select(p => p.Field("state"))
                .OrderByDescending(s => s.Str("role") == "pilot").FirstOrDefault(s => s.Field("hull").ValueKind == JsonValueKind.Number ||
                    s.Rows("faces").Any() || s.Field("shield").ValueKind == JsonValueKind.Number);
            int i = 0;
            if (live.Field("hull").ValueKind == JsonValueKind.Number) Gauge("Hull", live.Field("hull").Num(), i++);
            if (live.Field("shield").ValueKind == JsonValueKind.Number) Gauge("Shield", live.Field("shield").Num(), i++);
            int face = 0;
            foreach (var value in live.Rows("faces").Take(6))
            {
                face++;
                if (value.ValueKind == JsonValueKind.Number) Gauge("Face " + face, value.Num(), i++);
            }
            for (int j = 0; j < gauges.Children.Count; j++) gauges.Children[j].IsVisible = j < i;
            gauges.IsVisible = i > 0;
        });
        panel.Children.Add(gauges);
        if (model != "" && !main.Shell.Lite)
        {
            var view = new HologramView { Height = 240, Width = 390 };
            view.Selector.IsVisible = false;
            var inspect = new Expander { Header = Appearance.Translate("Inspect ship") + " · " + string.Join(", ", people.Select(p => p.Str("name"))), Content = view };
            inspect.Expanded += (_, _) => view.Inspect(model);
            panel.Children.Add(inspect);
        }
        return panel;
    }

    private void PartyMembers(JsonElement doc)
    {
        shareFleet.IsEnabled = relay.PartyCode != null;
        if (!shareFleet.IsEnabled)
        {
            shareFleet.IsChecked = false;
            speech.Text = "";
        }
        var members = doc.Rows("members").Where(m => m.Str("id") != "").DistinctBy(p => p.Str("id")).Take(100).ToArray();
        var roster = members.ToDictionary(p => p.Str("id"));
        var squads = doc.Rows("squads").Select(s => s.ToString()).Where(s => s.Length == 1 && s[0] is >= 'A' and <= 'F').Distinct().ToArray();
        // Keep expanded hulls, camera position and message drafts across telemetry updates.
        var shape = JsonSerializer.Serialize(new
        {
            relay.PartyCode,
            relay.Private,
            leader = doc.Str("leader"),
            squads,
            members = members.Select(p => new[]{p.Str("id"),p.Str("fid"),p.Str("name"),p.Str("squad"),p.Str("away"),p.Str("off"),
                p.Field("state").Str("role"),p.Field("state").Str("ship"),p.Field("state").Str("model"),p.Field("state").Str("idle"),
                p.Field("state").Str("loc"),p.Field("state").Str("sys"),p.Field("state").Str("shard"),p.Field("state").Str("aboard")})
        });
        if (shape != partyShape)
        {
            partyShape = shape;
            meters.Clear();
            partyRows.Children.Clear();
            main.Navigation.SetParty(doc);
            UpdatePartyStatus();
            if (relay.PartyCode == null) return;
            if (relay.Leader)
            {
                var tools = Row(Command(relay.Private ? "Allow member invites" : "Make private", () => Social(() => relay.PartyCommand("private", on: !relay.Private))));
                if (squads.Length < 6) tools.Children.Add(Command("New squad", () => Social(() => relay.PartyCommand("squad-new"))));
                var confirm = Row();
                tools.Children.Add(Command("Disband…", () =>
                {
                    confirm.Children.Clear();
                    confirm.Children.Add(Row(Command("End party for everyone", () => Social(() => relay.PartyAction("disband"))), Command("Cancel", confirm.Children.Clear)));
                }));
                partyRows.Children.Add(tools);
                partyRows.Children.Add(confirm);
            }
            var recipients = members.Where(p => p.Str("id") != relay.MemberId).ToArray();
            var target = Choice("Address message", ["Party", .. recipients.Select(p => p.Str("name"))], 0, _ => { });
            var message = Choice("Quick message", SocialClient.Messages, 0, _ => { });
            partyRows.Children.Add(Row(target, message, Command("Send quick message", () => Social(() => relay.PartyCommand("say",
                target.SelectedIndex > 0 ? recipients[target.SelectedIndex - 1].Str("id") : null, message: message.SelectedIndex)))));
            foreach (var crew in members.GroupBy(CrewKey))
            {
                partyRows.Children.Add(CrewBoard(crew.ToArray()));
                foreach (var person in crew)
                {
                    var id = person.Str("id");
                    var state = person.Field("state");
                    var text = string.Join("   ·   ", new[]{person.Str("name"),id==doc.Str("leader")?"Leader":"",person.Str("squad") is {Length:>0} sq?"Squad "+sq:"",
                        Yes(person,"off")?"Offline":Yes(person,"away")||Yes(state,"idle")?"Away":"",state.Str("role"),state.Str("ship")}.Where(s => s != ""));
                    var row = Row(Label(text));
                    if (NavigationView.PartyLocation(person) is { } site) row.Children.Add(Command(site.Name, () => main.Navigation.OpenParty(site)));
                    if (relay.Leader && squads.Length > 0)
                    {
                        var choice = Choice("Squad", ["No squad", .. squads], Array.IndexOf(squads, person.Str("squad")) + 1, _ => { });
                        row.Children.Add(choice);
                        row.Children.Add(Command("Assign", () => Social(() => relay.PartyCommand("squad-set", id, choice.SelectedIndex > 0 ? squads[choice.SelectedIndex - 1] : null))));
                    }
                    if (id == relay.MemberId && person.Str("squad") != "")
                        row.Children.Add(Command("Leave squad", () => Social(() => relay.PartyCommand("squad-set", id))));
                    if (relay.Leader && id != relay.MemberId)
                    {
                        row.Children.Add(Command("Promote", () => Social(() => relay.PartyAction("promote", id))));
                        row.Children.Add(Command("Remove", () => Social(() => relay.PartyAction("kick", id))));
                    }
                    partyRows.Children.Add(row);
                }
            }
        }
        foreach (var update in meters) update(roster);
    }

    private void UpdatePartyStatus() => partyStatus.Text = relay.PartyCode == null ? Appearance.Translate("No active party") :
        (relay.Private ? "Private · leader invites only   ·   " : "") + Appearance.Translate("Party code   ") + relay.PartyCode;
}
