// Adapted from the private 0.2.11 SpoonerSystems.cs Windows screen readers.
// The glyph tables and thresholds match the supported game HUDs.
#nullable disable
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop.Scanning;

// Windows OCR locates the SCAN RESULTS heading. Match the digits separately
// because the labels can overlap them. Red or green resistance includes the
// active laser's modifier. White resistance is the rock's unmodified value.
sealed class RockReader
{
    public sealed class Rock
    {
        public bool extract;                        // the ship is in Extraction Mode: pulling pieces in, not breaking
        public int mass, res = -1, side;            // side: the resistance's colour - 0 white, 1 red (worse), -1 green (better)
        public double inst = -1; public string name = ""; public Rectangle head; public float score, sure, tint; public int looks = 1;   // tint: how much redder than green the resistance is; looks: how many of the two gave these numbers
        public bool Same(Rock o) { return o != null && o.mass == mass && o.res == res && o.side == side; }
    }
    const int HW = 260;                             // the panel's title is scaled to this many pixels wide; everything is measured in it
    const int GW = 15, GH = 21;                     // one digit's box at that scale
    const float SURE = .02f;                        // how far ahead of the next likeliest digit each one must be (60 test pictures, 15 Dec: 54 read, none wrong)
    static readonly string[] Glyphs = {
        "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",
        "%Oj0zHwoDAwIAAAcQFhMHs7afeD0VCAcEDj5uel4p7OjgxY09DwcPPJHMyZpI4dTd3rpoHggpeMrp1pc6qI203Ml9LhBMq+PivGwXaUaO1tOIOyt40OjTkzYDVS+A0tmSTlqs4+O3XBIBdFOU19qdbYjP6dKOLAUCs6LG49mrkrLg4bNfGQ0O5N/l48uvstDf1p5aUF9i3trSwqupx93YzKiWtMnMi4yBdYKs3OXWwLbP4unqHSIkNnrC5ePNrrnk49LHBAcVRKLa38ymjbPizI9vBQglb8vq2KRvbrPguF4yBw9JpOPmw3E9XLLiuGA2Cip70OrWmTYeVLDlx4tvFlWt5uu+ZhIOQ6Lj3sa+HWu839KPNgcDJ3rC3eTiFEmCl4JHEQMBCTVtmLO3BRgrMCILAgIBAQYcNEpO" };
    // 5.0's digits (Grom's MOLE and Golem, 20 Dec: averaged from the readings that were right; its 0 has a stroke through it, which
    // 4.x's 8 matched as well as 4.x's 0 did). No 9 was on screen: 4.x's stands in
    static readonly string[] Glyphs5 = {
        "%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" };
    static readonly List<KeyValuePair<char, float[]>> Glyph = Load(Glyphs), Glyph5 = Both();
    static List<KeyValuePair<char, float[]>> Both() { var l = Load(Glyphs5); foreach (var g in Load(Glyphs)) if (!l.Exists(h => h.Key == g.Key)) l.Add(g); return l; }
    public string Why = "";                         // what stopped it, for the log (never any text off the screen)
    Func<byte[], int, int, Windows.Media.Ocr.OcrResult> ocr;
    public RockReader(Func<byte[], int, int, Windows.Media.Ocr.OcrResult> ocr) { this.ocr = ocr; }

    static List<KeyValuePair<char, float[]>> Load(string[] gs)
    {
        var l = new List<KeyValuePair<char, float[]>>();
        foreach (var g in gs)
        {
            var b = Convert.FromBase64String(g.Substring(1)); var f = new float[b.Length];
            for (int i = 0; i < b.Length; i++) f[i] = b[i];
            l.Add(new KeyValuePair<char, float[]>(g[0], f));
        }
        return l;
    }
    // the digits as a screen this size shows them: shrunk to its pixels and back (a 1080p panel is a third of HW)
    List<KeyValuePair<char, float[]>> soft; int softW = -1; bool soft5;
    void Soften(int width, bool v5 = false)
    {
        int key = Math.Min(HW, width) / 8; if (key == softW && v5 == soft5) return; softW = key; soft5 = v5;
        float k = HW / (float)Math.Min(HW, Math.Max(60, width)); soft = new List<KeyValuePair<char, float[]>>();
        foreach (var g in v5 ? Glyph5 : Glyph)
        {
            var f = new float[GW * GH]; float sg = Math.Max(.01f, (k - 1f) * .42f); int n = (int)Math.Ceiling(sg * 2.5f);
            for (int y = 0; y < GH; y++) for (int x = 0; x < GW; x++)
            {
                float s = 0, q = 0;
                for (int j = -n; j <= n; j++) for (int i = -n; i <= n; i++) { float e = (float)Math.Exp(-(i * i + j * j) / (2 * sg * sg)); s += e * g.Value[Math.Max(0, Math.Min(GH - 1, y + j)) * GW + Math.Max(0, Math.Min(GW - 1, x + i))]; q += e; }
                f[y * GW + x] = s / q;
            }
            soft.Add(new KeyValuePair<char, float[]>(g.Key, f));
        }
    }

    // a picture of (part of) the game's screen -> the rock, or null. screenH: the whole screen's height
    public Rock Read(Bitmap bmp, Point origin, int screenH)
    {
        int w = bmp.Width, h = bmp.Height, st;
        var lk = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        st = lk.Stride; var px = new byte[st * h]; Marshal.Copy(lk.Scan0, px, 0, px.Length); bmp.UnlockBits(lk);
        // a narrow title can be missed at one size and read at another: a small picture (following it) is tried at three; the big
        // one while searching takes turns
        string name; Rectangle head = Rectangle.Empty; name = "";
        // (and minus: stretched, with its greys kept - a 1080p title is 50 pixels of mush otherwise)
        // 5.0 draws the title green on Argo ships (Grom's MOLE, 20 Dec): a small picture tries the other colour when its own finds
        // nothing; the big one takes turns, the colour the title was last seen in twice as often
        bool small = h < screenH * .5f; int n0 = searches++;
        foreach (int ch in small ? new[] { chan, 3 - chan } : new[] { n0 % 4 == 3 ? 3 - chan : chan })
        {
            foreach (float m in small ? new[] { 1f, -1f, -1.3f, 1.35f } : n0 % 2 == 0 ? new[] { 1f } : new[] { -1f }) { head = Title(px, st, w, h, screenH, out name, Math.Abs(m), m < 0, ch);
                // stretched, an ordinary title comes out a pixel or two wide, and the hold's rows with it: the plain look measures those
                if (m < 0 && head.Width >= 8 * head.Height && !head.IsEmpty) { string n1; var u = under; var uf = underF; var plain = Title(px, st, w, h, screenH, out n1, 1f, false, ch); if (plain.IsEmpty) { under = u; underF = uf; } else { head = plain; name = n1; } }
                if (!head.IsEmpty || !Cargo.IsEmpty) break; }
            if (!head.IsEmpty) { chan = ch; break; }
            if (!Cargo.IsEmpty) break;
        }
        if (head.IsEmpty) { Why = "no SCAN RESULTS panel"; return null; }
        // the layout last read goes first (a 4.x panel's labels can look like 5.0's, and the 5.0 try costs ~150 ms)
        Rock k5 = null; string why5 = "";
        if (!old) { k5 = Read5(px, st, w, h, head); why5 = Why; if (k5 != null) V5 = true; }
        if (k5 != null) { k5.name = Name5(k5.head); k5.head = new Rectangle(k5.head.X + origin.X, k5.head.Y + origin.Y, k5.head.Width, k5.head.Height); return k5; }
        // Everything's measured in the title's width, as the wide face most ships have draws it. Argo's (the MOLE) is narrow, so
        // there the same panel is 1.69 of its title across
        Rock k = null; loose = head.Width < 8 * head.Height;
        if (loose)
        {
            string why = "";
            foreach (float r in new[] { 1.69f, 1.65f, 1.73f })
            {
                int W = (int)Math.Round(head.Width * r); var t = new Rectangle(head.X + (int)Math.Round(W * .016f), head.Y, W, head.Height);
                var k1 = Numbers(px, st, w, h, t); if (why == "") why = Why;
                if (k1 != null) { k = k1; k.head = t; break; }       // 1.69 puts the lists' rows where they are, so it goes first
            }
            if (k == null) Why = why; else Why = "";
        }
        if (k == null) { k = Numbers(px, st, w, h, head); if (k != null) k.head = head; }
        if (k == null && old) { k5 = Read5(px, st, w, h, head); if (k5 != null) { old = false; V5 = true; k5.name = Name5(k5.head); k5.head = new Rectangle(k5.head.X + origin.X, k5.head.Y + origin.Y, k5.head.Width, k5.head.Height); return k5; } why5 = Why; }
        if (k == null) { if (why5 != "") Why = why5; return null; }      // a 5.0 panel's reason, when its rows were there
        old = true; V5 = false;
        // the line straight under the title is the rock's name
        head = k.head;
        foreach (var e in under)
            if (e.Value.Top > head.Bottom && e.Value.Top < head.Bottom + head.Width * .3 && Math.Abs(e.Value.Left - head.Left) < head.Width * .2 && e.Key.Length >= 4) { name = e.Key.Length > 24 ? e.Key.Substring(0, 24) : e.Key; break; }
        k.name = name; k.head = new Rectangle(head.X + origin.X, head.Y + origin.Y, head.Width, head.Height);
        return k;
    }

