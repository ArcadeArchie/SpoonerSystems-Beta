using System.Globalization;
using System.Text.RegularExpressions;
using SpoonerSystems.Desktop.Scanning;

namespace SpoonerSystems.Desktop;

internal static class ScanResults
{
    private static string Clean(string text) => Regex.Replace(text.ToUpperInvariant(), "[^A-Z]", "");
    private static double Distance(string a, string b)
    {
        int[] row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 0; i < a.Length; i++)
        {
            int before = row[0]++;
            for (int j = 0; j < b.Length; j++)
            {
                int old = row[j+1];
                row[j+1] = Math.Min(Math.Min(row[j], old)+1, before + (a[i] == b[j] ? 0 : 1));
                before = old;
            }
        }
        return (double)row[^1] / Math.Max(1, Math.Max(a.Length,b.Length));
    }

    private static readonly (string Name, string[] Labels, int[] Grades)[] Materials =
        MiningCatalog.Ores.Concat(MiningCatalog.Minerals).DistinctBy(d => d.Name).Select(d =>
        {
            var name = Clean(d.Name);
            string form = Clean(d.Element.Str("form"));
            return (d.Name, new[] { name, name+"ORE", name+form, name+"C"+form },
                d.Element.Field("quality").Rows("q").Select(v => (int)v.Num()).ToArray());
        }).ToArray();

    internal static Portion? Material(string text, string grade, double value, bool refined = false)
    {
        string name = Clean(text);
        if (name.Length > 48) return null;
        int quality = int.TryParse(grade, NumberStyles.None, CultureInfo.InvariantCulture, out int q) ? q : -1;
        if (refined && (name.StartsWith("CONSTR") || Distance(name, "CONSTRUCTIONMATERIALS") < .3))
            return new("Construction materials", -1, value);
        if (!refined && (quality == 0 || Distance(name,"INERTMATERIALS") < .4)) return new(Portion.Inert,-1,value);
        var choices = Materials.Where(m => m.Grades.Contains(quality)).ToArray();
        if (choices.Length == 0 || refined) choices = Materials;
        var best = choices.Select(m => (m.Name, m.Grades, Score: m.Labels.Min(label => Distance(name,label))))
            .OrderBy(x => x.Score).Take(2).ToArray();
        if (best.Length == 0 || best.Length > 1 && (name.Length < 3 || best[0].Score >= .34 || best[0].Score == best[1].Score))
            return null;
        return new(best[0].Name, best[0].Grades.Contains(quality) ? quality : -1, value);
    }

    // Reject a partial list instead of replacing good data with a missed row.
    private static Portion[]? Parts(string rows, bool rock)
    {
        var portions = new List<Portion>();
        foreach (var row in rows.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = row.Split(',');
            if (fields.Length != 3 || !MiningData.Number(fields[rock ? 0 : 2], rock ? 100 : 1000000, out var n) ||
                Material(fields[rock ? 1 : 0], fields[rock ? 2 : 1], n) is not { } part) return null;
            portions.Add(part);
        }
        return portions.ToArray();
    }

    internal static MiningInventory Inventory(MiningInventory current, RockReader.Lists read, int mass)
    {
        var next = current;
        if (mass > 0 && MiningData.Number(read.scu, 1000000, out var volume) && volume / mass is > .00025 and < .0075 &&
            Parts(read.comp, true) is { Length: > 0 } rock)
        {
            double delta = 100 - rock.Sum(p => p.Value);
            if (Math.Abs(delta) <= .051)
            {
                // Shares are rounded separately on the HUD.
                int i = Array.FindIndex(rock, p => p.Value == rock.Max(x => x.Value));
                rock[i] = rock[i] with { Value = Math.Round(rock[i].Value + delta, 4) };
                if (volume != current.Volume || !rock.SequenceEqual(current.Composition))
                    next = next with { Volume = volume, Composition = rock };
            }
        }
        if (MiningData.Number(read.cap, 1000000, out var cap) && cap > 0 &&
            MiningData.Number(read.used, cap, out var used) && Parts(read.cargo, false) is { } entries &&
            (used == 0 || entries.Length > 0))
        {
            double delta = Math.Round(used - entries.Sum(p => p.Value), 4);
            if (Math.Abs(delta) <= .06 || entries.Length >= 5 && delta > 0)
            {
                if (delta > .06) entries = [..entries, new(Portion.Other,-1,delta)];
                else if (entries.Length > 0 && delta != 0)
                {
                    int i = Array.FindIndex(entries, p => p.Value == entries.Max(x => x.Value));
                    if (entries[i].Value + delta < 0) return next;
                    entries[i] = entries[i] with { Value = Math.Round(entries[i].Value + delta,4) };
                }
                if (cap != current.Capacity || !entries.SequenceEqual(current.Hold))
                    next = next with { Capacity = cap, Hold = entries };
            }
        }
        return next;
    }

    internal static int? Remaining(string text)
    {
        if (text.Length > 32) return null;
        string time = Regex.Replace(text.ToLowerInvariant(), @"(?<=[\dil|])\s*[1il|]-[1il|]", "h");
        time = Regex.Replace(time, @"rn\b", "m");
        time = Regex.Replace(time, @"(?<![a-z\d|])([\doqil|zsg]{1,2})\s*([dhms])(?![a-z|])",
            m => m.Groups[1].Value.Replace('o','0').Replace('q','0').Replace('l','1').Replace('i','1')
                .Replace('|','1').Replace('z','2').Replace('s','5').Replace('g','9') + m.Groups[2].Value);
        var m = Regex.Match(time, @"^\s*(?:(\d{1,2})d)?\s*(?:(\d{1,2})h)?\s*(?:(\d{1,2})m)?\s*(?:(\d{1,2})s)?\s*$");
        int Part(int i) => int.TryParse(m.Groups[i].Value, out var n) ? n : 0;
        if (!m.Success || !m.Groups.Cast<Group>().Skip(1).Any(g => g.Success) || Part(3)>59 || Part(4)>59 ||
            m.Groups[1].Success && Part(2)>23) return null;
        int seconds = Part(1)*86400 + Part(2)*3600 + Part(3)*60 + Part(4);
        // A terminal without seconds truncates the final minute.
        return seconds > 14*86400 ? null : seconds + (m.Groups[4].Success ? 0 : 60);
    }

    internal static string Refined(string rows)
    {
        var result = new List<string>();
        foreach (var row in rows.Split('|'))
        {
            if (row.Split(',') is not [var name, var quality, var yield, var left, var done]) continue;
            var ore = Material(name,quality,0,true);
            if (ore == null) continue;
            static int? Amount(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                && n <= 9999999 ? n : null;
            var total = Amount(yield) ?? (Amount(left) + Amount(done));
            result.Add(ore.Label + (total is > 0 ? $" × {total}" : ""));
        }
        return string.Join(", ",result);
    }
}
