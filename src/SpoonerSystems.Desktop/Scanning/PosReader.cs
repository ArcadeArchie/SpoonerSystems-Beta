// Display-info coordinate reader from the 0.2.11 launcher.
#nullable disable
using System.Drawing;
using System.Runtime.InteropServices;
namespace SpoonerSystems.Desktop.Scanning;

static class PosReader
{
    public sealed class Zone { public string name; public double[] m; }
    public sealed class Spot { public double[] sys; public Zone local; }        // metres
    public static Rectangle Area(Rectangle scr) { int w = Math.Min(scr.Width * 2 / 5, scr.Height * 9 / 10); return new Rectangle(scr.Right - w, scr.Top, w, scr.Height * 9 / 100); }
    static readonly System.Text.RegularExpressions.Regex Line = new System.Text.RegularExpressions.Regex(@"(?i)z?one\s*[:;.]?\s*(\S+(?:\s\d{6,})?).{0,3}\s*Pos\s*[:;.]?\s*(.+)$");
    static readonly System.Text.RegularExpressions.Regex Num = new System.Text.RegularExpressions.Regex(@"([-\u2013\u2014~]?)\s?(\d+)\s?\.\s?(\d{2,4})\s?(k|m)");

    // one picture's lines, words put back in reading order (Windows splits a line at a wide gap)
    public static List<Zone> Zones(Windows.Media.Ocr.OcrResult res)
    {
        var words = new List<Windows.Media.Ocr.OcrWord>(); foreach (var l in res.Lines) words.AddRange(l.Words);
        words.Sort((a, b) => (a.BoundingRect.Y + a.BoundingRect.Height / 2).CompareTo(b.BoundingRect.Y + b.BoundingRect.Height / 2));
        var rows = new List<List<Windows.Media.Ocr.OcrWord>>(); double at = -1000;
        foreach (var w in words)
        {
            double y = w.BoundingRect.Y + w.BoundingRect.Height / 2;
            if (rows.Count == 0 || y - at > 12) { rows.Add(new List<Windows.Media.Ocr.OcrWord>()); at = y; }
            rows[rows.Count - 1].Add(w); at = at + (y - at) / rows[rows.Count - 1].Count;
        }
        var text = new List<string>();
        foreach (var r in rows) { r.Sort((a, b) => a.BoundingRect.X.CompareTo(b.BoundingRect.X)); var sb = new System.Text.StringBuilder(); foreach (var w in r) { if (sb.Length > 0) sb.Append(' '); sb.Append(w.Text); } text.Add(sb.ToString()); }
        return Parse(text);
    }
    public static List<Zone> Parse(IEnumerable<string> lines)
    {
        var got = new List<Zone>();
        foreach (var t in lines)
        {
            var m = Line.Match(t); if (!m.Success) continue;
            var v = new List<double>();
            foreach (System.Text.RegularExpressions.Match n in Num.Matches(m.Groups[2].Value))
            {
                string d = n.Groups[2].Value; bool bad = d.Length > 1 && d[0] == '0';                // 02433423: a minus and a digit run together
                double x = bad ? double.NaN : double.Parse(d + "." + n.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) * (n.Groups[4].Value == "k" ? 1000 : 1);
                v.Add(n.Groups[1].Value != "" ? -x : x);
            }
            if (v.Count == 3) got.Add(new Zone { name = m.Groups[1].Value.Trim().Replace(' ', '_'), m = v.ToArray() });
        }
        return got;
    }
    static bool Is(string n, string what) { n = n.ToLowerInvariant(); return what == "sys" ? n.StartsWith("solarsy") || n.StartsWith("so1arsy") : n.StartsWith("root"); }
    // the value most readings agree on, two at least. A sign is easily lost and never made up, so a minus wins between equals
    static double Agree(List<double> l)
    {
        double best = double.NaN; int most = 1;
        foreach (var a in l)
        {
            if (double.IsNaN(a)) continue; int n = 0; bool neg = false;
            foreach (var b in l) if (!double.IsNaN(b) && Math.Abs(Math.Abs(a) - Math.Abs(b)) < 0.02) { n++; if (b < 0) neg = true; }
            if (n > most) { most = n; best = neg ? -Math.Abs(a) : Math.Abs(a); }
        }
        return best;
    }
    static double[] Agree3(List<Zone> l)
    {
        var r = new double[3];
        for (int i = 0; i < 3; i++) { var c = new List<double>(); foreach (var z in l) c.Add(z.m[i]); r[i] = Agree(c); if (double.IsNaN(r[i])) return null; }
        return r;
    }
    // the planet or moon you're near: its own zone, metres from its middle, turning with it like the map's places do
    static readonly System.Text.RegularExpressions.Regex Body = new System.Text.RegularExpressions.Regex(@"(?i)^(?:[O0]{2}C_)?(stanton|pyro|nyx)_?(\d)([a-z]?)(?:_|$)");
    public static string BodyOf(string zone) { var m = Body.Match(zone); return m.Success ? m.Groups[1].Value.Substring(0, 1).ToUpperInvariant() + m.Groups[1].Value.Substring(1).ToLowerInvariant() + m.Groups[2].Value + m.Groups[3].Value.ToLowerInvariant() : null; }
    public static Spot Settle(List<List<Zone>> reads)
    {
        var sys = new List<Zone>(); var body = new List<Zone>(); string bn = null;
        foreach (var r in reads) foreach (var z in r)
        {
            if (Is(z.name, "sys") || Is(z.name, "root")) sys.Add(z);
            else { string b = BodyOf(z.name); if (b != null && (bn == null || bn == b)) { bn = b; body.Add(z); } }
        }
        var s = new Spot { sys = Agree3(sys) }; if (s.sys == null) return null;
        var lm = Agree3(body); if (lm != null) s.local = new Zone { name = bn, m = lm };
        return s;
    }
    // grey, white text only, turned to dark on light and made bigger
    public static byte[] Prepare(Bitmap bmp, float s, out int W, out int H)
    {
        int w = bmp.Width, h = bmp.Height; W = Math.Max(1, (int)(w * s)); H = Math.Max(1, (int)(h * s)); var o = new byte[W * H];
        using (var big = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(big)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality; g.DrawImage(bmp, new Rectangle(0, 0, W, H), 0, 0, w, h, GraphicsUnit.Pixel); }
            var lk = big.LockBits(new Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var px = new byte[lk.Stride * H]; Marshal.Copy(lk.Scan0, px, 0, px.Length); int st = lk.Stride; big.UnlockBits(lk);
            for (int y = 0; y < H; y++) { int r = y * st, q = y * W; for (int x = 0; x < W; x++, r += 4) o[q + x] = (byte)(255 - Math.Min(px[r], Math.Min(px[r + 1], px[r + 2]))); }
        }
        return o;
    }
}
