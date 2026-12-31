// Adapted from the private 0.2.11 SpoonerSystems.cs Windows screen readers.
// The glyph tables and thresholds match the supported game HUDs.
#nullable disable
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop.Scanning;
// The lists, read again and again, into one answer. The rock's: each number counts once it has been read the same twice (the
// commonest if they differ), and "?" until then. The hold's changes as it fills, so two looks running have to agree.
sealed class ListVotes
{
    readonly Dictionary<string, Dictionary<string, int>> votes = new Dictionary<string, Dictionary<string, int>>();
    string[] was; string[] hold;                    // the hold: used, then name, quality, amount for each row
    string said = ""; int saidAt;
    public bool Done;                               // every one of the rock's numbers is sure
    public void NewRock() { votes.Clear(); Done = false; }
    static bool Blank(string s) { return s == "" || s == "?"; }
    void Vote(string k, string v) { if (Blank(v)) return; Dictionary<string, int> d; if (!votes.TryGetValue(k, out d)) votes[k] = d = new Dictionary<string, int>(); int n; d.TryGetValue(v, out n); d[v] = n + 1; }
    string Top(string k, int least)
    {
        Dictionary<string, int> d; string b = "?"; int n = least - 1; if (!votes.TryGetValue(k, out d)) return b;
        foreach (var e in d) if (e.Value > n) { n = e.Value; b = e.Key; }
        return b;
    }
    // How big the hold is: the same from one look to the next, so it's the size read most often, never the latest one. Old looks fade,
    // so another ship's hold takes over
    readonly Dictionary<string, float> caps = new Dictionary<string, float>();
    string cap = "";
    string Cap(string used)
    {
        string b = ""; float n = 1.5f, v; foreach (var e in caps) if (e.Value > n && Val(e.Key) >= Val(used)) { n = e.Value; b = e.Key; }
        if (b != cap && cap != "" && Val(cap) >= Val(used) && caps.TryGetValue(cap, out v) && v * 1.5f > n) b = cap;      // near enough a tie: the one it had
        if (b != "") cap = b;
        return b;
    }
    // the sizes a hold can be: Golem 2 pods of 16 or 20, Prospector and Hyun up to 4 of 8 or 15, MOLE up to 8 of 12 or 15
    // (cargo_shipmining_pod_*.json, 4.x files, 15 Dec; run again if a patch adds a mining ship or a pod)
    public static readonly HashSet<string> Sizes = AllSizes();
    static HashSet<string> AllSizes()
    {
        var s = new HashSet<string>();
        foreach (var p in new[] { new[] { 2, 16, 20 }, new[] { 4, 8, 15 }, new[] { 8, 12, 15 } })
            for (int a = 0; a <= p[0]; a++) for (int b = 0; a + b <= p[0]; b++) if (a + b > 0) s.Add((a * p[1] + b * p[2]) + ".00");
        return s;
    }
    static double Val(string s) { double d; return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : -1; }
    // the total against the rows under it (the game lists the top five): it can't be less than they come to, and with fewer
    // than five it's the same
    public static bool Adds(RockReader.Lists L)
    {
        double used = Val(L.used), sum = 0; if (used < 0) return false; if (L.cargo == "") return true;
        var rows = L.cargo.Split('|'); bool all = true;
        foreach (var r in rows) { double v = Val(r.Split(',')[2]); if (v < 0) all = false; else sum += v; }
        return used > sum - .06 && (!all || rows.Length >= 5 || used < sum + .06);
    }
    static string[] Cells(RockReader.Lists L) { return (L.used + (L.cargo == "" ? "" : "," + L.cargo.Replace('|', ','))).Split(','); }
    // two looks at the hold as one, or null if they don't agree (names are the page's to sort out)
    static string[] Both(string[] a, string[] b)
    {
        if (a == null || a.Length != b.Length) return null;
        var o = new string[a.Length];
        for (int i = 0; i < a.Length; i++)
        {
            if (i >= 1 && (i - 1) % 3 == 0) { o[i] = b[i].Length >= a[i].Length ? b[i] : a[i]; continue; }
            if (!Blank(a[i]) && !Blank(b[i]) && a[i] != b[i]) return null;
            o[i] = Blank(b[i]) ? a[i] : b[i];
        }
        return o;
    }
    // true: there's something new to say (or it's 15 s since it was said)
    public bool Add(RockReader.Lists L, bool rock)
    {
        if (rock && L.comp != "")
        {
            var rows = L.comp.Split('|'); Vote("scu", L.scu); Vote("rows", rows.Length.ToString());
            for (int i = 0; i < rows.Length; i++) { var c = rows[i].Split(','); for (int j = 0; j < 3; j++) Vote(rows.Length + "." + i + "." + j, c[j]); }
            string b = Best(true).comp; Done = b != "" && Best(true).scu != "?" && b.IndexOf('?') < 0;
        }
        if (L.used != "" && !Adds(L)) L.used = "";
        if (L.used != "" && Val(L.cap) >= Val(L.used))
        {
            foreach (var k in new List<string>(caps.Keys)) caps[k] *= .97f;
            float n; caps.TryGetValue(L.cap, out n); caps[L.cap] = n + (Sizes.Contains(L.cap) ? 1 : .1f);       // a size no ship has: only if nothing else is ever read
        }
        var now = Cells(L); var both = Both(was, now); was = now;
        if (both != null && !Blank(both[0])) hold = Both(hold, both) ?? both;
        var B = Best(rock); string s = B.scu + ";" + B.comp + ";" + B.used + ";" + B.cap + ";" + B.cargo;
        if (B.comp == "" && B.used == "") return false;
        if (s == said && Environment.TickCount - saidAt < 15000) return false;
        said = s; saidAt = Environment.TickCount; return true;
    }
    public RockReader.Lists Best(bool rock)
    {
        var L = new RockReader.Lists(); int n;
        if (rock && int.TryParse(Top("rows", 2), out n))
        {
            L.scu = Top("scu", 2);
            for (int i = 0; i < n; i++) L.comp += (i > 0 ? "|" : "") + Top(n + "." + i + ".0", 2) + "," + Top(n + "." + i + ".1", 1).Replace("?", "") + "," + Top(n + "." + i + ".2", 2);
        }
        if (hold != null)
        {
            L.cap = Cap(hold[0]); if (L.cap == "") return L;
            L.used = hold[0];
            for (int i = 1; i + 2 < hold.Length; i += 3) L.cargo += (i > 1 ? "|" : "") + hold[i] + "," + (hold[i + 1] == "" ? "?" : hold[i + 1]) + "," + (hold[i + 2] == "" ? "?" : hold[i + 2]);
        }
        return L;
    }
}