    // ---- 5.0 (LIVE from 19 Dec 2026; Grom's MOLE and Golem shots, 20 Dec): the labels down the left, each number right-aligned
    // well away from its label, a plainer face, and Argo's title green. The rows are where the OCR found MASS, RESISTANCE and
    // INSTABILITY (their letters' height sets the scale); the numbers are matched to the same digit shapes, which 5.0 draws
    // narrower: about 0.68 of their height from one digit to the next, not 0.8
    public bool V5;                                 // the last rock came off a 5.0 panel
    bool old;                                       // the last one read was a 4.x panel: that layout is tried first
    float[] lastGF;
    float v5Lx, v5Y2, v5kx, v5ky;                   // the labels' left and the INSTABILITY row's middle, from the title's top left; the scale its digits were read at                                 // the scale a 5.0 panel was last read at (of the rows' spacing; across)
    int chan = 2;                                   // the colour the title was last found in: 2 red, 1 green
    float row5H, row5D; int row5Top;                // that panel: its letters' height, the rows' spacing, the MASS label's top (picture pixels)
    Rock Read5(byte[] px, int st, int w, int h, Rectangle t)
    {
        Why = ""; var lab = new RectangleF[3]; string[] want = { "MASS", "RESISTANCE", "INSTABILITY" }; int[] tol = { 1, 3, 4 };
        for (int q = 0; q < under.Count && q < underF.Count; q++)
        {
            var e = under[q]; var r = underF[q]; if (r.Top <= t.Top || r.Top > t.Bottom + t.Height * 14 || Math.Abs(r.Left - t.Left) > Math.Max(t.Height, r.Height) * 2) continue;
            string kk = e.Key;
            for (int i = 0; i < 3; i++)
            {
                string u = kk.Length > want[i].Length ? kk.Substring(0, want[i].Length) : kk;
                bool like = u.Length >= 3 && Near(u, want[i], tol[i]) || i == 0 && kk.Length >= 3 && kk.Length <= 4 && kk.EndsWith("SS") || i == 1 && kk.Length >= 8 && kk.StartsWith("RES") || i == 2 && kk.Length >= 6 && (kk.Contains("STAB") || kk.EndsWith("TY"));   // the OCR's "NSS", "RES8TCE", "STEUTY"
                if (lab[i].IsEmpty && like) { lab[i] = r; break; }
            }
        }
        int got = 0; foreach (var r in lab) if (!r.IsEmpty) got++;
        if (got < 2) return null;                   // not a 5.0 panel (or not enough of one)
        Func<RectangleF, float> cy = r => r.Top + r.Height / 2f;      // (unrounded: at 1080p a letter is 8 pixels high)
        var hs = new List<float>(); foreach (var r in lab) if (!r.IsEmpty) hs.Add(r.Height); hs.Sort(); float H = hs.Count == 2 ? (hs[0] + hs[1]) / 2 : hs[1];
        // the rows are evenly spaced: one the OCR missed is put where it must be
        int a0 = !lab[0].IsEmpty ? 0 : 1, a1 = !lab[2].IsEmpty ? 2 : 1; float d = (cy(lab[a1]) - cy(lab[a0])) / (a1 - a0);
        if (H < 5 || d < H * 1.3f || d > H * 3.5f) { Why = "panel seen, its rows not found"; return null; }
        float lx = 1e9f; foreach (var r in lab) if (!r.IsEmpty) lx = Math.Min(lx, r.Left);
        var ys = new float[3]; for (int i = 0; i < 3; i++) ys[i] = !lab[i].IsEmpty ? cy(lab[i]) : cy(lab[a0]) + (i - a0) * d;
        float[] len = { 3.9f, 7.6f, 7.4f }; var ends = new float[3]; for (int i = 0; i < 3; i++) ends[i] = !lab[i].IsEmpty ? lab[i].Right : lx + H * len[i];
        if (lab[0].IsEmpty) lab[0] = new RectangleF(lx, ys[0] - H / 2, H * len[0], H);
        float L0 = lx + H * 3f, far = lx + H * 24f;     // the numbers end about 19 letter-heights from the labels' left
        // (the digits are 0.82 of their height from one to the next, as wide as 4.x's: .68 x 1.2)
        // the scale: the digits are 0.425 of the rows' spacing high (Grom's four shots at 1080, 1440 and 2160: 0.40 to 0.45; the
        // labels' OCR boxes are a pixel or two out either way, the spacing between their middles isn't), and the one that reads
        // the mass best around that
        PW = 640; float G = 1, F = 0, bs = 0, Hd = .425f * d;
        var tries = new List<float[]> { new[] { 1f, 1.2f }, new[] { .94f, 1.2f }, new[] { 1.06f, 1.2f }, new[] { 1f, 1.34f }, new[] { 1f, 1.06f } };
        if (lastGF != null) tries.Insert(0, lastGF);            // following a rock: the scale that read it last, and no more if that's clear
        foreach (var gf in tries)
        {
            float g = gf[0], f = gf[1]; if (gf != lastGF && lastGF != null && bs > .9f) break;   // (score .85 and well ahead)
            float ky = Hd * g / 19f, kx = Hd * g * .68f * f / 15.2f; PH = (int)((ys[2] - ys[0]) / ky) + 56; Soften((int)(HW * ky), true);
            var c = PanelAt(px, st, w, h, L0, ys[0] - 28 * ky, kx, ky); var a = Ink(c); var one = new float[a.Length]; for (int i = 0; i < one.Length; i++) one[i] = 1;
            int xm = Math.Max(0, (int)((ends[0] - L0) / kx)), xz = (int)((far - L0) / kx);
            float s1, u1; List<int> x1; string m = Row(a, one, Mid(a, 28, xm, xz), xm, xz, out s1, out x1, out u1); m = Whole(m, ref s1, ref u1, x1);
            int mass; if (m.Length < 1 || m.Length > 7 || !int.TryParse(m, out mass) || mass < 1) continue;
            if (s1 + Math.Min(u1, .05f) > bs) { bs = s1 + Math.Min(u1, .05f); G = g; F = f; }      // (how sure is for the two looks below to settle: a red number on the laser's red glow reads better in red alone)
        }
        if (bs == 0) { lastGF = null; Why = "panel seen, mass not read"; return null; }
        lastGF = new[] { G, F };
        float KY = Hd * G / 19f, KX = Hd * G * .68f * F / 15.2f; PH = (int)((ys[2] - ys[0]) / KY) + 56; Soften((int)(HW * KY), true);
        var C = PanelAt(px, st, w, h, L0, ys[0] - 28 * KY, KX, KY); var C0 = Ink(C);
        int[] yc = { 28, (int)Math.Round(28 + (ys[1] - ys[0]) / KY), (int)Math.Round(28 + (ys[2] - ys[0]) / KY) };
        int[] x0 = new int[3]; for (int i = 0; i < 3; i++) x0[i] = Math.Max(0, (int)((ends[i] - L0) / KX)); int xe = (int)((far - L0) / KX);
        for (int i = 0; i < 3; i++) yc[i] = Mid(C0, yc[i], x0[i], xe);
        var A = Numbers5(C, C0, yc, x0, xe); string why = Why; var B = Numbers5(C, C[0], yc, x0, xe);
        if (A != null && B != null && (A.mass != B.mass || A.res != B.res)) { Why = "panel seen, two looks don't agree"; return null; }
        if (A == null && B == null) { Why = why; return null; }
        if ((A == null || B == null) && (A ?? B).sure < .045f) { Why = A == null ? why : "panel seen, only one look was sure"; return null; }
        if (A == null) B.inst = -1; else if (B != null && B.inst >= 0 && B.inst != A.inst) A.inst = -1;
        if (A != null && B != null) { A.looks = 2; A.sure = Math.Max(A.sure, B.sure); }
        var k = A ?? B; Why = "";
        // what the rest of the scanner measures from - following it, the lists, the mode line - is the 4.x title's size: about as
        // wide as the panel is here
        k.head = new Rectangle(t.Left, t.Top, (int)Math.Round(H * 19), t.Height);
        row5H = H; row5D = d; row5Top = (int)lab[0].Top; v5Lx = lx - t.Left; v5Y2 = ys[2] - t.Top; v5kx = KX; v5ky = KY;
        return k;
    }
    Rock Numbers5(float[][] c, float[] a, int[] yc, int[] x0, int xe)
    {
        var one = new float[a.Length]; for (int i = 0; i < one.Length; i++) one[i] = 1; var wt = NoLabel(c, a);
        float s1, s2, s3, u1, u2, u3; List<int> x1, x2, x3;
        string m = Row(a, one, yc[0], x0[0], xe, out s1, out x1, out u1); m = Whole(m, ref s1, ref u1, x1);
        int mass; if (m.Length < 1 || m.Length > 7 || !int.TryParse(m, out mass) || mass < 1) { Why = "panel seen, mass not read"; return null; }
        int end = x1[x1.Count - 1];                 // the numbers end in line
        string r = Row(a, wt, yc[1], Math.Max(x0[1], end - (int)(4.5f * Pitch)), end + 12, out s2, out x2, out u2);
        int res; if (!r.EndsWith("%") || !int.TryParse(r.TrimEnd('%'), out res) || res > 100) { Why = "panel seen, resistance not read"; return null; }
        if (Math.Abs(x2[x2.Count - 1] - end) > 10) { Why = "panel seen, resistance cut off"; return null; }
        if (Math.Min(u1, u2) < SURE) { Why = "panel seen, a digit could be either of two"; return null; }
        var k = new Rock { mass = mass, res = res, score = Math.Min(s1, s2), sure = Math.Min(u1, u2) };
        // the instability: the last number on its row (a laser's +10% can stand before it)
        string n = Row(a, wt, yc[2], Math.Max(x0[2], end - (int)(5.6f * Pitch)), end + 8, out s3, out x3, out u3); double dd;
        if (s3 >= .72f && u3 >= .03f && n.IndexOf('.') == n.Length - 3 && n.Length >= 4 && Math.Abs(x3[x3.Count - 1] - end) <= 6 && double.TryParse(n, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out dd)) k.inst = dd;
        float R = 0, G = 0, B = 0, q = 0;
        for (int y = yc[1] - 9; y <= yc[1] + 9; y++) for (int x = x2[0] - 7; x <= x2[x2.Count - 1] + 7 && x < PW; x++) { if (y < 0 || y >= PH || x < 0) continue; float v = a[y * PW + x]; if (v < 150) continue; R += c[0][y * PW + x]; G += c[1][y * PW + x]; B += c[2][y * PW + x]; q++; }
        if (q > 0) k.tint = (R - G) / q; if (q > 0) k.side = R / q - G / q > 51 ? 1 : G / q - R / q > 45 ? -1 : 0;
        Why = ""; return k;
    }
    // the middle of the number on a row, from where its ink is: the labels' OCR boxes can sit a few pixels off (Grom's turret,
    // 4 px low in one picture of the panel)
    int Mid(float[] a, int yc, int x0, int xe)
    {
        const int SP = 16; var rows = new int[2 * SP + 1]; int top = 0, ti = -1;
        for (int j = -SP; j <= SP; j++) { int y = yc + j; if (y < 0 || y >= PH) continue; int n = 0; for (int x = Math.Max(0, x0); x < Math.Min(PW, xe); x++) if (a[y * PW + x] > 140) n++; rows[j + SP] = n; if (n > top) { top = n; ti = j + SP; } }
        if (top < 3) return yc;
        int lo = ti, hi = ti; while (lo > 0 && rows[lo - 1] * 4 >= top) lo--; while (hi < 2 * SP && rows[hi + 1] * 4 >= top) hi++;
        int m = yc - SP + (lo + hi) / 2; return Math.Abs(m - yc) <= 12 ? m : yc;
    }
    // a mass is a whole number: one digit after a gap is the pointer beside it (Grom's turret, 20 Dec: "28650 <" read as 28650.4)
    string Whole(string m, ref float s, ref float u, List<int> at)
    {
        int i = m.IndexOf('.'); if (i < 0) return m;
        if (i != m.Length - 2 || i < 1 || rowS.Count != at.Count) return "";
        s = 1; u = 1; for (int j = 0; j < at.Count - 1; j++) { s = Math.Min(s, rowS[j]); u = Math.Min(u, rowU[j]); }
        at.RemoveAt(at.Count - 1); return m.Substring(0, i);
    }
    // the rock's name: the line between the title and MASS
    string Name5(Rectangle head)
    {
        foreach (var e in under)
            if (e.Value.Top > head.Bottom - 2 && e.Value.Top < row5Top - row5H * .5f && Math.Abs(e.Value.Left - head.Left) < row5H * 2 && e.Key.Length >= 3) return e.Key.Length > 24 ? e.Key.Substring(0, 24) : e.Key;
        return "";
    }

