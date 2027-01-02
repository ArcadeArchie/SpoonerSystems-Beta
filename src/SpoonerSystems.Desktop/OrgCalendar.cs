using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    internal static bool OperationTime(string? text, out long at)
    {
        at = 0;
        if (!DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time) || TimeZoneInfo.Local.IsInvalidTime(time)) return false;
        at = new DateTimeOffset(time).ToUnixTimeMilliseconds();
        return true;
    }

    private Control Calendar(JsonElement org, bool canPost)
    {
        var list = Stack();
        var id = org.Str("id");
        var repeats = Yes(org, "reps");
        if (canPost) list.Children.Add(new Expander { Header = Appearance.Translate("Post operation"), Content = OperationEditor(id, repeats, default) });
        foreach (var item in org.Rows("ops").Concat(org.Rows("allyOps")).OrderBy(o => o.Field("at").Num()))
        {
            var op = item.Str("id");
            if (item.Field("at").Num() is not (> 0 and < 253402300800000d) || op == "") continue;
            var at = DateTimeOffset.FromUnixTimeMilliseconds((long)item.Field("at").Num()).LocalDateTime;
            if (at.AddMinutes(Math.Clamp(item.Field("dur").Num(), 0, 360)) < DateTime.Now) continue;
            var host = item.Field("org").Str("id");
            var suffix = item.Str("rep") switch { "week" => "Every week", "month" => "Every month", _ => "" };
            var people = item.Rows("rs").ToArray();
            Button Respond(string label, string st, int slot = -1) => Command(label, () =>
                OrgAction("rsvp", new { id = host == "" ? id : host, op, st, slot }));
            var details = Stack(Label($"{item.Str("act")} · {item.Str("sys")} · {item.Str("dur")} min · {item.Str("meet")}\n{item.Str("note")}"),
                Label($"{people.Count(x => x.Str("st") == "yes")} going · {people.FirstOrDefault(x => Yes(x, "me")).Str("st")}"),
                Row(Respond("Going", "yes"), Respond("Maybe", "maybe"), Respond("Can't make it", "no")));
            int slot = 0;
            foreach (var role in item.Rows("roles"))
            {
                var full = people.Count(p => p.Str("st") == "yes" && p.Field("slot").ValueKind==JsonValueKind.Number && p.Field("slot").Num() == slot) >= role.Field("n").Num();
                details.Children.Add(Respond($"{role.Str("name")} · {(full ? "Standby" : "Going")}", full ? "standby" : "yes", slot++));
            }
            details.Children.Add(OperationRoster(item,host==""?id:host,at));
            if (Yes(item, "edit") && host == "")
                details.Children.Add(new Expander { Header = Appearance.Translate("Edit operation"), Content = OperationEditor(id, repeats, item) });
            list.Children.Add(new Expander { Header = $"{at:g}   {item.Str("title")}   {Appearance.Translate(suffix)}", Content = details });
        }
        if (list.Children.Count == 0) list.Children.Add(Label("No upcoming operations."));
        return new Expander { Header = Appearance.Translate("Calendar"), Content = list };
    }

    private Control OperationEditor(string id, bool repeats, JsonElement item)
    {
        var op = item.Str("id");
        var start = op == "" ? DateTime.Today.AddDays(1).AddHours(20) :
            DateTimeOffset.FromUnixTimeMilliseconds((long)item.Field("at").Num()).LocalDateTime;
        var title = Field("Operation title", 60); title.Text = item.Str("title");
        var meet = Field("Meeting place", 50); meet.Text = item.Str("meet");
        var note = Field("Notes", 50); note.Text = item.Str("note");
        var time = Field("yyyy-MM-dd HH:mm", 16); time.Text = start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        string[] systems = ["any", "stanton", "pyro", "nyx"], acts = [.. Activities, "pvp", "ac", "other"], repeat = ["", "week", "month"];
        int[] lengths = [30, 60, 90, 120, 180, 240, 360];
        var system = Choice("System", systems, Array.IndexOf(systems, item.Str("sys")), _ => { });
        var activity = Choice("Activity", acts, Array.IndexOf(acts, item.Str("act")), _ => { });
        var duration = Choice("Duration", lengths.Select(n => n + " min").ToArray(), op == "" ? 3 : Array.IndexOf(lengths, (int)item.Field("dur").Num()), _ => { });
        var frequency = Choice("Repeat", ["Once", "Every week", "Every month"], Array.IndexOf(repeat, item.Str("rep")), _ => { });
        frequency.IsVisible = repeats;
        var party = Check("Operation party", item.Field("party").ValueKind != JsonValueKind.False, _ => { });
        var allies = Check("Allow allies", item.Field("allies").ValueKind != JsonValueKind.False, _ => { });
        var slots = Stack();
        var roles = new List<(TextBox Name, NumericUpDown Count)>();
        void Role(string label, int size)
        {
            if (roles.Count >= 8) return;
            var name = Field("Role", 20); name.Text = label;
            var count = new NumericUpDown { Minimum = 1, Maximum = 20, Width = 100, Value = Math.Clamp(size, 1, 20) };
            roles.Add((name, count));
            slots.Children.Add(Row(name, count, Command("Clear", () => name.Text = "")));
        }
        foreach (var role in item.Rows("roles")) Role(role.Str("name"), (int)role.Field("n").Num());
        var message = Label("");
        var confirm = Stack();
        void Submit(bool all)
        {
            if ((title.Text?.Trim().Length ?? 0) < 3 || !OperationTime(time.Text, out var at) ||
                op == "" && at <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            { message.Text = "Enter a title and a valid local start time. New operations must be in the future."; return; }
            var body = new Dictionary<string, object?>
            {
                ["id"] = id,
                ["title"] = title.Text!.Trim(),
                ["at"] = at,
                ["dur"] = lengths[duration.SelectedIndex],
                ["act"] = acts[activity.SelectedIndex],
                ["sys"] = systems[system.SelectedIndex],
                ["meet"] = meet.Text ?? "",
                ["note"] = note.Text ?? "",
                ["allies"] = allies.IsChecked == true,
                ["party"] = party.IsChecked == true,
                ["roles"] = roles.Where(r => !string.IsNullOrWhiteSpace(r.Name.Text)).Select(r => new { name = r.Name.Text!.Trim(), n = (int)(r.Count.Value ?? 1) }).ToArray()
            };
            if (op != "") body["op"] = op;
            if (repeats && (op == "" || all || item.Str("rep") == ""))
            {
                var rep = repeat[frequency.SelectedIndex];
                body["rep"] = rep;
                body["tz"] = rep == "" ? "" : TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var zone) ? zone : TimeZoneInfo.Local.Id;
            }
            OrgAction("op", body);
        }
        Button Cancel(string label, bool all) => Command(label, () =>
        {
            confirm.Children.Clear();
            confirm.Children.Add(Row(Label(label + "?"), Command("Confirm", () => OrgAction("opdel", new { id, op, all })), Command("Back", confirm.Children.Clear)));
        });
        var series = item.Str("rep") != "";
        var actions = Row(Command(op == "" ? "Post operation" : series ? "Save just this one" : "Save changes", () => Submit(false)));
        if (series) actions.Children.Add(Command("Save this and all later", () => Submit(true)));
        if (op != "") actions.Children.Add(Cancel(series ? "Cancel just this one" : "Cancel operation", false));
        if (series) actions.Children.Add(Cancel("Cancel this and all later", true));
        return Stack(Row(title, activity, system), Row(Label("Local time · yyyy-MM-dd HH:mm"), time, duration, frequency),
            Row(meet, note), Row(party, allies, Command("Add role", () => Role("", 1))), slots, actions, message, confirm);
    }
}
