// Adapted from the private 0.2.11 SpoonerSystems.cs Windows screen readers.
// The glyph tables and thresholds match the supported game HUDs.
#nullable disable
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop.Scanning;
// ------------------------------------------------------------ the refinery terminal
// Reads the REFINEMENT CENTER screen: the station, and for each order that's PROCESSING its number, TIME REMAINING and what's
// in it. Once over the whole screen to find the title and the cards, then each card again, enlarged: its small figures only
// read well at that size (four screenshots at 2160, 1440 and 1080 lines, 15 Dec). A card's layout is always the same, so a
// figure's column and row come from where it is, measured in the card's own height (PROCESSING down to TIME REMAINING).
// Nothing else on the screen is kept: not the balance, not the name.
sealed class RefineryReader
{
    public sealed class Order { public int no; public string time = "", rows = ""; }       // rows: LETTERS,quality,yield,to do,done|...
    public sealed class Look { public string place = "", why = ""; public int unread; public List<Order> orders = new List<Order>(); }
    struct Word { public string t; public float x, y, w, h; public float Mid { get { return x + w / 2; } } public float Low { get { return y + h / 2; } } }
    readonly Func<byte[], int, int, Windows.Media.Ocr.OcrResult> ocr;
    public RefineryReader(Func<byte[], int, int, Windows.Media.Ocr.OcrResult> ocr) { this.ocr = ocr; }
    public static Rectangle TitleArea(Rectangle scr) { return new Rectangle(scr.Left + (int)(scr.Width * .25), scr.Top, (int)(scr.Width * .5), (int)(scr.Height * .36)); }

    // part of a picture, scaled, its greys turned round (the terminal is light on dark) and stretched -> its lines of words, in the
    // whole picture's own pixels
    List<List<Word>> Lines(Bitmap bmp, RectangleF a, float s)
    {
        a = RectangleF.Intersect(a, new RectangleF(0, 0, bmp.Width, bmp.Height));
        int W = (int)(a.Width * s), H = (int)(a.Height * s);
        var all = new List<List<Word>>(); if (W < 60 || H < 40) return all;
        int max = (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension; if (Math.Max(W, H) > max) { float k = max / (float)Math.Max(W, H); s *= k; W = (int)(a.Width * s); H = (int)(a.Height * s); }
        var o8 = new byte[W * H]; var hist = new int[256];
        using (var big = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(big))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(bmp, new Rectangle(0, 0, W, H), a, GraphicsUnit.Pixel);
            }
            var lk = big.LockBits(new Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var px = new byte[lk.Stride * H]; Marshal.Copy(lk.Scan0, px, 0, px.Length); int st = lk.Stride; big.UnlockBits(lk);
            for (int y = 0; y < H; y++) for (int x = 0, i = y * st; x < W; x++, i += 4) { byte v = (byte)((px[i + 2] * 77 + px[i + 1] * 151 + px[i] * 28) >> 8); o8[y * W + x] = v; hist[v]++; }
        }
        int cut = W * H / 100, lo = 0, hi = 255; for (int n = hist[0]; n < cut && lo < 254; n += hist[++lo]) { } for (int n = hist[255]; n < cut && hi > lo + 1; n += hist[--hi]) { }
        for (int i = 0; i < o8.Length; i++) { int v = (o8[i] - lo) * 255 / (hi - lo); o8[i] = (byte)(255 - (v < 0 ? 0 : v > 255 ? 255 : v)); }
        foreach (var line in ocr(o8, W, H).Lines)
        {
            var l = new List<Word>();
            foreach (var w in line.Words) l.Add(new Word { t = w.Text, x = a.X + (float)w.BoundingRect.X / s, y = a.Y + (float)w.BoundingRect.Y / s, w = (float)w.BoundingRect.Width / s, h = (float)w.BoundingRect.Height / s });
            if (l.Count > 0) all.Add(l);
        }
        return all;
    }
    static string Letters(string s) { var b = new System.Text.StringBuilder(); foreach (char c in s.ToUpperInvariant()) if (c >= 'A' && c <= 'Z') b.Append(c); return b.ToString(); }
    static string Join(List<Word> l) { var b = new System.Text.StringBuilder(); foreach (var w in l) b.Append(w.t); return Letters(b.ToString()); }
    static int Apart(string a, string b)
    {
        var p = new int[b.Length + 1]; for (int j = 0; j <= b.Length; j++) p[j] = j;
        for (int i = 1; i <= a.Length; i++) { int d = p[0]; p[0] = i; for (int j = 1; j <= b.Length; j++) { int x = p[j]; p[j] = Math.Min(Math.Min(p[j], p[j - 1]) + 1, d + (a[i - 1] == b[j - 1] ? 0 : 1)); d = x; } }
        return p[b.Length];
    }
    static bool Is(string s, string want, int off) { return Math.Abs(s.Length - want.Length) <= off && Apart(s, want) <= off; }
    static bool Title(List<List<Word>> lines, out Word at)
    {
        at = new Word();
        foreach (var l in lines) if (Is(Join(l), "REFINEMENTCENTER", 4)) { at = l[0]; at.w = l[l.Count - 1].x + l[l.Count - 1].w - l[0].x; return true; }
        return false;
    }
    public bool Open(Bitmap top, int screenH) { Word t; return Title(Lines(top, new RectangleF(0, 0, top.Width, top.Height), Math.Min(1f, 900f / screenH)), out t); }