    // ---- the lists under the numbers: what the rock is made of, and what's in the hold. The same layout in every
    // shot, so each row's place is known: names by Windows' OCR (the page knows the ores and allows for a wrong letter), numbers
    // by their shapes like the rest. A number it isn't sure of is "?". The page checks them: an ore has only eight quality
    // values, and a rock's shares add up to 100
    public sealed class Lists { public string scu = "", used = "", cap = "", comp = "", cargo = ""; }   // comp, cargo: rows "a,b,c|a,b,c"
    public Rectangle Cargo;                         // the CARGO line in the last picture read, when there was no SCAN RESULTS: where that title would be
    bool loose;                                     // a narrow title's width is a rougher measure, so the lists' rows get a little more room
    float sure = SURE;                              // how sure Num must be
    string Num(float[] a, float[] one, int y, int x0, int x1, string like)
    {
        float s, u; List<int> at; string r = Row(a, one, y, x0, x1, out s, out at, out u, loose ? 10 : 7);
        return r == "" ? "" : s < .7f || u < sure || !System.Text.RegularExpressions.Regex.IsMatch(r, like) ? "?" : r;
    }
    // seen two ways (less of red and green: best on a bright sky; green alone: best by the red boxes in the hold's list). Sure in
    // one is enough, unless the other is sure of something else
    float[] red;                                    // the lists' picture in red alone
    string Num(float[] a, float[] b, float[] one, int y, int x0, int x1, string like)
    {
        string p = Num(a, one, y, x0, x1, like), q = Num(b, one, y, x0, x1, like);
        bool no = p == "" || p == "?", nq = q == "" || q == "?";
        // neither: Argo's orange has little green in it, so there they stand out in red
        if (no && nq && loose && red != null) { string z = Num(red, one, y, x0, x1, like); if (z != "" && z != "?") return z; }
        return no && nq ? (p == "" ? q : p) : no ? q : nq || p == q ? p : "?";
    }
    // one line of the panel through the OCR on its own, three times the size, dark on light: its words run together
    string Strip(float[] v, int top, int bottom, int from, int blank = 0)      // blank: nothing left of this is looked at
    {
        int W = PW * 3, H = (bottom - top) * 3; var o = new byte[W * H];
        for (int Y = 0; Y < H; Y++) for (int X = 0; X < W; X++)
        {
            float fx = Math.Min(PW - 1.001f, X / 3f), fy = top + Math.Min(bottom - top - 1.001f, Y / 3f); int x0 = (int)fx, y0 = (int)fy; float wx = fx - x0, wy = fy - y0; int k = y0 * PW + x0;
            float a = (v[k] * (1 - wx) + v[k + 1] * wx) * (1 - wy) + (v[k + PW] * (1 - wx) + v[k + PW + 1] * wx) * wy;
            o[Y * W + X] = fx < blank ? (byte)255 : (byte)(255 - Math.Max(0, Math.Min(255, a * 1.6f)));
        }
        var words = new List<KeyValuePair<float, string>>(); string s = "";
        foreach (var line in ocr(o, W, H).Lines) foreach (var wd in line.Words) if (wd.BoundingRect.X / 3 > from) words.Add(new KeyValuePair<float, string>((float)wd.BoundingRect.X, wd.Text));
        words.Sort((p, q) => p.Key.CompareTo(q.Key)); foreach (var e in words) s += e.Value;
        return s;
    }
    // How big the rock is, in SCU. Under 1 SCU the game writes thousandths: "583.45 mSCU". That's wider, so its digits sit further left, up against the end of COMPOSITION;
    // in the least of the three colours the orange label all but goes and the white figure stays. Which of the two it is, the mass
    // says: they're a thousand times apart, and a rock is 1,126 kg a SCU of iron down to 142 of inert (six rocks, 15 Dec)
    static bool Fits(string scu, int mass)
    {
        double v; return double.TryParse(scu, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && mass > 0 && v / mass > .00025 && v / mass < .0075;
    }
    string Size(float[][] c, float[] g, float[] one, int mass)
    {
        string a = Num(g, c[1], one, 323, 270, 358, @"^\d+\.\d\d$"), b = "";
        var w = new float[g.Length]; for (int i = 0; i < w.Length; i++) w[i] = Math.Min(g[i], c[2][i]);
        {
            float s, u; List<int> at; string r = Row(w, one, 323, 250, 338, out s, out at, out u, 7), d = r.Replace(".", "");
            int nd;                                  // the last digit always sits in the same place, just before the m (60 made-up pictures: 325 to 332)
            if (s >= .7f && u >= .035f && d.Length >= 3 && d.Length <= 5 && (r == d || r.IndexOf('.') == r.Length - 3) && at[at.Count - 1] > 321 && at[at.Count - 1] < 335 && int.TryParse(d, out nd))
            {
                string v = (nd / 100000.0).ToString("0.00000", System.Globalization.CultureInfo.InvariantCulture);      // always two decimals, so the point needn't be seen
                if (Fits(v, mass)) b = v;
            }
        }
        bool fa = Fits(a, mass);
        return fa == (b != "") ? "?" : fa ? a : b;
    }
    // CARGO 20.31 / 32.00 SCU. False if there's no such thing in it, or the size isn't one a hold can be
    static bool Total(string top, Lists L)
    {
        var m = System.Text.RegularExpressions.Regex.Match(System.Text.RegularExpressions.Regex.Replace(top, "^[CGO][A-Z]{2,3}[O0]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Replace('O', '0').Replace('o', '0').Replace(',', '.'), @"(\d{1,4}\.\d\d)/(\d{1,4}\.\d\d)");
        if (!m.Success) return false;
        L.used = m.Groups[1].Value.TrimStart('0'); if (L.used.StartsWith(".")) L.used = "0" + L.used; L.cap = m.Groups[2].Value;   // the O of CARGO can stick to it: 010.31
        return ListVotes.Sizes.Contains(L.cap);
    }
    // head: the title, in this picture's pixels; rock: the composition too (not just the hold)
    public Lists ReadLists(Bitmap bmp, Rectangle head, bool rock, int mass)
    {
        int w = bmp.Width, h = bmp.Height;
        var lk = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        int st = lk.Stride; var px = new byte[st * h]; Marshal.Copy(lk.Scan0, px, 0, px.Length); bmp.UnlockBits(lk);
        PW = 470; PH = 975; Soften(head.Width);
        var c = Panel(px, st, w, h, head); red = c[0]; var g = new float[c[0].Length]; for (int i = 0; i < g.Length; i++) g[i] = Math.Min(c[0][i], c[1][i]); var one = new float[g.Length]; for (int i = 0; i < one.Length; i++) one[i] = 1;   // red or green, whichever is less: orange, white and the pink on red all stand out in it, and a bright sky doesn't
        // twice the size, dark on light, for the OCR
        int W = PW * 2, H = (PH - 280) * 2; var o = new byte[W * H];
        for (int Y = 0; Y < H; Y++) for (int X = 0; X < W; X++)
        {
            int x = X / 2, y = 280 + Y / 2, x1 = Math.Min(PW - 1, x + (X & 1)), y1 = Math.Min(PH - 1, y + (Y & 1));
            float v = (g[y * PW + x] + g[y * PW + x1] + g[y1 * PW + x] + g[y1 * PW + x1]) / 4;
            o[Y * W + X] = (byte)(255 - Math.Min(255, v * 1.6f));
        }
        var words = new List<KeyValuePair<PointF, string>>(); string top = ""; var stuck = new List<float>();
        foreach (var line in ocr(o, W, H).Lines) foreach (var wd in line.Words)
        {
            var b = wd.BoundingRect; float cx = (float)(b.X + b.Width / 2) / 2, cy = 280 + (float)(b.Y + b.Height / 2) / 2;
            words.Add(new KeyValuePair<PointF, string>(new PointF(cx, cy), wd.Text));
            if (b.X / 2 < 100 && (b.X + b.Width) / 2 > 145) stuck.Add(cy);      // a share run into its name: "100.00%IRON"
        }
        words.Sort((p, q) => p.Key.X.CompareTo(q.Key.X));
        Func<float, int, int, string> name = (y, x0, x1) => { string n = ""; foreach (var e in words) if (Math.Abs(e.Key.Y - y) < 14 && e.Key.X > x0 && e.Key.X < x1) n += Letters(e.Value); return n.Length > 24 ? n.Substring(0, 24) : n; };
        var L = new Lists(); const string QUAL = @"^(0|\d{3}|1000)$", TWO = @"^\d+\.\d\d%?$";        // a quality; a share or an amount: two decimals always
        if (rock)
        {
            L.scu = Size(c, g, one, mass);
            for (int i = 0; i < 5; i++)
            {
                float y = 412.5f + 35.6f * i; string n = name(y, 118, 342), pc = Num(g, c[1], one, (int)y, 18, 120, TWO), q = Num(g, c[1], one, (int)y, 345, 420, QUAL);
                if (stuck.Exists(v => Math.Abs(v - y) < 14)) { string n2 = Letters(Strip(g, (int)y - 15, (int)y + 16, 125, 130)); int cut = n2.Length; if (cut > 24) n2 = n2.Substring(0, 24); if (cut > n.Length) n = n2; }
                if (n.Length < 3 && q == "") break;
                L.comp += (i > 0 ? "|" : "") + pc.TrimEnd('%') + "," + n + "," + q;
            }
        }
        foreach (var e in words) if (Math.Abs(e.Key.Y - 675) < 18 && e.Key.X > 60) top += e.Value;
        if (!Total(top, L)) foreach (int ch in new[] { 0, 1 })      // a total or a size that can't be right: that one line again, in red alone, then green alone
        {
            string one3 = Strip(c[ch], 645, 705, 40);
            var L2 = new Lists(); if (Total(one3, L2)) { L.used = L2.used; L.cap = L2.cap; break; }
        }
        for (int i = 0; i < 5; i++)
        {
            float y = 806.5f + 35.6f * i; string n = name(y, 18, 252), q = Num(g, c[1], one, (int)y, 255, 318, QUAL), s = Num(g, c[1], one, (int)y, 320, 386, TWO);
            if (n.Length < 3 && q == "" && s == "") break;
            L.cargo += (i > 0 ? "|" : "") + n + "," + q + "," + s;
        }
        return L;
    }

    // 5.0's composition (Grom's MOLE and Golem, 20 Dec): under the numbers, "COMPOSITION 10.15 SCU", a bar, then a row a part,
    // "5.25%  TIN (ORE)  537" (share, name, quality; inert is 0), in the same digits as the numbers. The OCR finds the rows and
    // their names (it can't tell 5.0's slashed 0 from 8, or keep a row's columns together); the digits are matched as the numbers
    // are, at the size they were read at. A pilot's is under the numbers, the MOLE turret's beside them, level with the title.
    // The hold is a panel of its own in 5.0, not read here
    bool compRight;                                 // the last composition found was beside the numbers
    public Lists ReadLists5(Bitmap bmp, Rectangle head, int mass)
    {
        var L = new Lists(); if (row5H <= 0 || v5ky <= 0) return L;
        int w = bmp.Width, h = bmp.Height;
        var lk = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        int st = lk.Stride; var px = new byte[st * h]; Marshal.Copy(lk.Scan0, px, 0, px.Length); bmp.UnlockBits(lk);
        foreach (bool right in new[] { compRight, !compRight })
        {
            L = Comp5(px, st, w, h, head, mass, right);
            if (L != null) { compRight = right; return L; }
        }
        return new Lists { scu = "?" };
    }
    // null: no COMPOSITION there
    Lists Comp5(byte[] px, int st, int w, int h, Rectangle head, int mass, bool right)
    {
        var L = new Lists(); float H = row5H, d = row5D; Soften((int)(HW * v5ky), true);
        PW = (int)(H * 27 / v5kx); PH = (int)(d * (right ? 8 : 11) / v5ky);
        var c = right ? PanelAt(px, st, w, h, head.Left + v5Lx + H * 23, head.Top - d, v5kx, v5ky) : PanelAt(px, st, w, h, head.Left + v5Lx - H * .5f, head.Top + v5Y2 + d * .7f, v5kx, v5ky); red = c[0];
        var g = new float[c[0].Length]; for (int i = 0; i < g.Length; i++) g[i] = Math.Min(c[0][i], c[1][i]); var one = new float[g.Length]; for (int i = 0; i < one.Length; i++) one[i] = 1;
        int W = PW * 2, HH = PH * 2; var o = new byte[W * HH];     // twice the size, dark on light, for the OCR
        for (int Y = 0; Y < HH; Y++) for (int X = 0; X < W; X++)
        {
            int x = X / 2, y = Y / 2, x1 = Math.Min(PW - 1, x + (X & 1)), y1 = Math.Min(PH - 1, y + (Y & 1));
            o[Y * W + X] = (byte)(255 - Math.Min(255, (g[y * PW + x] + g[y * PW + x1] + g[y1 * PW + x] + g[y1 * PW + x1]) / 4 * 1.6f));
        }
        // the words, in rows (a row is .8 of the numbers' spacing below the last)
        var rows = new List<List<RectangleF>>(); var text = new List<List<string>>(); float near = d / v5ky * .3f;
        foreach (var line in ocr(o, W, HH).Lines) foreach (var wd in line.Words)
        {
            var b = wd.BoundingRect; var r = new RectangleF((float)b.X / 2, (float)b.Y / 2, (float)b.Width / 2, (float)b.Height / 2); float cy = r.Top + r.Height / 2;
            int at = rows.FindIndex(q => Math.Abs(q[0].Top + q[0].Height / 2 - cy) < near);
            if (at < 0) { rows.Add(new List<RectangleF>()); text.Add(new List<string>()); at = rows.Count - 1; }
            rows[at].Add(r); text[at].Add(wd.Text.ToUpperInvariant());
        }
        var order = new List<int>(); for (int i = 0; i < rows.Count; i++) order.Add(i); order.Sort((p, q) => rows[p][0].Top.CompareTo(rows[q][0].Top));
        const string QUAL = @"^(0|\d{3}|1000)$", PC = @"^\d{1,3}\.\d\d%$";
        var I = System.Globalization.CultureInfo.InvariantCulture; int n = 0; double sum = 0; bool all = true, comp = false; float last = 0, D = d / v5ky;
        foreach (int i in order)
        {
            // the name: the words of letters (more letters than digits); the share left of it, the quality right
            float nl = 1e9f, nr = -1, top = 1e9f, bot = -1, scu = PW; var nw = new List<int>();
            for (int j = 0; j < rows[i].Count; j++)
            {
                string raw = text[i][j]; int al = 0, dg = 0; foreach (char ch in raw) if (ch >= 'A' && ch <= 'Z') al++; else if (ch >= '0' && ch <= '9') dg++;
                if (raw == "SCU") { scu = rows[i][j].Left; continue; }
                if (al >= 2 && dg < al) nw.Add(j);
            }
            if (!comp && scu < PW)          // the title's row, by its SCU (the OCR can lose COMPOSITION, or make "COXPOSmON" of it)
            {
                comp = true; float from = 0; foreach (int j in nw) from = Math.Max(from, rows[i][j].Right);
                var e = rows[i][0]; int ym = Mid(g, (int)(e.Top + e.Height / 2), 0, PW); last = ym;
                string v = Num(g, c[1], one, ym, Math.Max((int)from + 2, (int)(scu - D * 3.5f)), (int)scu - 1, @"^\d+\.\d\d$"); if (Fits(v, mass)) L.scu = v;
                continue;
            }
            if (nw.Count == 0) continue;
            nw.Sort((p, q) => rows[i][p].Left.CompareTo(rows[i][q].Left));
            {   // the quality read as letters ("659" as "SSS"): the last word, if the digits make a quality of it
                var e = rows[i][nw[nw.Count - 1]]; int ym = (int)(e.Top + e.Height / 2);
                string q = nw.Count > 1 && text[i][nw[nw.Count - 1]].IndexOf('(') < 0 ? Num(g, c[1], one, ym, (int)e.Left - 2, (int)e.Right + 2, QUAL) : "";
                if (q != "" && q != "?") nw.RemoveAt(nw.Count - 1);
            }
            string name = ""; foreach (int j in nw) { var e = rows[i][j]; name += Letters(text[i][j]); nl = Math.Min(nl, e.Left); nr = Math.Max(nr, e.Right); top = Math.Min(top, e.Top); bot = Math.Max(bot, e.Bottom); }
            int y = Mid(g, (int)((top + bot) / 2), 0, PW);
            if (!comp) { if (name.StartsWith("COMP") || Near(name.Length > 11 ? name.Substring(0, 11) : name, "COMPOSITION", 3)) { comp = true; last = y; string v = Num(g, c[1], one, y, (int)nr + 2, (int)scu - 1, @"^\d+\.\d\d$"); if (Fits(v, mass)) L.scu = v; } continue; }
            if (y - last > D * (n == 0 ? 3.8f : 1.2f)) break;      // past the list: the bar's three rows down, then a row each .8 of the numbers' spacing
            last = y;
            if (n >= 5 || name.Length < 3) continue;
            string pc = Num(g, c[1], one, y, 0, (int)nl - 1, PC); if (pc == "") continue;     // not a row of it: EASY, LOCK TARG AUTO
            sure = .045f; string ql = Num(g, c[1], one, y, (int)nr + 2, PW, QUAL); sure = SURE;   // surer: a 9 has no 5.0 picture to match (Grom's 659 came out 650 at 1080p, .03 sure)
            if (pc == "?") all = false; else sum += double.Parse(pc.TrimEnd('%'), I);
            L.comp += (n++ > 0 ? "|" : "") + pc.TrimEnd('%') + "," + (name.Length > 24 ? name.Substring(0, 24) : name) + "," + ql;
        }
        if (!comp) return null;
        if (n > 0 && all && Math.Abs(sum - 100) > .05) L.comp = "";      // the shares add up to 100.00: one misread or missed
        if (L.scu == "") L.scu = "?";
        return L;
    }

    // the line above the crosshair: 1 Fracture Mode, 2 Extraction (or Collection) Mode, 0 neither could be read
    public int Mode(Bitmap bmp, int head)
    {
        int w = bmp.Width, h = bmp.Height;
        var lk = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        int st = lk.Stride; var px = new byte[st * h]; Marshal.Copy(lk.Scan0, px, 0, px.Length); bmp.UnlockBits(lk);
        float s = Math.Max(1f, Math.Min(4f, 340f / head)); int W = (int)(w * s), H = (int)(h * s);
        foreach (int ch in new[] { 2, 1 })         // red first: orange stands out most in it, whatever the sky
        {
            var v = new float[w * h]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) v[y * w + x] = px[y * st + x * 4 + ch];
            var bg = Blur(v, w, h, Math.Max(4, head / 12)); var o = new byte[W * H];
            for (int Y = 0; Y < H; Y++) for (int X = 0; X < W; X++)
            {
                float fx = Math.Min(w - 1.001f, X / s), fy = Math.Min(h - 1.001f, Y / s); int x0 = (int)fx, y0 = (int)fy; float wx = fx - x0, wy = fy - y0; int i = y0 * w + x0;
                int r = x0 + 1 < w ? 1 : 0, d = y0 + 1 < h ? w : 0;
                float a = (v[i] * (1 - wx) + v[i + r] * wx) * (1 - wy) + (v[i + d] * (1 - wx) + v[i + d + r] * wx) * wy;
                o[Y * W + X] = (byte)(255 - Math.Max(0, Math.Min(255, (a - bg[i]) * 2.2f)));
            }
            foreach (var line in ocr(o, W, H).Lines)
            {
                string all = ""; foreach (var wd in line.Words) all += Letters(wd.Text);
                if (Has(all, "EXTRACTION", 2) || Has(all, "COLLECTION", 2)) return 2;
                if (Has(all, "FRACTURE", 2)) return 1;
            }
        }
        return 0;
    }
    static bool Has(string s, string word, int max) { for (int i = 0; i + word.Length <= s.Length + max; i++) for (int n = word.Length - 1; n <= word.Length + 1; n++) if (i + n <= s.Length && Near(s.Substring(i, n), word, max)) return true; return false; }

    List<KeyValuePair<string, Rectangle>> under = new List<KeyValuePair<string, Rectangle>>(); List<RectangleF> underF = new List<RectangleF>();      // the other lines in that picture, and where each starts
    // the panel's title, found by Windows' OCR on a picture of what stands out from its surroundings
    int searches;
    Rectangle Title(byte[] px, int st, int w, int h, int screenH, out string name, float bigger = 1f, bool soft = false, int ch = 2)
    {
        name = ""; Cargo = Rectangle.Empty; float cl = 0, cy0 = 0, cw = 0;
        float s = bigger * Math.Max(1f, Math.Min(2.7f, 2880f / screenH));
        float sx = soft ? s * 1.6f : s, most = Windows.Media.Ocr.OcrEngine.MaxImageDimension / Math.Max(w * sx, h * s); if (most < 1) { s *= most; sx *= most; }
        int W = (int)(w * sx), H = (int)(h * s);
        var y8 = new float[w * h];
        for (int y = 0, i = 0; y < h; y++) for (int x = 0, r = y * st; x < w; x++, r += 4, i++) y8[i] = px[r + ch];  // red: the title is orange, and a bright blue sky has little red in it (green: 5.0 draws Argo's title green)
        int rad = Math.Max(6, screenH / 70);
        var bg = Blur(y8, w, h, rad);
        var o = new byte[W * H];
        for (int Y = 0; Y < H; Y++)
        {
            float fy = (Y + .5f) / s - .5f; int y0 = Math.Max(0, Math.Min(h - 1, (int)Math.Floor(fy))), y1 = Math.Min(h - 1, y0 + 1); float wy = Math.Max(0, fy - y0);
            for (int X = 0; X < W; X++)
            {
                float fx = (X + .5f) / sx - .5f; int x0 = Math.Max(0, Math.Min(w - 1, (int)Math.Floor(fx))), x1 = Math.Min(w - 1, x0 + 1); float wx = Math.Max(0, fx - x0);
                int a = y0 * w, b = y1 * w;
                float v = (y8[a + x0] * (1 - wx) + y8[a + x1] * wx) * (1 - wy) + (y8[b + x0] * (1 - wx) + y8[b + x1] * wx) * wy, g = bg[a + x0];
                float d = (v - g) / Math.Max(40f, 255f - g);          // how far it stands out, of how far it could
                o[Y * W + X] = soft ? (byte)(255 - Math.Max(0, Math.Min(255, (d - .12f) * 425))) : d > .38f ? (byte)0 : (byte)255;
            }
        }
        var res = ocr(o, W, H);
        Rectangle t = Rectangle.Empty; var lines = new List<KeyValuePair<string, Rectangle>>(); var linesF = new List<RectangleF>();
        foreach (var line in res.Lines)
        {
            string txt = ""; float l = 1e9f, tp = 1e9f, r = -1, b = -1; bool started = false, ended = false;
            foreach (var wd in line.Words)
            {
                string u = Letters(wd.Text); var br = wd.BoundingRect; txt += u;
                if (ended) continue;
                if (!started && !(Near(u, "SCAN", 1) || Near(u, "SCANRESULTS", 3))) continue;
                bool spaced = started && u.Length >= 3 && u.Length <= 8 && u.StartsWith("RES") && !Near(u, "RESULTS", 2);   // 5.0's letter-spaced title on the Golem reads "RES**S", its box taking in the line under it
                started = true; l = Math.Min(l, (float)br.X); r = Math.Max(r, (float)(br.X + br.Width));
                if (!spaced) { tp = Math.Min(tp, (float)br.Y); b = Math.Max(b, (float)(br.Y + br.Height)); }
                if (Near(u, "RESULTS", 2) || Near(u, "SCANRESULTS", 3) || spaced) ended = true;
            }
            if (ended && t.IsEmpty) { t = Rectangle.FromLTRB((int)(l / sx), (int)(tp / s), (int)Math.Ceiling(r / sx), (int)Math.Ceiling(b / s)); continue; }
            var w0 = line.Words[0].BoundingRect; lines.Add(new KeyValuePair<string, Rectangle>(txt, new Rectangle((int)(w0.X / sx), (int)(w0.Y / s), (int)(w0.Width / sx), (int)(w0.Height / s))));
            linesF.Add(new RectangleF((float)w0.X / sx, (float)w0.Y / s, (float)w0.Width / sx, (float)w0.Height / s));
        }
        if (t.IsEmpty)                              // 5.0's letter-spaced title (the Golem) can come out as two lines, SCAN and RES**S
            foreach (var l1 in res.Lines)
            {
                if (l1.Words.Count != 1 || !Near(Letters(l1.Words[0].Text), "SCAN", 1)) continue; var a1 = l1.Words[0].BoundingRect;
                foreach (var l2 in res.Lines)
                {
                    string u2 = ""; foreach (var wd in l2.Words) u2 += Letters(wd.Text); var a2 = l2.Words[0].BoundingRect; var z = l2.Words[l2.Words.Count - 1].BoundingRect;
                    if (u2.Length >= 3 && u2.Length <= 8 && u2.StartsWith("RES") && !u2.StartsWith("RESI") && a2.X > a1.X + a1.Width && a2.X < a1.X + a1.Width * 2.2 && Math.Abs(a2.Y - a1.Y) < a1.Height * 1.3)
                    { t = Rectangle.FromLTRB((int)(a1.X / sx), (int)(a1.Y / s), (int)Math.Ceiling((z.X + z.Width) / sx), (int)Math.Ceiling((a1.Y + a1.Height) / s)); break; }
                }
                if (!t.IsEmpty) break;
            }
        if (t.IsEmpty)                              // not aiming at a rock: the hold's line is still there, and says where the rest is
        {
            foreach (var line in res.Lines) foreach (var wd in line.Words) if (Near(Letters(wd.Text), "CARGO", 1)) { var b = wd.BoundingRect; cl = (float)b.X; cy0 = (float)(b.Y + b.Height / 2); cw = (float)b.Width; }
            if (cw > 0) foreach (var line in res.Lines) foreach (var wd in line.Words)
            {
                var b = wd.BoundingRect; float r = (float)(b.X + b.Width), k = (r - cl) / 403f;
                if (Near(Letters(wd.Text), "SCU", 1) && Math.Abs(b.Y + b.Height / 2 - cy0) < b.Height && r - cl > 3.5f * cw && r - cl < 5.5f * cw)
                    Cargo = new Rectangle((int)Math.Round((cl - 5 * k) / sx), (int)Math.Round(cy0 / s - 674 * k / sx) - 8, (int)Math.Round(HW * k / sx), 16);
            }
        }
        under = lines; underF = linesF;
        return t.IsEmpty || t.Width < 4 * t.Height || t.Width > 30 * t.Height ? Rectangle.Empty : t;
    }
    static string Letters(string s) { var b = new System.Text.StringBuilder(); foreach (char c in s.ToUpperInvariant()) if (c >= 'A' && c <= 'Z') b.Append(c); else if (c == '0') b.Append('O'); else if (c == '5') b.Append('S'); else if (c == '1') b.Append('I'); return b.ToString(); }
    static bool Near(string a, string b, int max)
    {
        if (Math.Abs(a.Length - b.Length) > max) return false;
        var p = new int[b.Length + 1]; for (int j = 0; j <= b.Length; j++) p[j] = j;
        for (int i = 1; i <= a.Length; i++) { int d = p[0]; p[0] = i; for (int j = 1; j <= b.Length; j++) { int t = p[j]; p[j] = Math.Min(Math.Min(p[j], p[j - 1]) + 1, d + (a[i - 1] == b[j - 1] ? 0 : 1)); d = t; } }
        return p[b.Length] <= max;
    }
    static float[] Blur(float[] a, int w, int h, int r)
    {
        var t = new float[w * h]; var o = new float[w * h];
        for (int y = 0; y < h; y++) { float s = 0; int q = y * w; for (int x = -r; x <= r; x++) s += a[q + Math.Max(0, Math.Min(w - 1, x))]; for (int x = 0; x < w; x++) { t[q + x] = s / (2 * r + 1); s += a[q + Math.Min(w - 1, x + r + 1)] - a[q + Math.Max(0, x - r)]; } }
        for (int x = 0; x < w; x++) { float s = 0; for (int y = -r; y <= r; y++) s += t[Math.Max(0, Math.Min(h - 1, y)) * w + x]; for (int y = 0; y < h; y++) { o[y * w + x] = s / (2 * r + 1); s += t[Math.Min(h - 1, y + r + 1) * w + x] - t[Math.Max(0, y - r) * w + x]; } }
        return o;
    }

    // the panel under its title, scaled so the title is HW wide: three colour planes, the sky's share taken off
    int PW = 470; const int PX = 30; int PH = 240;  // PW: 470 (640 for a 5.0 panel's rows); PX: how far left of the title it starts; PH: 240 for the three numbers, more for the lists under them
    float[][] Panel(byte[] px, int st, int w, int h, Rectangle t)
    {
        float k = t.Width / (float)HW; return PanelAt(px, st, w, h, t.Left - PX * k, t.Top + t.Height / 2f, k, k);
    }
    // any part of the picture: panel pixel x, y is the picture's left + x * kx, top + y * ky
    float[][] PanelAt(byte[] px, int st, int w, int h, float left, float top, float kx, float ky)
    {
        var c = new float[3][]; for (int i = 0; i < 3; i++) c[i] = new float[PW * PH];
        for (int y = 0; y < PH; y++) for (int x = 0; x < PW; x++)
        {
            float fx = Math.Max(0, Math.Min(w - 1.001f, left + x * kx)), fy = Math.Max(0, Math.Min(h - 1.001f, top + y * ky));
            int x0 = (int)fx, y0 = (int)fy; float wx = fx - x0, wy = fy - y0; int x1 = Math.Min(w - 1, x0 + 1), y1 = Math.Min(h - 1, y0 + 1);
            for (int i = 0; i < 3; i++)
                c[i][y * PW + x] = (px[y0 * st + x0 * 4 + 2 - i] * (1 - wx) + px[y0 * st + x1 * 4 + 2 - i] * wx) * (1 - wy) + (px[y1 * st + x0 * 4 + 2 - i] * (1 - wx) + px[y1 * st + x1 * 4 + 2 - i] * wx) * wy;
        }
        // the sky: the lower quarter of what's around each spot (text covers less than that)
        const int D = 3, R = 9; int sw = PW / D, sh = PH / D; var hist = new int[256];
        for (int i = 0; i < 3; i++)
        {
            var m = new float[sw * sh];
            for (int y = 0; y < sh; y++) for (int x = 0; x < sw; x++)
            {
                Array.Clear(hist, 0, 256); int n = 0;
                for (int yy = Math.Max(0, y - R); yy <= Math.Min(sh - 1, y + R); yy++) for (int xx = Math.Max(0, x - R); xx <= Math.Min(sw - 1, x + R); xx++) { hist[(int)c[i][yy * D * PW + xx * D]]++; n++; }
                int want = n / 4, v = 0, sum = hist[0]; while (sum <= want && v < 255) sum += hist[++v];
                m[y * sw + x] = v;
            }
            for (int y = 0; y < PH; y++) for (int x = 0; x < PW; x++)
            {
                float g = m[Math.Min(sh - 1, y / D) * sw + Math.Min(sw - 1, x / D)];
                c[i][y * PW + x] = Math.Max(0, Math.Min(255, (c[i][y * PW + x] - g) / Math.Max(30f, 255f - g) * 255f));
            }
        }
        return c;
    }
    // white, red and green stay; orange (more green than blue, by a lot) goes
    float[] Ink(float[][] c)
    {
        var o = new float[PW * PH];
        for (int i = 0; i < o.Length; i++) { float R = c[0][i], G = c[1][i], B = c[2][i]; o[i] = Math.Max(0, Math.Min(Math.Max(R, G), R >= G ? 255 - 4 * Math.Max(0, G - B - 25) : 255)); }
        return o;
    }

    // counts for less where a label's orange strokes are (and their soft edges), unless the number is drawn over them
    float[] NoLabel(float[][] c, float[] a)
    {
        var o = new bool[PW * PH]; var r = new float[PW * PH];
        for (int i = 0; i < o.Length; i++) o[i] = c[0][i] > 90 && c[0][i] - c[2][i] > 60 && c[1][i] - c[2][i] > 28;
        for (int y = 0; y < PH; y++) for (int x = 0; x < PW; x++)
        {
            bool near = false; for (int j = -1; j <= 1 && !near; j++) for (int i = -1; i <= 1; i++) { int yy = y + j, xx = x + i; if (yy >= 0 && yy < PH && xx >= 0 && xx < PW && o[yy * PW + xx]) { near = true; break; } }
            r[y * PW + x] = near && a[y * PW + x] < 170 ? .6f : 1f;
        }
        return r;
    }

    struct Hit { public float v; public int x; public char c; }
    // one row's number: its digits, where they sit and how sure
    string Row(float[] a, float[] wt, int yc, int x0, int xEnd, out float score, out List<int> at, out float sure, int dy = 5, float gapMax = 1.75f)
    {
        var hits = new List<Hit>(); var f = new float[GW * GH]; var ww = new float[GW * GH]; score = 0; sure = 0; at = new List<int>();
        for (int y = yc - dy; y <= yc + dy; y++)
            for (int x = x0; x < Math.Min(xEnd, PW - GW / 2 - 1); x++)
            {
                if (y - GH / 2 < 0 || y + GH / 2 >= PH || x - GW / 2 < 0) continue;
                float mn = 1e9f, mx = -1; int q = 0; float sw = 0, sf = 0, sff = 0;
                for (int j = -GH / 2; j <= GH / 2; j++) { int p = (y + j) * PW + x - GW / 2; for (int i = 0; i < GW; i++) { float v = a[p + i], u = wt[p + i]; ww[q] = u; f[q++] = v; sw += u; sf += u * v; sff += u * v * v; if (v < mn) mn = v; if (v > mx) mx = v; } }
                if (mx - mn < 60 || sw < f.Length * .5f) continue;
                float vf = sff - sf * sf / sw; if (vf < 1) continue;
                foreach (var g in soft) { var t = g.Value; float st = 0, stt = 0, s = 0; for (int i = 0; i < t.Length; i++) { float u = ww[i] * t[i]; st += u; stt += u * t[i]; s += u * f[i]; } s = (s - st * sf / sw) / (float)Math.Sqrt(Math.Max(1f, (stt - st * st / sw)) * vf); if (s > .66f) hits.Add(new Hit { v = s, x = x, c = g.Key }); }
            }
        hits.Sort((p, q) => q.v.CompareTo(p.v));
        var got = new List<Hit>();
        foreach (var e in hits) { bool ok = true; foreach (var g in got) if (Math.Abs(g.x - e.x) < 10) { ok = false; break; } if (ok) got.Add(e); }
        got.Sort((p, q) => p.x.CompareTo(q.x));
        // the digits are evenly spaced (Pitch), half as much again over a point: the best unbroken run
        List<Hit> best = null; float bs = 0;
        for (int i = 0; i < got.Count; i++)
        {
            var run = new List<Hit> { got[i] }; float s = got[i].v;
            for (int j = i + 1; j < got.Count; j++) { float gap = (got[j].x - got[j - 1].x) / Pitch; if (gap > .8f && gap < gapMax) { run.Add(got[j]); s += got[j].v; } else break; }
            if (s > bs) { bs = s; best = run; }
        }
        if (best == null) return "";
        var sb = new System.Text.StringBuilder(); score = 1; sure = 1; rowS.Clear(); rowU.Clear();
        for (int i = 0; i < best.Count; i++)
        {
            if (i > 0 && best[i].c != '%' && (best[i].x - best[i - 1].x) / Pitch > 1.25f) sb.Append('.');   // (the % is wider: its middle is further along)
            sb.Append(best[i].c); at.Add(best[i].x); score = Math.Min(score, best[i].v); float su = 1;
            foreach (var e in hits) if (e.c != best[i].c && Math.Abs(e.x - best[i].x) < 4) { su = best[i].v - e.v; break; }   // how far ahead of the next likeliest digit
            sure = Math.Min(sure, su); rowS.Add(best[i].v); rowU.Add(su);
            if (best[i].c == '%') break;
        }
        return sb.ToString();
    }
    const float Pitch = 15.2f;
    readonly List<float> rowS = new List<float>(), rowU = new List<float>();   // the last row's digits: each one's score and lead
    static readonly float[] RowAt = { .417f, .589f, .761f };   // MASS, RESISTANCE, INSTABILITY: this far under the title's middle, of its width

    Rock Numbers(byte[] px, int st, int w, int h, Rectangle t)
    {
        // a bright sky: it's blue, so the red in it stays low and even while rocks
        // drift through it, and white, orange and red text are all full of red. So a second look in red alone; a number the two
        // looks both give and don't agree on isn't used
        PW = 470; PH = 240; Soften(t.Width); var c = Panel(px, st, w, h, t);
        var A = Numbers(c, t, Ink(c)); string why = Why; var B = Numbers(c, t, c[0]);
        if (A != null && B != null && (A.mass != B.mass || A.res != B.res)) { Why = "panel seen, two looks don't agree"; return null; }
        if (A == null && B == null) { Why = why; return null; }
        if ((A == null || B == null) && (A ?? B).sure < .045f) { Why = A == null ? why : "panel seen, only one look was sure"; return null; }   // one look on its own has to be surer (135 pictures, 15 Dec: right ones .050 up, wrong ones .035 down)
        if (A == null) B.inst = -1; else if (B != null && B.inst >= 0 && B.inst != A.inst) A.inst = -1;   // the instability is only as good as the first look
        if (A != null && B != null) { A.looks = 2; A.sure = Math.Max(A.sure, B.sure); } Why = ""; return A ?? B;
    }
    Rock Numbers(float[][] c, Rectangle t, float[] a)
    {
        var one = new float[a.Length]; for (int i = 0; i < one.Length; i++) one[i] = 1; var wt = NoLabel(c, a);
        float s1, s2, s3, u1, u2, u3; List<int> x1, x2, x3;
        string m = Row(a, one, (int)(RowAt[0] * HW), (int)(PX + .5f * HW), PW, out s1, out x1, out u1);
        int mass; if (m.Length < 1 || m.Length > 7 || !int.TryParse(m, out mass) || mass < 1) { Why = "panel seen, mass not read"; return null; }
        int from = x1[0] - 4;                       // the three numbers start in line: nothing left of the mass is part of them
        string r = Row(a, wt, (int)(RowAt[1] * HW), from, from + 80, out s2, out x2, out u2);
        int res; if (!r.EndsWith("%") || !int.TryParse(r.TrimEnd('%'), out res) || res > 100) { Why = "panel seen, resistance not read"; return null; }
        if (Math.Abs(x2[0] - x1[0]) > 5) { Why = "panel seen, resistance cut off"; return null; }
        if (Math.Min(u1, u2) < SURE) { Why = "panel seen, a digit could be either of two"; return null; }
        var k = new Rock { mass = mass, res = res, score = Math.Min(s1, s2), sure = Math.Min(u1, u2) };
        string n = Row(a, wt, (int)(RowAt[2] * HW), from, from + 160, out s3, out x3, out u3); double d;
        bool clear = t.Width >= 105 && s3 >= .72f && u3 >= .03f;       // drawn over its own label: only when it's clear, and not on a 1080p panel
        if (clear && n.IndexOf('.') == n.Length - 3 && n.Length >= 4 && Math.Abs(x3[0] - x1[0]) <= 5 && double.TryParse(n, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) k.inst = d;
        // its colour: what the resistance's brightest parts are made of
        float R = 0, G = 0, B = 0, q = 0; int yc = (int)(RowAt[1] * HW);
        for (int y = yc - 9; y <= yc + 9; y++) for (int x = x2[0] - 7; x <= x2[x2.Count - 1] + 7 && x < PW; x++) { float v = a[y * PW + x]; if (v < 150) continue; R += c[0][y * PW + x]; G += c[1][y * PW + x]; B += c[2][y * PW + x]; q++; }
        if (q > 0) k.tint = (R - G) / q; if (q > 0) k.side = R / q - G / q > 51 ? 1 : G / q - R / q > 45 ? -1 : 0;
        Why = ""; return k;
    }
}