    public Look Read(Bitmap bmp)
    {
        var lines = Lines(bmp, new RectangleF(0, 0, bmp.Width, bmp.Height), Math.Min(1.35f, 1440f / bmp.Height));
        Word title; if (!Title(lines, out title)) return null;
        var L = new Look(); Cards(bmp, lines, title, L);
        // no order on it, or its small print is too soft to read at that size (report #54, 15 Dec: 1920x1080, the terminal found for
        // minutes and no order ever read; the same as a 1080p game drawn at 720p and enlarged): the size that last worked, or one
        // bigger size each look
        if (L.orders.Count == 0)
        {
            float s = more > 0 ? more : More[tries++ % More.Length]; var big = Lines(bmp, new RectangleF(0, 0, bmp.Width, bmp.Height), s * 1080f / bmp.Height);
            string why = L.why; Cards(bmp, big, title, L); more = L.orders.Count > 0 ? s : 0; if (L.orders.Count == 0) L.why = why + "; larger: " + L.why;
        }
        // the station: the big letters on the title's own line, left of it (the panel leans a little, so near enough)
        float best = title.h * 3;
        foreach (var l in lines)
        {
            float off = Math.Abs(l[0].Low - title.Low), end = l[l.Count - 1].x + l[l.Count - 1].w;
            if (end > title.x - title.h || l[0].h < title.h * .5f || off >= best || Join(l).Length < 4 || Join(l).Contains("REFINERYSYS") || Is(Letters(l[0].t), "REFINERY", 1)) continue;
            best = off; var b = new System.Text.StringBuilder();
            foreach (var w in l) { if (b.Length > 0) b.Append(' '); foreach (char c in w.t) if (c < 128 && (char.IsLetterOrDigit(c) || c == '-')) b.Append(c); }
            L.place = b.Length > 60 ? b.ToString(0, 60) : b.ToString();
        }
        return L;
    }
    static readonly float[] More = { 2f, 2.7f, 3.4f }; float more; int tries;
    // TIME REMAINING in a line: where it starts. The small TIME goes first on a soft screen; REMAINING alone says where it would be
    static bool Left(List<Word> l, out Word time)
    {
        time = new Word();
        for (int i = 0; i < l.Count; i++)
        {
            if (Is(Letters(l[i].t), "TIMEREMAINING", 2)) { time = l[i]; return true; }
            if (!Is(Letters(l[i].t), "REMAINING", 2)) continue;
            if (i > 0 && l[i].x - l[i - 1].x < l[i].w && Letters(l[i - 1].t).Length >= 2) { time = l[i - 1]; return true; }
            time = l[i]; time.x -= l[i].w * .54f; return true;
        }
        return false;
    }
    void Cards(Bitmap bmp, List<List<Word>> lines, Word title, Look L)
    {
        int times = 0, heads = 0, unread = 0; foreach (var m in lines) foreach (var w in m) if (Is(Letters(w.t), "PROCESSING", 2)) heads++;
        foreach (var l in lines)
        {
            Word time, head = new Word(); if (!Left(l, out time)) continue; bool any = false; times++;
            // its card's heading: the PROCESSING furthest up, straight above
            foreach (var m in lines) foreach (var w in m)
            {
                // above its left edge (Levski), or over on the card's right (Ruin Station, report #54). The next card is .76 along
                float D = time.Low - w.Low, u = (w.x - time.x) / Math.Max(1, D);
                if (Is(Letters(w.t), "PROCESSING", 2) && w.y < time.y - title.h * 6 && u > -.12f && u < .6f && (!any || w.y < head.y)) { head = w; any = true; }
            }
            if (!any || L.orders.Count >= 6) continue;
            var o = Both(Card(bmp, time, head, 1900f), Card(bmp, time, head, 2500f)) ?? Both(Card(bmp, time, head, 1500f), Card(bmp, time, head, 3100f)); if (o != null) L.orders.Add(o); else unread++;
        }
        L.unread = unread; L.why = times + " x TIME REMAINING, " + heads + " x PROCESSING" + (unread > 0 ? ", " + unread + " found but its time not read" : "");
    }
    // where things are on a card: across from TIME REMAINING's left edge and down from PROCESSING, as shares of its height
    static readonly float[] Cols = { .387f, .481f, .575f, .667f };              // quality, yield, to do, done: the middle of each
    const float ROW0 = .187f, ROW = .0875f; const int ROWS = 7;
    // a card read at two sizes, as one: what either saw, and nothing where they differ
    static Order Both(Order a, Order b)
    {
        if (a == null || b == null) return a ?? b;
        if (a.no == 0) a.no = b.no; else if (b.no != 0 && b.no != a.no) a.no = 0;
        var x = a.rows.Split('|'); var y = b.rows.Split('|');
        if (x.Length != y.Length) { if (y.Length > x.Length) a.rows = b.rows; return a; }
        for (int i = 0; i < x.Length; i++)
        {
            var p = x[i].Split(','); var q = y[i].Split(','); if (p.Length != 5 || q.Length != 5) continue;
            for (int k = 1; k < 5; k++) if (p[k] == "") p[k] = q[k]; else if (q[k] != "" && q[k] != p[k]) p[k] = "";
            if (q[0].Length > p[0].Length) p[0] = q[0];
            x[i] = string.Join(",", p);
        }
        a.rows = string.Join("|", x); return a;
    }
    Order Card(Bitmap bmp, Word time, Word head, float size)
    {
        float D = time.Low - head.Low; if (D < 100) return null;
        var lines = Lines(bmp, new RectangleF(time.x - D * .03f, head.y - D * .06f, D * .78f, D * 1.2f), size / D);
        // the two marks again, at this size
        Word t2 = new Word(), h2 = new Word(); bool gotT = false, gotH = false; var tw = new List<Word>();
        foreach (var l in lines)
        {
            string j = Join(l);
            if (j.StartsWith("TIMEREM") || Is(j, "TIMEREMAINING", 3)) { t2 = l[0]; gotT = true; }
            else if (!gotT && Math.Abs(l[0].Low - time.Low) < D * .06f && Left(l, out t2)) gotT = true;
            if (!gotH) foreach (var w in l) if (Is(Letters(w.t), "PROCESSING", 2) && Math.Abs(w.Low - head.Low) < D * .05f) { h2 = w; gotH = true; break; }
        }
        if (!gotT || !gotH) return null;
        float x0 = t2.x, y0 = h2.Low, d = t2.Low - h2.Low; if (d < 100) return null;
        // it leans: the top a little to the right. And the first row is a set way under the columns' names, wherever those are
        // (Levski .118 down, Ruin Station .150)
        float lean = (h2.x - .008f * d - t2.x) / d, row0 = ROW0; bool right = lean > .2f;
        foreach (var l in lines) foreach (var w in l)
        {
            float v = (w.Low - y0) / d, u = (w.x - x0) / d; string j = Letters(w.t);
            if (right && v > .02f && v < .2f && Math.Abs(u) < .08f && (Is(j, "WORK", 1) || Is(j, "MATERIALS", 3))) { lean = u / (1 - v); right = false; }
            if (v > .08f && v < .168f && (Is(j, "MATERIALS", 2) || Is(j, "YIELDED", 2) || Is(j, "QUALITY", 2) || Is(j, "DONE", 1))) row0 = v + .0585f;
        }
        if (right) lean = .02f;
        var o = new Order(); var name = new string[ROWS]; var num = new string[ROWS, 4];
        // WORK ORDER 1: beside PROCESSING, or on a line of its own under it
        foreach (var l in lines) for (int i = 1; i < l.Count; i++)
        {
            if (!Is(Letters(l[i - 1].t), "ORDER", 1) || l[i].Low - y0 > d * .1f || l[i].Low - y0 < -d * .05f) continue;
            int n; string one = l[i].t == "i" || l[i].t == "l" || l[i].t == "I" || l[i].t == "|" ? "1" : Digits(l[i].t); if (int.TryParse(one, out n) && n > 0 && n < 100) o.no = n;
        }
        foreach (var l in lines) foreach (var w in l)
        {
            float v = (w.Low - y0) / d, u = (w.Mid - x0) / d - lean * (1 - v);
            if (Math.Abs(v) < .035f && u > .5f && u < .75f) { int n; if (int.TryParse(Digits(w.t), out n) && n > 0 && n < 100) o.no = n; continue; }
            if (v > .965f && v < 1.09f && u > .38f) { tw.Add(w); continue; }
            float r = (v - row0) / ROW; int i = (int)Math.Round(r);
            if (i < 0 || i >= ROWS || Math.Abs(r - i) > .36f || v > .78f) continue;
            string dg = Digits(w.t); int c = -1; for (int k = 0; k < 4; k++) if (Math.Abs(u - Cols[k]) < .042f) c = k;
            if (c >= 0 && dg != "") { num[i, c] = dg.Length > 7 ? "" : dg; continue; }
            if (u < .36f && Letters(w.t).Length >= 2) name[i] = (name[i] ?? "") + Letters(w.t);
        }
        tw.Sort((p, q) => p.x.CompareTo(q.x)); var b = new System.Text.StringBuilder();
        foreach (var w in tw) { if (b.Length > 0) b.Append(' '); foreach (char c in w.t) if (c < 128 && (char.IsLetterOrDigit(c) || c == '-' || c == '|')) b.Append(c); }
        o.time = b.Length > 20 ? "" : b.ToString(); if (o.time == "") return null;
        for (int i = 0; i < ROWS; i++)
        {
            if (name[i] == null || name[i].Length < 3) continue;
            o.rows += (o.rows == "" ? "" : "|") + (name[i].Length > 40 ? name[i].Substring(0, 40) : name[i]);
            for (int k = 0; k < 4; k++) o.rows += "," + num[i, k];
        }
        return o;
    }
    // a figure as Windows read it: a few letters stand for digits (s2B is 528), any other letter and it isn't one
    static string Digits(string s)
    {
        var b = new System.Text.StringBuilder(); int real = 0;
        foreach (char c in s)
        {
            if (c >= '0' && c <= '9') { b.Append(c); real++; continue; }
            int i = "oOQDlI|sSBzZg".IndexOf(c);
            if (i >= 0) b.Append("0000111558229"[i]); else if (char.IsLetter(c)) return "";
        }
        return real > 0 ? b.ToString() : "";
    }
}

