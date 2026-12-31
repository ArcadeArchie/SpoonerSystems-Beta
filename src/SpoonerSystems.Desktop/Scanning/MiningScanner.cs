// Adapted from the private 0.2.11 SpoonerSystems.cs Windows screen readers.
// The glyph tables and thresholds match the supported game HUDs.
#nullable disable
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop.Scanning;
sealed class MiningScanner
{
    public volatile bool Enabled, Wanted;
    public Action<int, Rectangle> Found;            // a number read twice running, and where it is on screen (every read)
    public Action Lost;                             // the number hasn't been seen for a moment
    // MINING > BREAK (15 Dec): the rock's own numbers, off the SCAN RESULTS panel - and that it's gone
    public Action<RockReader.Rock> RockFound; public Action RockLost, RockGone;   // Lost: the alert goes. Gone: BREAK empties too (not while the game just isn't in front: you may be tapping the dash)
    bool rockHeld; void Gone(string why) { if (!rockHeld) return; rockHeld = false; log("mining scanner: the rock's details are gone (" + why + ")"); if (RockGone != null) RockGone(); }
    public int Rocks; RockReader rr; RockReader.Rock rock; Rectangle rockAt = Rectangle.Empty; int rockSame, rockMiss, rockTries, lastRock = Environment.TickCount - 100000;
    string rockWhy = ""; int rockWhyLines;
    // MINING > REFINERY (15 Dec): the refinery terminal's screen, while you stand at it. The page asks (on foot, at a refinery)
    public volatile bool RefWanted;
    public Action<RefineryReader.Look> RefFound;
    RefineryReader fr; bool refOpen; int lastRef = Environment.TickCount - 100000, refMiss, refLines;
    // WHAT IT IS: what the rock is made of and what's in the hold, from the lists under its numbers
    public Action<RockReader.Lists, int> ListsFound;   // and the rock's mass (0: no rock up, only the hold)
    readonly ListVotes lists = new ListVotes(); int lastList = Environment.TickCount - 100000, listLooks;
    readonly Dictionary<string, int> inst = new Dictionary<string, int>();   // its instability, as read each time: drawn over its label, so the commonest counts
    public int Looks, Fulls, Mids; public long Ms;  // for the log: reads, whole-screen searches, middle searches, time spent
    public volatile string Why = "starting";       // why it isn't reading, for the log
    // (22 Dec, reports #116 #133 #135) 5.0 draws the pin in the ship maker's own HUD colour: teal in an Anvil, yellow in a MISC,
    // violet in a Gatac. The page sends that maker's colour (MAKER_ACCENT, from the game files) as a hue; -1: not known, orange only
    public volatile int PinHue = -1;
    public volatile string AskedWhy = "";           // what the page said when it asked (or stopped asking): the seat and game mode
    // the log (14 Dec, report #45: on, no errors, never a number - and nothing said why): each time it starts or stops
    // looking and why, a line after 30 s of looking with nothing read, and the nearest miss (digits only, never other text)
    string saidWhy = "";
    int spellAt, spellFulls, spellMids, spellLooks, spellReads, spellMs; bool spellSaid30;
    public volatile string Miss = "";               // the nearest miss of the last read with no number
    string spellMiss = "";
    readonly Action<string> log;
    // Windows' own text reader, kept as a plain object (28 Dec): on a PC without it (Wine, a cut-down Windows) naming its type
    // here stopped the whole app opening ("Could not load type of field 'MiningScanner:eng'"). Now only AUTO-READ goes without.
    object eng;
    Thread th;
    Rectangle box = Rectangle.Empty;                // the number, where it was last read (screen pixels)
    int misses, candidate, candCount, idle, lastFull = Environment.TickCount - 100000, lastMid = Environment.TickCount - 100000;
    uint gamePid; int gamePidAt;
    //
    // the dash's own windows above the game are blanked before every read. Windows hidden from capture (the label
    // beside the number, the game overlay) aren't in the picture anyway, and a window behind the game isn't on screen.
    IntPtr gameWnd;
    Rectangle[] own = new Rectangle[0];
    int ownSaid = -1, ownLines;
    static readonly uint myPid = (uint)Process.GetCurrentProcess().Id;
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out WinRect r);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
    struct WinRect { public int L, T, R, B; }
    static readonly System.Text.RegularExpressions.Regex Num =
        new System.Text.RegularExpressions.Regex(@"(?<![\d.,])(\d{1,3})[.,] ?(\d{3})(?![\d.,])");

    public sealed class Hit { public int value; public Rectangle box; public int pin; public bool loose; }

    // the numbers rocks can have: each signature times the rocks in a cluster, from the page's own list ("3170x12,...").
    // Of 33 reports nearly all read nothing rather than something wrong, and nine threw away a real one whose comma was lost (9500, 3200).
    // So a listed number counts without its comma, still only beside the pin; and one that isn't listed (two ores side by side give those)
    // is shown only once it has been read the same at several sizes. The list never changes what was read.
    volatile HashSet<int> known; string knownFrom = "";
    public int KnownCount { get { var k = known; return k == null ? 0 : k.Count; } }
    public void SetKnown(string t)
    {
        if (t == null || t == knownFrom || t.Length > 2000) return; knownFrom = t; var k = new HashSet<int>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(t, @"(\d{3,5})x(\d{1,2})")) { int a = int.Parse(m.Groups[1].Value), n = int.Parse(m.Groups[2].Value); for (int i = 1; i <= n; i++) if (a * i >= 1000 && a * i < 1000000) k.Add(a * i); }
        known = k.Count > 20 ? k : null;
    }
    bool Listed(int v) { var k = known; return k == null || k.Contains(v); }
    internal bool IsSignature(int value) => known != null && Listed(value);
    static readonly System.Text.RegularExpressions.Regex Loose = new System.Text.RegularExpressions.Regex(@"(?<![\d.,])(\d{1,3})[., ]{0,2}(\d{3})(?!\d)");
    // the readings since the last number went: is this one sure? Listed: twice running, as ever (three times without its comma). Not listed:
    // five of the last seven, and nothing listed among them twice
    readonly List<int> heard = new List<int>();
    public bool Sure(Hit h, int running)
    {
        heard.Add(h.value); if (heard.Count > 7) heard.RemoveAt(0);
        if (known == null) return running >= 2;
        if (Listed(h.value)) { if (h.loose) return running >= 3; if (running >= 2) return true; int c = 0; for (int i = Math.Max(0, heard.Count - 4); i < heard.Count; i++) if (heard[i] == h.value) c++; return c >= 2 && heard.Exists(x => !Listed(x)); }
        int same = 0; foreach (int x in heard) { if (x == h.value) same++; else if (Listed(x) && heard.FindAll(y => y == x).Count >= 2) return false; }
        return same >= 5;
    }
    public void Forget() { heard.Clear(); }

    public MiningScanner(Action<string> log) { this.log = log; }

    public bool Ready()
    {
        if (eng != null) return true;
        try
        {
            eng = MakeEngine();
        }
        catch (Exception e) { log("mining scanner: Windows OCR isn't available (" + e.Message + ")"); }
        if (eng == null) log("mining scanner: Windows has no OCR language installed");
        return eng != null;
    }

    // by itself, so a PC without Windows' text reader fails here, inside Ready's try, and nowhere else
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static object MakeEngine()
    {
        Windows.Media.Ocr.OcrEngine e = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
        if (e == null)
            foreach (var l in Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages) { e = Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(l); if (e != null) break; }
        return e;
    }

    public void Start()
    {
        if (th != null) return;
        th = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "mining scanner" };
        th.Start();
    }

    private volatile bool stopped;
    public void Stop() { stopped = true; Enabled = false; }

    void Run()
    {
        if (!Ready()) { Why = "Windows OCR unavailable"; return; }
        while (!stopped)
        {
            try { Step(); }
            catch (Exception ex)
            {
                Why = "Read failed · retrying";
                log(ex.Message);
                Thread.Sleep(2000);
            }
        }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out WinRect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref Point point);

    public Action<PosReader.Spot> PositionFound;

    void ReadPosition(Rectangle scr)
    {
        own = OwnAbove(gameWnd,scr);
        using var bmp = Grab(PosReader.Area(scr));
        if (bmp == null) return;
        var readings = new List<List<PosReader.Zone>>();
        float scale = Math.Clamp(3375f/scr.Height,1.2f,3.4f);
        foreach (float factor in new[] { 1f, 1.3f, .8f })
        {
            if (!Enabled) return;
            var pixels = PosReader.Prepare(bmp,scale*factor,out int w,out int h);
            readings.Add(PosReader.Zones(Ocr(pixels,w,h)));
            if (readings.Count == 1 && readings[0].Count == 0) break;
            if (readings.Count >= 2 && PosReader.Settle(readings) is { } spot)
            {
                PositionFound(spot);
                break;
            }
        }
    }

    void Step()
    {
        Rectangle scr = Rectangle.Empty;
        bool front = Enabled && (Wanted || RefWanted) && GameScreen(out scr);
        if (PositionFound != null)
        {
            if (front) ReadPosition(scr);
            Thread.Sleep(850);
            return;
        }
        if (front && RefWanted) RefStep(scr);
        if (!front || !Wanted)
        {
            Why = !Enabled ? "off" : !front ? "waiting for Star Citizen in the foreground" : "watching for refinery terminal";
            Said(Why, Rectangle.Empty);
            if (!box.IsEmpty) { box = Rectangle.Empty; candCount = 0; heard.Clear(); if (Lost != null) Lost(); }
            NoRock(); if (!Enabled || !Wanted) Gone(Why);
            Thread.Sleep(400); return;
        }
        Why = "reading";
        Said(Why, scr);
        own = OwnAbove(gameWnd, scr);
        if (own.Length != ownSaid)
        {
            if ((own.Length > 0 || ownSaid > 0) && ownLines < 100)
            {
                ownLines++;
                log(own.Length > 0 ? "mining scanner: not reading the dash's own window" + (own.Length > 1 ? "s" : "") + " over the game (" + own.Length + ")" : "mining scanner: no dash window over the game now");
            }
            ownSaid = own.Length;
        }
        if (!spellSaid30 && Environment.TickCount - spellAt > 30000 && spellReads == 0)
        {
            spellSaid30 = true;
            log("mining scanner: 30 s looking, no number read yet (" + Spell() + ")");
        }
        int t0 = Environment.TickCount;
        Hit h = null;
        if (!box.IsEmpty) { h = Look(Around(box, scr), candCount > 0 && !Listed(candidate) ? new[] { 3f, 2.4f, 3.6f, 2.7f }[candCount % 4] : 3f); Looks++; spellLooks++; }   // not a listed number: at other sizes too
        // the middle first: the scan number sits just
        // above the crosshair on the rock you're aiming at (every scan seen so far: 50% across, 39% down), so that part - a
        // quarter of the screen, read in about a third of the time - every 0.6 s (0.9 s once nothing has been seen for a
        // while), and the whole screen, for a number off to one side, every 3 s (6 s). It was the whole screen every 1.5 s (4 s).
        float sc = Math.Max(1f, Math.Min(2.5f, 2880f / scr.Height));   // the digits ~25 px tall, whatever the screen
        if (h == null && Environment.TickCount - lastMid > (idle > 30 ? 900 : 600))
        {
            lastMid = Environment.TickCount; Mids++; spellMids++;
            ScreenTall = scr.Height; ScreenWide = scr.Width; Unread = null; h = Look(Middle(scr), sc); Wonder(h);
        }
        if (h == null && Environment.TickCount - lastFull > (idle > 30 ? 6000 : 3000))
        {
            lastFull = Environment.TickCount; Fulls++; spellFulls++;
            h = Look(scr, sc);
        }
        Ms += Environment.TickCount - t0; spellMs += Environment.TickCount - t0;
        RockStep(scr);
        if (h == null && Miss != "") spellMiss = Miss;
        if (h != null)
        {
            
            if (candCount >= 1 && h.value == candidate) spellReads++;
            box = h.box; misses = 0; idle = 0;
            if (h.value == candidate) candCount++; else { candidate = h.value; candCount = 1; }
            bool sure = Sure(h, candCount); if (sure && Found != null) Found(h.value, h.box);
            Thread.Sleep(sure ? 300 : 60);   // read once: the second read, to be sure, straight after (was 300 ms)
        }
        else
        {
            if (!box.IsEmpty && ++misses >= 4) { box = Rectangle.Empty; candCount = 0; heard.Clear(); if (Lost != null) Lost(); }
            if (box.IsEmpty) idle++;
            Thread.Sleep(200);
        }
    }

    // the SCAN RESULTS panel: searched for where it has always been (right of the middle), every fourth time on the whole
    // screen (another ship's could be anywhere), then followed. The same numbers twice running before anyone hears of them
    void RockStep(Rectangle scr)
    {
        int since = Environment.TickCount - lastRock;
        if (since < (rockAt.IsEmpty ? (idle > 30 ? 2500 : 1500) : 450)) return;
        lastRock = Environment.TickCount;
        if (rr == null) rr = new RockReader(Ocr);
        Rectangle a = !rockAt.IsEmpty ? Rectangle.Intersect(Rectangle.FromLTRB(rockAt.Left - rockAt.Width / 2, rockAt.Top - rockAt.Width / 2, rockAt.Right + rockAt.Width, rockAt.Top + rockAt.Width * 3 / 2), scr)
            : ++rockTries % 4 == 0 ? scr : new Rectangle(scr.Left + (int)(scr.Width * .45), scr.Top + (int)(scr.Height * .12), (int)(scr.Width * .55), (int)(scr.Height * .76));
        // following a rock already sure of: its lists too, out of the same picture. Every look until each number has been read
        // the same twice, then every 2.5 s (the hold fills up)
        bool want = rockSame >= 2 && Environment.TickCount - lastList > (lists.Done || listLooks > 12 ? 2500 : 0);
        Rectangle tall = want ? Rectangle.Intersect(Rectangle.FromLTRB(a.Left, a.Top, a.Right, rockAt.Top + rockAt.Width * 4), scr) : a;
        if (tall.Height < a.Height) tall = a;
        using (var bmp = Grab(tall))
        {
            if (bmp == null) { Took(null); return; }
            RockReader.Rock k;
            if (tall == a) k = rr.Read(bmp, a.Location, scr.Height);
            else using (var part = bmp.Clone(new Rectangle(a.Left - tall.Left, a.Top - tall.Top, a.Width, a.Height), bmp.PixelFormat)) k = rr.Read(part, a.Location, scr.Height);
            Rectangle hold = k == null && rockAt.IsEmpty ? rr.Cargo : Rectangle.Empty;
            if (k != null && k.Same(rock)) ModeStep(scr, k.head);
            Took(k);
            if (k != null && want && rockSame >= 2)
            {
                lastList = Environment.TickCount; listLooks++;
                var h = k.head; h.Offset(-tall.Left, -tall.Top);
                if (lists.Add(rr.V5 ? rr.ReadLists5(bmp, h, rock.mass) : rr.ReadLists(bmp, h, true, rock.mass), true) && ListsFound != null) ListsFound(lists.Best(true), rock.mass);
            }
            else if (!hold.IsEmpty && Environment.TickCount - lastList > 1400)   // not aiming at a rock: the hold is still on screen
            {
                lastList = Environment.TickCount;
                var L = rr.ReadLists(bmp, hold, false, 0);
                if (L.used != "" && lists.Add(L, false) && ListsFound != null) ListsFound(lists.Best(false), 0);
            }
        }
    }
    // Fracture Mode or Extraction Mode. The game writes it above the
    // crosshair, level with the panel's title and 3.7 of its widths to the left. Not read: what it last said, for 15 s
    bool extract; int modeAt = Environment.TickCount - 100000, modeLook = Environment.TickCount - 100000;
    void ModeStep(Rectangle scr, Rectangle head)
    {
        if (Environment.TickCount - modeLook < 800) return;
        modeLook = Environment.TickCount; int w = head.Width;
        var a = Rectangle.Intersect(new Rectangle(head.Left - (int)(w * 5.2f), head.Top - (int)(w * .4f), (int)(w * 3.1f), (int)(w * .9f)), scr);
        int m; using (var bmp = Grab(a)) m = bmp == null ? 0 : rr.Mode(bmp, w);
        if (m != 0) { if (extract != (m == 2)) log("mining scanner: " + (m == 2 ? "extraction mode, no break alerts" : "fracture mode")); extract = m == 2; modeAt = Environment.TickCount; }
        else if (Environment.TickCount - modeAt > 15000) extract = false;
    }
    // what one look at the panel gave (null: nothing, or not sure)
    void Took(RockReader.Rock k)
    {
        if (k == null)
        {
            if (rr != null && rr.Why.StartsWith("panel") && rr.Why != rockWhy && rockWhyLines < 60) { rockWhyLines++; rockWhy = rr.Why; log("mining scanner: " + rr.Why); }
            if ((!rockAt.IsEmpty || rockHeld) && ++rockMiss >= (rockAt.IsEmpty ? 3 : 5)) { NoRock(); Gone("not on screen"); }
            return;
        }
        rockAt = k.head; rockMiss = 0;
        if (!k.Same(rock)) { if (rock == null || rock.mass != k.mass) { lists.NewRock(); listLooks = 0; } rock = k; rockSame = 1; inst.Clear(); } else rockSame++;
        if (k.name.Length > rock.name.Length) rock.name = k.name;
        if (k.inst >= 0)
        {
            string i = k.inst.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture); int n; inst.TryGetValue(i, out n); inst[i] = n + 1;
            int best = 1; rock.inst = -1;
            foreach (var e in inst) if (e.Value > best) { best = e.Value; rock.inst = double.Parse(e.Key, System.Globalization.CultureInfo.InvariantCulture); }
        }
        else if (rockSame == 1) rock.inst = -1;
        rock.head = k.head;
        if (rockSame == 2) { Rocks++; rockWhy = ""; }
        if (rockSame >= 2) rockHeld = true;
        if (rockSame >= 2 && RockFound != null) RockFound(new RockReader.Rock { mass = rock.mass, res = rock.res, side = rock.side, inst = rock.inst, name = rock.name, head = rock.head, extract = extract });
    }
    void NoRock()
    {
        if (rockAt.IsEmpty) return;
        rockAt = Rectangle.Empty; rock = null; rockSame = rockMiss = 0; lists.NewRock(); listLooks = 0;
        if (RockLost != null) RockLost();
    }
    // The refinery terminal. Its title is all that's looked for (the top middle of the screen, every 1.5 s); with it up, the
    // orders on it, every 1.5 s until it's gone. The page wants two looks that agree before it adds one
    void RefStep(Rectangle scr)
    {
        if (Environment.TickCount - lastRef < 1500) return;
        lastRef = Environment.TickCount;
        if (fr == null) fr = new RefineryReader(Ocr);
        own = OwnAbove(gameWnd, scr); ownSaid = own.Length;
        if (!refOpen)
        {
            using (var top = Grab(RefineryReader.TitleArea(scr))) if (top == null || !fr.Open(top, scr.Height)) return;
            refOpen = true; refMiss = 0;
            if (refLines++ < 60) log("refinery terminal: open");
        }
        using (var bmp = Grab(scr))
        {
            var l = bmp == null ? null : fr.Read(bmp);
            if (l == null) { if (++refMiss >= 2) { refOpen = false; if (refLines++ < 60) log("refinery terminal: gone"); } return; }
            refMiss = 0;
            if (RefFound != null) RefFound(l);
        }
        lastRef = Environment.TickCount;
    }
    // a whole screen's picture -> the terminal on it, or null. Public for testing on screenshots
    public RefineryReader.Look ReadRefinery(Bitmap bmp) { if (fr == null) fr = new RefineryReader(Ocr); return fr.Read(bmp); }
    public bool RefineryOpen(Bitmap screen)
    {
        if (fr == null) fr = new RefineryReader(Ocr);
        using (var top = screen.Clone(RefineryReader.TitleArea(new Rectangle(0, 0, screen.Width, screen.Height)), screen.PixelFormat)) return fr.Open(top, screen.Height);
    }
    Windows.Media.Ocr.OcrResult Ocr(byte[] o8, int W, int H)
    {
        using (var sb = Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(
            Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(o8), Windows.Graphics.Imaging.BitmapPixelFormat.Gray8, W, H))
            return ((Windows.Media.Ocr.OcrEngine)eng).RecognizeAsync(sb).AsTask().GetAwaiter().GetResult();
    }
    // a picture of (part of) the SCAN RESULTS panel's screen -> the rock. Public for testing on screenshots
    public RockReader.Rock ReadRock(Bitmap bmp, Point origin, int screenH) { if (rr == null) rr = new RockReader(Ocr); return rr.Read(bmp, origin, screenH); }

    // a line in the log each time it starts or stops looking (switching on and off is logged by the app)
    void Said(string why, Rectangle scr)
    {
        if (why == saidWhy) return;
        string was = saidWhy; saidWhy = why;
        if (was == "reading")
            log("mining scanner: stopped looking - " + (why == "not scanning" && AskedWhy != "" ? AskedWhy : why) + " (" + Spell() + ")");
        if (why == "reading")
        {
            spellAt = Environment.TickCount; spellFulls = spellMids = spellLooks = spellReads = spellMs = 0; spellSaid30 = false; spellMiss = ""; Miss = "";
            log("mining scanner: looking at the game's screen, " + scr.Width + "x" + scr.Height + (AskedWhy != "" ? " (" + AskedWhy + ")" : ""));
        }
        else if (why == "not scanning" && was != "off" && was != "reading")
            log("mining scanner: not looking - " + (AskedWhy != "" ? AskedWhy : "the app says you're not scanning"));
    }

    string Spell()
    {
        int secs = (Environment.TickCount - spellAt) / 1000, n = spellFulls + spellMids + spellLooks;
        return secs + " s, " + spellFulls + " screen searches, " + spellMids + " middle searches, " + spellLooks + " follow-up reads, " + (n > 0 ? spellMs / n : 0) + " ms each"
            + (spellReads > 0 ? ", numbers read" : ", nothing read") + (spellReads == 0 && spellMiss != "" ? "; nearest miss: " + spellMiss : "");
    }

    // Restrict reads to the foreground game's client area, including in windowed mode.
    bool GameScreen(out Rectangle scr)
    {
        scr = Rectangle.Empty;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (GetWindowThreadProcessId(fg, out uint pid) == 0 || pid == 0) return false;
        if (pid != gamePid || Environment.TickCount - gamePidAt > 10000)
        {
            bool sc = false;
            try { using (var p = Process.GetProcessById((int)pid)) sc = string.Equals(p.ProcessName, "StarCitizen", StringComparison.OrdinalIgnoreCase); } catch { }
            if (!sc) { gamePid = 0; return false; }
            gamePid = pid; gamePidAt = Environment.TickCount;
        }
        gameWnd = fg;
        return ClientArea(fg, out scr);
    }

    internal static bool ClientArea(IntPtr fg, out Rectangle scr)
    {
        scr = Rectangle.Empty;
        var origin = new Point();
        if (!GetClientRect(fg, out var area) || !ClientToScreen(fg, ref origin) ||
            area.R < 320 || area.B < 200 || area.R > 16384 || area.B > 8640) return false;
        scr = new Rectangle(origin.X, origin.Y, area.R, area.B);
        return true;
    }

    // this app's windows above the game (top to bottom, stopping at the game) that a screen grab can see, on its screen
    static Rectangle[] OwnAbove(IntPtr game, Rectangle scr)
    {
        var list = new List<Rectangle>(); bool found = false;
        EnumWindows((h, l) =>
        {
            if (h == game) { found = true; return false; }
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid != myPid || !IsWindowVisible(h) || IsIconic(h)) return true;
            uint aff; if (GetWindowDisplayAffinity(h, out aff) && aff != 0) return true;
            WinRect r; if (!GetWindowRect(h, out r)) return true;
            var b = Rectangle.Intersect(Rectangle.FromLTRB(r.L, r.T, r.R, r.B), scr);
            if (b.Width > 0 && b.Height > 0) list.Add(b);
            return true;
        }, IntPtr.Zero);
        return found ? list.ToArray() : new Rectangle[0];
    }

    // the middle of the screen: 30-70% across, 15-75% down (around the crosshair, with room above it)
    static Rectangle Middle(Rectangle scr)
    {
        return new Rectangle(scr.Left + (int)(scr.Width * 0.3), scr.Top + (int)(scr.Height * 0.15), (int)(scr.Width * 0.4), (int)(scr.Height * 0.6));
    }

    static Rectangle Around(Rectangle b, Rectangle scr)
    {
        int h = Math.Max(10, b.Height);
        var r = Rectangle.FromLTRB(b.Left - 8 * h, b.Top - 5 * h, b.Right + 8 * h, b.Bottom + 5 * h);   // head bob and turning, between reads
        return Rectangle.Intersect(r, scr);
    }

    Hit Look(Rectangle a, float s) { using (var bmp = Grab(a)) return bmp == null ? null : Read(bmp, a.Location, s); }
    bool CanCapture(Rectangle area) =>
        Enabled && (Wanted || RefWanted) && GetForegroundWindow() == gameWnd &&
        ClientArea(gameWnd, out var current) && current.Contains(area);

    Bitmap Grab(Rectangle a)
    {
        if (a.Width < 8 || a.Height < 8 || !CanCapture(a)) return null;
        var bmp = new Bitmap(a.Width, a.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(a.Left, a.Top, 0, 0, a.Size, CopyPixelOperation.SourceCopy);
                foreach (var o in own)       // the dash's own windows over the game: blanked, never read
                {
                    var c = Rectangle.Intersect(o, a);
                    if (c.Width > 0 && c.Height > 0) g.FillRectangle(Brushes.Black, c.Left - a.Left, c.Top - a.Top, c.Width, c.Height);
                }
            }
            if (!CanCapture(a)) { bmp.Dispose(); return null; }
            return bmp;
        }
        catch { bmp.Dispose(); throw; }
    }

    // A picture of (part of) the screen -> the scan number in it, if there is one. Public for testing on screenshots.
    public Hit Read(Bitmap bmp, Point origin, float s)
    {
        int w = bmp.Width, h = bmp.Height;
        var lk = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var px = new byte[lk.Stride * h];
        Marshal.Copy(lk.Scan0, px, 0, px.Length);
        int stride = lk.Stride;
        bmp.UnlockBits(lk);
        // white text: the darkest of the three colours is high (orange and blue HUD drop out)
        var lo = new byte[w * h];
        for (int y = 0; y < h; y++) { int r = y * stride, o = y * w; for (int x = 0; x < w; x++, r += 4) { byte b0 = px[r], g0 = px[r + 1], r0 = px[r + 2]; lo[o + x] = b0 < g0 ? (b0 < r0 ? b0 : r0) : (g0 < r0 ? g0 : r0); } }
        // (22 Dec, report #116) some makers tint the number too (Anvil: pale teal), so its thin 1s dropped out (108,825 read as 9,826).
        // A pale pixel in the maker's colour is lifted a little (a quarter of its colour): enough for the digits, not the pill behind them
        // (also teal) or the pin, a deeper colour
        int ph = PinHue;
        if (Cool(ph))                              // not warm makers (Argo, Drake): their pale orange edges would read as text
            for (int y = 0; y < h; y++) { int r = y * stride, o = y * w; for (int x = 0; x < w; x++, r += 4) { int B = px[r], G = px[r + 1], R = px[r + 2], mx = Math.Max(R, Math.Max(G, B)), mn = Math.Min(R, Math.Min(G, B)); if (mx - mn < mx / 2 && Maker(R, G, B, ph)) lo[o + x] = (byte)(mn + (mx - mn) / 4); } }
        // scaled up (smooth), then black text on white. Never past what Windows' OCR takes: a 32:9 screen (7680x2160, 5120x1440) came to
        // 10,240 across, over its 10,000, so every look at the whole screen failed (reports #166, #189, #194)
        float fit = Windows.Media.Ocr.OcrEngine.MaxImageDimension / (Math.Max(w, h) * s); if (fit < 1) s *= fit;
        int W = Math.Max(1, (int)(w * s)), H = Math.Max(1, (int)(h * s));
        var o8 = new byte[W * H];
        for (int Y = 0; Y < H; Y++)
        {
            float fy = (Y + 0.5f) / s - 0.5f; int y0 = (int)Math.Floor(fy); float wy = fy - y0;
            int ya = Math.Max(0, Math.Min(h - 1, y0)), yb = Math.Max(0, Math.Min(h - 1, y0 + 1));
            int ra = ya * w, rb = yb * w, ro = Y * W;
            for (int X = 0; X < W; X++)
            {
                float fx = (X + 0.5f) / s - 0.5f; int x0 = (int)Math.Floor(fx); float wx = fx - x0;
                int xa = Math.Max(0, Math.Min(w - 1, x0)), xb = Math.Max(0, Math.Min(w - 1, x0 + 1));
                float v = (lo[ra + xa] * (1 - wx) + lo[ra + xb] * wx) * (1 - wy) + (lo[rb + xa] * (1 - wx) + lo[rb + xb] * wx) * wy;
                o8[ro + X] = v > 125 ? (byte)0 : (byte)255;
            }
        }
        Windows.Media.Ocr.OcrResult res = Ocr(o8, W, H);
        Hit best = null; byte[] upLo = null, up3 = null; List<int[]> pins = null; Action shapes = () => { if (pins == null) { up3 = Stands(px, stride, lo, w, h, s, out upLo); pins = Pins(up3, w, h, s, px, stride, lessons, TaughtTall(s)); } };   // only when the plain way isn't enough
        string miss = "", digits = ""; int digitsScore = 0;
        foreach (var line in res.Lines)
        {
            // the line's words, and where each starts in its text
            var words = new List<Windows.Media.Ocr.OcrWord>(line.Words);
            var at = new List<int>(); var sbT = new System.Text.StringBuilder();
            foreach (var wd in words) { if (sbT.Length > 0) sbT.Append(' '); at.Add(sbT.Length); sbT.Append(wd.Text); }
            string text = sbT.ToString();
            foreach (var wd in words)                // digits that aren't a scan number: only the digits and their separators
            {
                var d = new System.Text.StringBuilder(); int nd = 0;
                foreach (char ch in wd.Text) { if (ch >= '0' && ch <= '9') { d.Append(ch); nd++; } else if (ch == ',' || ch == '.') d.Append(ch); }
                int score = nd + (d.Length > nd ? 2 : 0);   // the most number-like: more digits, a separator
                if (nd >= 3 && d.Length <= 12 && score > digitsScore) { digits = d.ToString(); digitsScore = score; }
            }
            var ms = new List<System.Text.RegularExpressions.Match>(); foreach (System.Text.RegularExpressions.Match m in Num.Matches(text)) ms.Add(m); int whole = ms.Count;
            if (known != null) foreach (System.Text.RegularExpressions.Match m in Loose.Matches(text)) { int v = int.Parse(m.Groups[1].Value + m.Groups[2].Value); if (v >= 1000 && Listed(v) && !ms.Exists(x => x.Index < m.Index + m.Length && m.Index < x.Index + x.Length)) ms.Add(m); }
            for (int mi = 0; mi < ms.Count; mi++)
            {
                var m = ms[mi];
                int v = int.Parse(m.Groups[1].Value + m.Groups[2].Value);
                if (v < 1000) continue;
                float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
                for (int i = 0; i < words.Count; i++)
                {
                    int ws = at[i], we = ws + words[i].Text.Length;
                    if (we <= m.Index || ws >= m.Index + m.Length) continue;
                    var br = words[i].BoundingRect;
                    l = Math.Min(l, (float)br.X); t = Math.Min(t, (float)br.Y); r = Math.Max(r, (float)(br.X + br.Width)); b = Math.Max(b, (float)(br.Y + br.Height));
                }
                if (l == float.MaxValue) continue;
                var local = Rectangle.FromLTRB((int)(l / s), (int)(t / s), (int)Math.Ceiling(r / s), (int)Math.Ceiling(b / s));
                int pin = Pin(px, stride, w, h, local, PinHue);
                if (pin >= 6 && Before(lo, w, h, local)) { miss = m.Value + " with more just left of it"; continue; }
                if (pin < 6 && miss == "") miss = m.Value + " with no pin beside it (" + pin + " pin px; looking for orange" + (PinHue >= 0 ? " or hue " + PinHue : "") + "; most colourful there " + Orangest(px, stride, w, h, local) + ")";
                if (pin < 6 || (best != null && best.pin >= pin)) continue;
                if (mi >= whole) shapes();
                if (mi >= whole && !pins.Exists(p => p[2] < local.Left + local.Height / 3 && local.Left - p[2] < local.Height * 1.3f && p[1] < local.Bottom && p[1] + p[3] > local.Top && p[3] < local.Height * 2.6f)) continue;   // without its comma: only beside a pin of the right shape (a rock's own label said RS 3600)
                best = new Hit { value = v, pin = pin, loose = mi >= whole, box = new Rectangle(local.X + origin.X, local.Y + origin.Y, local.Width, local.Height) };
            }
        }
        // read by the OCR: the shapes have the last word if they fit a narrow face well (16,364 read as 6,364)
        { var p = ByPin(px, stride, w, h, origin, lo, s, best == null); if (best == null || (p != null && NarrowFit > .78f && Math.Abs(p.box.Y - best.box.Y) < 2 * p.box.Height)) best = p ?? best; }
        if (best == null) { shapes(); best = Beside(pins, upLo, up3, w, h, origin); if (best == null && (Unread = Boxed(px, stride, w, h)) != null) Keep(bmp, px, stride, origin); }
        Miss = best != null ? "" : miss != "" ? miss : digits != "" ? "digits " + digits + " (not a scan number)" : "";
        return best;
    }

    // (26 Dec, the testers' own pictures) the pin is a drop on a wide foot in every ship, whatever its colour, and a sky, a planet or a rock of the same
    // colour hid it. So: what stands out from its own surroundings, that shape, and then only the patch beside it, enlarged.
    // How much brighter each pixel is than those around it, in the colour where it shows most (and in the darkest one, for white digits)
    static byte[] Stands(byte[] px, int stride, byte[] lo, int w, int h, float s, out byte[] upLo)
    {
        int rad = Math.Max(5, (int)(24f / s)); var best = new byte[w * h]; upLo = new byte[w * h]; var col = new int[4][];
        for (int c = 0; c < 4; c++) col[c] = new int[w]; var run = new int[4];
        for (int y = -rad; y < h; y++)
        {
            int add = y + rad, sub = y - rad - 1;
            if (add < h) for (int x = 0, i = add * stride; x < w; x++, i += 4) { col[0][x] += px[i]; col[1][x] += px[i + 1]; col[2][x] += px[i + 2]; col[3][x] += lo[add * w + x]; }
            if (sub >= 0) for (int x = 0, i = sub * stride; x < w; x++, i += 4) { col[0][x] -= px[i]; col[1][x] -= px[i + 1]; col[2][x] -= px[i + 2]; col[3][x] -= lo[sub * w + x]; }
            if (y < 0) continue; int rows = Math.Min(h - 1, y + rad) - Math.Max(0, y - rad) + 1;
            for (int c = 0; c < 4; c++) { run[c] = 0; for (int x = 0; x < rad && x < w; x++) run[c] += col[c][x]; }
            for (int x = 0, i = y * stride, k = y * w; x < w; x++, i += 4, k++)
            {
                int a = x + rad, b = x - rad - 1; for (int c = 0; c < 4; c++) { if (a < w) run[c] += col[c][a]; if (b >= 0) run[c] -= col[c][b]; }
                int n = rows * (Math.Min(w - 1, a) - Math.Max(0, x - rad) + 1);
                int d = Math.Max(px[i] - run[0] / n, Math.Max(px[i + 1] - run[1] / n, px[i + 2] - run[2] / n)), e = lo[k] - run[3] / n;
                best[k] = (byte)(d < 0 ? 0 : d); upLo[k] = (byte)(e < 0 ? 0 : e);
            }
        }
        return best;
    }
    // the shapes like the pin: left, top, right, height
    static List<int[]> Pins(byte[] up, int w, int h, float s, byte[] px, int stride, List<Lesson> taught, float tall)
    {
        var found = new List<int[]>(); float want = 37.4f / s; int most = (int)(want * 2.2f);
        var ways = new List<int> { 24, 48, 49, 72 }; for (int i = 0; i < taught.Count && ways.Count < 7; i++) if (!taught.Exists(q => taught.IndexOf(q) < i && q.Like(taught[i]))) ways.Add(-1 - i);   // and in a colour the player has shown it
        foreach (int way in ways)
        {
            int cut = way & ~1, down = way == 49 ? 2 : 0;                     // the drop and its foot sit a little further apart in some
            var on = new bool[up.Length]; for (int i = 0; i < up.Length; i++) on[i] = way < 0 ? taught[-1 - way].Colour(px, i / w * stride + i % w * 4) : up[i] > cut; var stack = new Stack<int>(); var part = new List<int>(); int near = s < 1.6f ? 2 : 1;
            for (int i0 = 0; i0 < on.Length; i0++)
            {
                if (!on[i0]) continue; int l = w, r = 0, t = h, b = 0; part.Clear(); stack.Push(i0); on[i0] = false;
                while (stack.Count > 0)
                {
                    int q = stack.Pop(), x = q % w, y = q / w; if (part.Count < 6000) part.Add(q); l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y);
                    for (int dy = -near - 1 - down; dy <= near + 1 + down; dy++) for (int dx = -near - down / 2; dx <= near + down / 2; dx++) { int xx = x + dx, yy = y + dy; if (xx >= 0 && xx < w && yy >= 0 && yy < h && on[yy * w + xx]) { on[yy * w + xx] = false; stack.Push(yy * w + xx); } }
                }
                int pw = r - l + 1, ph = b - t + 1, n = part.Count; if (ph < 9 || ph < want * .55f || ph > most || pw < ph * .55f || pw > ph * 1.3f || n < pw * ph * .2f || n > pw * ph * .85f) continue;
                // the foot is wide, the drop's point just above it narrow, its head wider again: and the same left and right
                var wide = new int[ph]; int left = 0; var lo1 = new int[ph]; var hi1 = new int[ph]; for (int k = 0; k < ph; k++) { lo1[k] = w; hi1[k] = -1; }
                foreach (int q in part) { int x = q % w, k = q / w - t; lo1[k] = Math.Min(lo1[k], x); hi1[k] = Math.Max(hi1[k], x); if (2 * x < l + r) left++; }
                for (int k = 0; k < ph; k++) wide[k] = hi1[k] < 0 ? 0 : hi1[k] - lo1[k] + 1;
                int foot = 0, head = 0, waist = w, wm = 0; for (int k = 0; k < ph; k++) { if (k >= ph * .7f) foot = Math.Max(foot, wide[k]); else if (k < ph * .5f) head = Math.Max(head, wide[k]); if (k >= ph * .5f && k < ph * .85f && wide[k] < waist) { waist = wide[k]; wm = hi1[k] < 0 ? l + r : lo1[k] + hi1[k]; } }
                if (foot < pw * .8f || head < pw * .4f || head > foot * 1.05f || waist > head * .75f || waist > pw * .5f || Math.Abs(wm - l - r) > pw * .4f || Math.Abs(left - n / 2) > n * .2f) continue;
                if (!found.Exists(p => Math.Abs(p[0] - l) < 4 && Math.Abs(p[1] - t) < 4)) found.Add(new[] { l, t, r, ph });
            }
        }
        if (tall > 0) want = tall;
        found.Sort((p, q) => Math.Abs(Math.Log(p[3] / want)).CompareTo(Math.Abs(Math.Log(q[3] / want)))); return found;
    }
    Hit Beside(List<int[]> pins, byte[] upLo, byte[] up3, int w, int h, Point origin)
    {
        int tried = 0, kind = -1; Unread = null; seen.Clear();
        foreach (var p in pins)
        {
            int l = p[0], t = p[1], r = p[2], ph = p[3], x0 = r + 2, x1 = Math.Min(w, r + (int)(ph * 4.6f)), y0 = Math.Max(0, t - ph / 10), y1 = Math.Min(h, t + ph + ph / 10), cw = x1 - x0, ch = y1 - y0; if (cw < ph || ch < 8) continue;
            kind = -1;
            foreach (var up in new[] { upLo, up3 })
            {
                kind++;
                int top = 0, ink = 0, edge = 0, il = w, ir = 0, it = h, ib = 0; for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) top = Math.Max(top, up[y * w + x]); if (top < 30) continue;
                for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) if (up[y * w + x] > top / 2) { ink++; il = Math.Min(il, x); ir = Math.Max(ir, x); it = Math.Min(it, y); ib = Math.Max(ib, y); if (y < t + ph * .1f || y >= y1 - ch * .06f) edge++; }
                if (ink < ph || ink > cw * ch * .5f || edge > ink * .12f || ir - il < ph * .9f || il - r > ph * 1.2f || ib - it < ph * .35f || ib - it > ph * .95f) continue;           // digits, with the pill clear above and below
                if (tried++ > 7) return null;
                int v = Taught(up, w, h, r, t, ph, top, kind); if (v == 0) v = Enlarged(up, w, x0, t, r, t + ph - 1, ph, top, true);
                if (v == 0 && ir - il > ph * 1.25f && ir - il < ph * 3.9f && il - r < ph * .9f && ib - it > ph * .4f && ib - it < ph * .85f) seen.Add(new Tag { l = l, t = t, r = r, ph = ph, kind = kind, top = top, up = up, w = w, h = h, X = ir });
                if (v > 0) return new Hit { value = v, pin = ph, loose = true, box = new Rectangle(x0 + origin.X, t + ph / 4 + origin.Y, (int)(ph * 1.6f), ph / 2) };
            }
        }
        return null;
    }

    // ---- WHAT NUMBER DO YOU SEE? A tag that's plainly there but can't be read, several looks running: the page
    // shows a picture of it and asks, once. The answer teaches this PC the shapes of those digits, where they sit beside the pin, how big
    // the pin is and its colour. Kept in data\scanner-learned.txt, never sent. A digit nobody has shown it is never guessed.
    public sealed class Tag { public int l, t, r, ph, kind, top, w, h, X, Y, R, G, B; public byte[] up; public byte[] Jpg; public int tall; public int Guess; }
    public sealed class Piece { public int d, wide; public float[] a; }                   // d: 0-9, 10 the comma
    public sealed class Lesson
    {
        public int value, kind, tall, ph, R, G, B; public float off, dig; public List<Piece> pieces = new List<Piece>();
        public bool Like(Lesson o) { return Math.Abs(R - o.R) < 24 && Math.Abs(G - o.G) < 24 && Math.Abs(B - o.B) < 24; }
        public bool Colour(byte[] px, int i) { return Math.Abs(px[i] - B) < 42 && Math.Abs(px[i + 1] - G) < 42 && Math.Abs(px[i + 2] - R) < 42; }
        public string Line()
        {
            var c = System.Globalization.CultureInfo.InvariantCulture; var sb = new System.Text.StringBuilder();
            sb.Append(string.Join("|", new[] { "1", value.ToString(c), kind.ToString(c), tall.ToString(c), ph.ToString(c), R.ToString(c), G.ToString(c), B.ToString(c), off.ToString("0.###", c), dig.ToString("0.###", c) }));
            foreach (var p in pieces) sb.Append("|" + p.d + ":" + p.wide + ":" + Convert.ToBase64String(Array.ConvertAll(p.a, v => (byte)Math.Max(0, Math.Min(255, v * 255))))); return sb.ToString();
        }
        public static Lesson From(string t)
        {
            try
            {
                var c = System.Globalization.CultureInfo.InvariantCulture; var q = t.Split('|'); if (q.Length < 15 || q[0] != "1") return null;
                var k = new Lesson { value = int.Parse(q[1], c), kind = int.Parse(q[2], c), tall = int.Parse(q[3], c), ph = int.Parse(q[4], c), R = int.Parse(q[5], c), G = int.Parse(q[6], c), B = int.Parse(q[7], c), off = float.Parse(q[8], c), dig = float.Parse(q[9], c) };
                for (int i = 10; i < q.Length; i++) { var e = q[i].Split(':'); var p = new Piece { d = int.Parse(e[0], c), wide = int.Parse(e[1], c), a = Array.ConvertAll(Convert.FromBase64String(e[2]), b => b / 255f) }; if (p.d < 0 || p.d > 10 || p.wide < 1 || p.wide > 60 || p.a.Length != p.wide * LH) return null; k.pieces.Add(p); }
                return k;
            }
            catch { return null; }
        }
    }
    // ---- THE SCANNER'S GUESS. For a tag it can't read: the best fit among the numbers a rock can have, by a small net trained on the
    // pictures people shared (tools: MAP/work/scanharness). Right about three times in four on pictures it never saw, and too often sure when wrong
    // to be shown as a reading: it only pre-fills WHAT NUMBER DO YOU SEE?, for the player to check against the picture. 0: no guess.
    const float GuessScale = 2.927476406097412f; const int GuessH = 48, GuessN = 12, GuessW = 12; public static float GuessClear = .1f; public float GuessBy;
    const string GuessModel = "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";
    static float[] gW1, gB1, gW2, gB2;
    static void GuessLoad()
    {
        var b = Convert.FromBase64String(GuessModel); int D = GuessW * LH, i = 0; Func<int, float[]> take = n => { var a = new float[n]; for (int k = 0; k < n; k++, i += 2) a[k] = (short)(b[i] | b[i + 1] << 8) * GuessScale / 32767f; return a; };
        var w1 = take(D * GuessH); var b1 = take(GuessH); var w2 = take(GuessH * GuessN); var b2 = take(GuessN); gB1 = b1; gW2 = w2; gB2 = b2; gW1 = w1;
    }
    public int Guess(Tag u)
    {
        GuessBy = 0; var kn = known; if (u == null || u.up == null || kn == null) return 0;
        try
        {
            if (gW1 == null) GuessLoad();
            float ph = u.ph; int w = u.w, h = u.h, x1 = Math.Min(w, u.r + (int)(ph * 4.6f)), y0 = Math.Max(0, u.t), y1 = Math.Min(h, u.t + u.ph + 1); var row = new int[h]; int most = 0;
            for (int y = y0; y < y1; y++) { for (int x = u.r + 2; x < x1; x++) if (u.up[y * w + x] > u.top * .45f) row[y]++; most = Math.Max(most, row[y]); }
            int dt = -1, db = -1; for (int y = y0; y < y1; y++) if (row[y] >= most * .3f) { if (dt < 0) dt = y; db = y; } if (dt < 0) return 0;
            float off = (dt - u.t) / ph, dig = (db - dt + 1) / ph; if (dig < .35f || dig > .85f) return 0;
            int W, L, R; var a = Strip(u.up, w, h, u.r, u.t, ph, off, dig, u.top, out W); if (a == null || !Inked(a, W, out L, out R)) return 0; int span = R - L + 1, D = GuessW * LH; if (span > 140) return 0;
            // every window of the strip, as wide as a comma to as wide as a digit: how like each digit (0-9), the comma (10) or neither (11)
            var lp = new float[span, 20][]; var f = new float[D]; var hid = new float[GuessH]; var z = new float[GuessN];
            for (int x = 0; x < span; x++) for (int ww = 2; ww <= 19 && x + ww <= span; ww++)
            {
                float sum = 0;
                for (int i = 0; i < GuessW; i++)
                {
                    float fx = (i + .5f) * ww / GuessW - .5f; int xa = Math.Max(0, Math.Min(ww - 1, (int)Math.Floor(fx))), xb = Math.Min(ww - 1, xa + 1); float t = Math.Max(0, Math.Min(1, fx - xa));
                    for (int y = 0; y < LH; y++) { float v = a[y * W + L + x + xa] * (1 - t) + a[y * W + L + x + xb] * t; f[y * GuessW + i] = v; sum += v; }
                }
                float mean = sum / D, nn = 0; for (int i = 0; i < D; i++) { f[i] -= mean; nn += f[i] * f[i]; } nn = (float)Math.Sqrt(nn); float k = nn > 1e-6f ? 8f / nn : 0;
                for (int j = 0; j < GuessH; j++) hid[j] = gB1[j];
                for (int i = 0; i < D; i++) { float v = f[i] * k; if (v == 0) continue; int o = i * GuessH; for (int j = 0; j < GuessH; j++) hid[j] += v * gW1[o + j]; }
                for (int c = 0; c < GuessN; c++) z[c] = gB2[c];
                for (int j = 0; j < GuessH; j++) { float v = hid[j]; if (v <= 0) continue; int o = j * GuessN; for (int c = 0; c < GuessN; c++) z[c] += v * gW2[o + c]; }
                float mx = z[0]; for (int c = 1; c < GuessN; c++) mx = Math.Max(mx, z[c]); double se = 0; for (int c = 0; c < GuessN; c++) se += Math.Exp(z[c] - mx); float ls = mx + (float)Math.Log(se);
                var p = new float[GuessN]; for (int c = 0; c < GuessN; c++) p[c] = z[c] - ls; lp[x, ww] = p;
            }
            float one = -1e9f, two = -1e9f; int pick = 0; var sc = new float[span + 1]; var s2 = new float[span + 1];
            foreach (int v in kn)
            {
                string txt = v.ToString(); if (txt.Length < 4 || txt.Length > 6) continue; int len = txt.Length + 1;
                for (int x = 0; x <= span; x++) sc[x] = -1e9f; sc[0] = 0;
                for (int i = 0, q = 0; i < len; i++)
                {
                    int d = i == len - 4 ? 10 : txt[q++] - '0', lo = d == 10 ? 2 : d == 1 ? 3 : 6, hi = d == 10 ? 8 : 19; for (int x = 0; x <= span; x++) s2[x] = -1e9f;
                    for (int x = 0; x < span; x++) { if (sc[x] < -1e8f) continue; for (int ww = lo; ww <= hi && x + ww <= span; ww++) { float s = sc[x] + lp[x, ww][d]; if (s > s2[x + ww]) s2[x + ww] = s; } }
                    var sw = sc; sc = s2; s2 = sw;
                }
                float per = sc[span] / len; if (per > one) { two = one; one = per; pick = v; } else if (per > two) two = per;
            }
            GuessBy = one - two; return pick > 0 && one > -1e8f && GuessBy >= GuessClear ? pick : 0;
        }
        catch { return 0; }
    }
    const int LH = 24, LD = 18;                      // a strip of digits: 18 cells tall, three spare above and below
    volatile List<Lesson> lessons = new List<Lesson>(); public string LessonFile = ""; public int ScreenTall, ScreenWide;
    public Tag Unread; public Action<Tag> Ask; public volatile bool Asks = true;
    public int LessonCount { get { return lessons.Count; } }
    public string DigitsKnown { get { string t = ""; var k = lessons; for (int d = 0; d < 10; d++) if (k.Exists(x => x.pieces.Exists(p => p.d == d))) t += d; return t; } }
    public void LoadLessons(string file)
    {
        LessonFile = file; var k = new List<Lesson>();
        try { if (System.IO.File.Exists(file)) foreach (var t in System.IO.File.ReadAllLines(file)) { if (t == "ask off") Asks = false; var q = Lesson.From(t); if (q != null && k.Count < 30) k.Add(q); } } catch (Exception e) { log("mining scanner: what it learned could not be read (" + e.Message + ")"); }
        lessons = k; if (k.Count > 0) log("mining scanner: learned from " + k.Count + " answers on this PC, digits " + DigitsKnown);
    }
    void SaveLessons()
    {
        if (LessonFile == "") return;
        try { var t = new List<string>(); if (!Asks) t.Add("ask off"); foreach (var k in lessons) t.Add(k.Line()); System.IO.File.WriteAllLines(LessonFile + ".new", t.ToArray()); System.IO.File.Move(LessonFile + ".new", LessonFile, true); }
        catch (Exception e) { log("mining scanner: what it learned could not be saved (" + e.Message + ")"); }
    }
    public void SetAsks(bool on) { Asks = on; SaveLessons(); }
    public void ForgetLessons() { lessons = new List<Lesson>(); SaveLessons(); }
    float TaughtTall(float s) { var k = lessons; if (ScreenTall <= 0) return 0; float t = 0; int n = 0; foreach (var q in k) if (q.tall == ScreenTall) { t += q.ph; n++; } return n > 0 ? t / n : 0; }

    // the first of them drawn on the game's tinted box: between the digits it's plainly another shade than just above and just below (words on the HUD have none)
    readonly List<Tag> seen = new List<Tag>();
    Tag Boxed(byte[] px, int stride, int w, int h)
    {
        foreach (var u in seen)
        {
            int ph = u.ph, a0 = u.t - (int)(ph * .8f), a1 = u.t - (int)(ph * .35f), b0 = u.t + (int)(ph * 1.35f), b1 = u.t + (int)(ph * 1.8f); if (a0 < 0 || b1 >= h) continue;
            var sum = new float[3, 3]; var n = new int[3]; var sq = new float[3];
            for (int y = a0; y <= b1; y++)
            {
                int z = y <= a1 ? 0 : y >= b0 ? 2 : y >= u.t + ph / 6 && y < u.t + ph - ph / 6 ? 1 : -1; if (z < 0) continue;
                for (int x = u.l; x <= u.X; x++) { if (u.up[y * w + x] > (z == 1 ? Math.Max(8, u.top / 5) : 60)) continue; int i = y * stride + x * 4; n[z]++; for (int c = 0; c < 3; c++) { sum[z, c] += px[i + c]; if (c == 1) sq[z] += px[i + 1] * px[i + 1]; } }
            }
            if (n[0] < ph || n[1] < ph || n[2] < ph) continue; bool box = false;
            for (int c = 0; c < 3 && !box; c++) { float d = sum[1, c] / n[1] - sum[0, c] / n[0], e = sum[1, c] / n[1] - sum[2, c] / n[2]; box = d * e > 0 && Math.Min(Math.Abs(d), Math.Abs(e)) > 6; }
            if (!box || !Pinny(px, stride, w, u)) continue;
            float g = sum[1, 1] / n[1]; if ( Math.Sqrt(Math.Max(0, sq[1] / n[1] - g * g)) < 22) return u;
        }
        return null;
    }
    // a pin and not a letter: a stronger colour than the digits beside it, or a hole in its drop
    static bool Pinny(byte[] px, int stride, int w, Tag u)
    {
        var sat = new float[2]; var n = new int[2]; int pt = 0;
        for (int y = u.t; y < u.t + u.ph; y++) for (int x = u.l; x <= u.r; x++) pt = Math.Max(pt, u.up[y * w + x]);
        for (int y = u.t; y < u.t + u.ph; y++) for (int x = u.l; x <= u.X; x++)
        {
            int z = x <= u.r ? 0 : 1; if (u.up[y * w + x] < (z == 0 ? pt : u.top) * .7f) continue; int i = y * stride + x * 4;
            sat[z] += Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])) - Math.Min(px[i], Math.Min(px[i + 1], px[i + 2])); n[z]++;
        }
        if (n[0] < 6 || n[1] < 6) return false; if (sat[0] / n[0] - sat[1] / n[1] > 22) return true; if (u.ph < 13) return false;
        int cx = (u.l + u.r) / 2, cy = u.t + (int)(u.ph * .3f), half = (u.r - u.l + 1) / 2, a = 0, b = 0, c = u.up[cy * w + cx], f = 0;
        for (int d = 1; d <= half; d++) { a = Math.Max(a, u.up[cy * w + cx - d]); b = Math.Max(b, u.up[cy * w + Math.Min(w - 1, cx + d)]); }
        for (int y = u.t + (int)(u.ph * .78f); y < u.t + u.ph; y++) { int k = 0; for (int x = u.l; x <= u.r; x++) if (u.up[y * w + x] > pt * .5f) k++; f = Math.Max(f, k); }
        return Math.Min(a, b) > pt * .6f && c < Math.Min(a, b) * .55f && f >= (u.r - u.l + 1) * .85f;
    }
    // the unread tag: a picture of it for the page, its pin's colour, and its own small piece of what stands out
    void Keep(Bitmap bmp, byte[] px, int stride, Point origin)
    {
        var u = Unread; int rs = 0, gs = 0, bs = 0, n = 0, pt = 0;
        for (int y = u.t; y < u.t + u.ph; y++) for (int x = u.l; x <= u.r; x++) pt = Math.Max(pt, u.up[y * u.w + x]);
        for (int y = u.t; y < u.t + u.ph; y++) for (int x = u.l; x <= u.r; x++) if (u.up[y * u.w + x] > pt * .7f) { int i = y * stride + x * 4; bs += px[i]; gs += px[i + 1]; rs += px[i + 2]; n++; }
        if (n > 0) { u.R = rs / n; u.G = gs / n; u.B = bs / n; }
        int ph = u.ph, x0 = Math.Max(0, u.l - ph), x1 = Math.Min(u.w, u.r + ph * 5), y0 = Math.Max(0, u.t - ph), y1 = Math.Min(u.h, u.t + 2 * ph), cw = x1 - x0, ch = y1 - y0;
        using (var big = new Bitmap(560, Math.Max(40, 560 * ch / cw), System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(big)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality; g.DrawImage(bmp, new Rectangle(0, 0, big.Width, big.Height), x0, y0, cw, ch, GraphicsUnit.Pixel); }
            using (var ms = new MemoryStream()) { big.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg); u.Jpg = ms.ToArray(); }
        }
        var up = new byte[cw * ch]; for (int y = 0; y < ch; y++) Array.Copy(u.up, (y0 + y) * u.w + x0, up, y * cw, cw);
        u.X = u.r + origin.X; u.Y = u.t + origin.Y; u.up = up; u.l -= x0; u.r -= x0; u.t -= y0; u.w = cw; u.h = ch; u.tall = ScreenTall;
    }
    // several looks running at the same unread tag, and nothing else read: ask. Not again until it's answered, and not for a while after a skip
    int unread, unreadAt, quietTill = Environment.TickCount, readAt = Environment.TickCount - 60000; Point unreadWas; volatile Tag asked; int askedAt;
    void Wonder(Hit h)
    {
        int now = Environment.TickCount; if (h != null) { readAt = now; unread = 0; return; }
        var u = Unread; if (!Asks || Ask == null || u == null || u.Jpg == null) { if (u == null && now - unreadAt > 6000) unread = 0; return; }
        if (unread == 0 || Math.Abs(u.X - unreadWas.X) + Math.Abs(u.Y - unreadWas.Y) > u.ph * 6 || now - unreadAt > 6000) unread = 0;
        unread++; unreadAt = now; unreadWas = new Point(u.X, u.Y);
        if (unread < 4 || now - quietTill < 0 || now - readAt < 5000 || (asked != null && now - askedAt < 90000)) return;
        asked = u; askedAt = now; unread = 0; log("mining scanner: a tag it can't read (pin " + u.ph + " px, " + u.R + "," + u.G + "," + u.B + "): asking what it says"); u.Guess = Guess(u); Ask(u);
    }
    public void Skip() { asked = null; quietTill = Environment.TickCount + 600000; }
    // the player's answer. True: it can now read that same picture by itself
    public bool Teach(int value, bool sure = false)
    {
        var u = asked; asked = null; quietTill = Environment.TickCount + 4000; if (u == null || (!sure && (known == null || !Listed(value)))) return false;   // a number no rock has: only if they said they're sure (a slip on the keypad would teach it wrong)
        var k = Learn(u, value); if (k == null) return false;
        if (!Agrees(k, lessons))                       // one of the two was a slip, and there's no telling which: neither counts, and it asks again
        {
            var keep = lessons.FindAll(q => Agrees(k, new List<Lesson> { q })); if (keep.Count < lessons.Count) { log("mining scanner: " + (lessons.Count - keep.Count) + " earlier answers don't fit this one, dropped"); lessons = keep; SaveLessons(); } return false;
        }
        var was = lessons; var all = new List<Lesson>(was); all.Add(k); if (all.Count > 30) all.RemoveAt(0); lessons = all;
        Taught(u.up, u.w, u.h, u.r, u.t, u.ph, u.top, u.kind); if (!TaughtSaid.StartsWith(value + " fit ")) {   // (two of its digits may look much alike there: then it's kept, and never used to tell them apart)
            lessons = was; return false; }
        SaveLessons(); return true;
    }
    // what's right of the pin, from its own size: the same strip for the same number whatever the screen
    static float[] Strip(byte[] up, int w, int h, int r, int t, float ph, float off, float dig, int top, out int W)
    {
        float k = dig * ph / LD; int x0 = r + 1; W = (int)(Math.Min(w - 2 - x0, ph * 4.5f) / k); if (W < 20) { W = 0; return null; } var a = new float[W * LH];
        for (int y = 0; y < LH; y++) for (int x = 0; x < W; x++)
        {
            float fx = Math.Max(0, Math.Min(w - 1.001f, x0 + (x + .5f) * k - .5f)), fy = Math.Max(0, Math.Min(h - 1.001f, t + off * ph + (y - 3 + .5f) * k - .5f)); int xa = (int)fx, ya = (int)fy; float wx = fx - xa, wy = fy - ya; int i = ya * w + xa, xn = xa + 1 < w ? 1 : 0, yn = ya + 1 < h ? w : 0;
            a[y * W + x] = Math.Min(1f, ((up[i] * (1 - wx) + up[i + xn] * wx) * (1 - wy) + (up[i + yn] * (1 - wx) + up[i + yn + xn] * wx) * wy) / top);
        }
        return a;
    }
    static bool Inked(float[] a, int W, out int L, out int R)
    {
        L = -1; R = -1; for (int x = 0; x < W; x++) { int n = 0; for (int y = 3; y < 3 + LD; y++) if (a[y * W + x] > .4f) n++; if (n >= 3) { if (L < 0) L = x; else if (x - R > LD * 1.6f) break; R = x; } }
        return L >= 0 && R - L > LD;
    }
    public static Lesson Learn(Tag u, int value)
    {
        string txt = value.ToString(); if (txt.Length < 4 || txt.Length > 6) return null; float ph = u.ph; int w = u.w, h = u.h, x1 = Math.Min(w, u.r + (int)(ph * 4.6f));
        int y0 = Math.Max(0, u.t), y1 = Math.Min(h, u.t + u.ph + 1); var row = new int[h]; int most = 0;
        for (int y = y0; y < y1; y++) { for (int x = u.r + 2; x < x1; x++) if (u.up[y * w + x] > u.top * .45f) row[y]++; most = Math.Max(most, row[y]); }
        int dt = -1, db = -1; for (int y = y0; y < y1; y++) if (row[y] >= most * .3f) { if (dt < 0) dt = y; db = y; } if (dt < 0) return null;
        var k = new Lesson { value = value, kind = u.kind, tall = u.tall, ph = u.ph, R = u.R, G = u.G, B = u.B, off = (dt - u.t) / ph, dig = (db - dt + 1) / ph }; if (k.dig < .35f || k.dig > .85f) return null;
        int W, L, R; var a = Strip(u.up, w, h, u.r, u.t, ph, k.off, k.dig, u.top, out W); if (a == null || !Inked(a, W, out L, out R)) return null;
        // where one digit ends and the next begins: the emptiest places, near enough evenly apart; a 1 may be narrow or not
        var ds = new List<int>(); for (int i = 0; i < txt.Length; i++) { if (i == txt.Length - 3) ds.Add(10); ds.Add(txt[i] - '0'); } int n = ds.Count, span = R - L + 1;
        var col = new float[W]; for (int x = 0; x < W; x++) for (int y = 3; y < 3 + LD; y++) col[x] += a[y * W + x] / LD;
        int[] cuts = null; float uni = 0, cheap = float.MaxValue;
        foreach (float one in new[] { .55f, .8f, 1f }) foreach (float com in new[] { .3f, .5f })
        {
            float sum = 0; foreach (int d in ds) sum += d == 10 ? com : d == 1 ? one : 1; float unit = span / sum; if (unit < 8.2f || unit > 19) continue;
            var cost = new float[n + 1, span + 1]; var from = new int[n + 1, span + 1]; for (int i = 0; i <= n; i++) for (int x = 0; x <= span; x++) cost[i, x] = 1e9f; cost[0, 0] = 0;
            for (int i = 1; i <= n; i++) { float want = unit * (ds[i - 1] == 10 ? com : ds[i - 1] == 1 ? one : 1); for (int x = 1; x <= span; x++) { float c = i == n ? 0 : col[Math.Min(W - 1, L + x)] * 1.6f; for (int b = Math.Max(0, x - (int)(want * 1.6f) - 1); b < x; b++) { float q = (x - b - want) / unit, v = cost[i - 1, b] + c + q * q * 2.5f; if (v < cost[i, x]) { cost[i, x] = v; from[i, x] = b; } } } }
            if (cost[n, span] >= cheap) continue; cheap = cost[n, span]; uni = unit; cuts = new int[n + 1]; cuts[n] = span; for (int i = n; i > 0; i--) cuts[i - 1] = from[i, cuts[i]];
        }
        if (cuts == null) return null;
        for (int i = 0; i < n; i++)
        {
            int wide = cuts[i + 1] - cuts[i]; if (wide < 1 || (ds[i] == 10 ? wide > uni * .95f : wide > uni * (ds[i] == 1 ? 1.02f : 1.25f) || wide < uni * (ds[i] == 1 ? .3f : .68f))) return null;   // two digits in one, or half of one: cut wrongly
            var p = new Piece { d = ds[i], wide = wide, a = new float[wide * LH] };
            for (int y = 0; y < LH; y++) for (int x = 0; x < wide; x++) p.a[y * wide + x] = a[y * W + L + cuts[i] + x]; k.pieces.Add(p);
            if (p.d == 10) { float up = 0; for (int y = 3; y < 3 + LD / 2; y++) for (int x = 0; x < wide; x++) up += p.a[y * wide + x]; if (up / (LD / 2 * wide) > .5f) return null; }   // a digit where the comma should be: not what was typed
        }
        // the same digit twice in it has to look the same: a slip on the keypad
        for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++) if (ds[i] == ds[j] && Alike(k.pieces[i], k.pieces[j]) < .55f) return null;
        return k;
    }
    static float Alike(Piece p, Piece q)
    {
        float best = -1; for (int o = -2; o <= 2; o++) { float sa = 0, sb = 0, aa = 0, bb = 0, ab = 0; int n = 0; for (int x = 0; x < 12; x++) for (int y = 0; y < LH; y++) { int xa = p.wide / 2 - 6 + x, xb = q.wide / 2 - 6 + x + o; float a = xa < 0 || xa >= p.wide ? 0 : p.a[y * p.wide + xa], b = xb < 0 || xb >= q.wide ? 0 : q.a[y * q.wide + xb]; sa += a; sb += b; aa += a * a; bb += b * b; ab += a * b; n++; } float va = aa - sa * sa / n, vb = bb - sb * sb / n; if (va > 0 && vb > 0) best = Math.Max(best, (ab - sa * sb / n) / (float)Math.Sqrt(va * vb)); }
        return best;
    }
    // and like that digit in earlier answers, where there are any: one that looks far more like another digit was mistyped
    static bool Agrees(Lesson k, List<Lesson> was)
    {
        foreach (var p in k.pieces)
        {
            if (p.d == 10) continue; float own = -1, other = -1; foreach (var q in was) if (q.kind == k.kind) foreach (var e in q.pieces) { if (e.d == 10) continue; float a = Alike(p, e); if (e.d == p.d) own = Math.Max(own, a); else other = Math.Max(other, a); }
            if (own > -1 && other > .93f && other - own > .15f) return false;
        }
        return true;
    }
    public string TaughtSaid = "";
    // the number beside this pin, by the shapes the player has named: every part of it has to be one of those, plainly, with none left over
    int Taught(byte[] up, int w, int h, int r, int t, int ph, int top, int kind)
    {
        var all = lessons; TaughtSaid = ""; if (all.Count == 0) return 0; float bestAll = 0; int won = 0, bL = 0, bR = 0, bW = 0; float[][] bT = null;
        var use = new List<Lesson>(); for (int i = all.Count - 1; i >= 0 && use.Count < 4; i--) if (all[i].kind == kind && !use.Exists(q => Math.Abs(q.off - all[i].off) < .04f && Math.Abs(q.dig - all[i].dig) < .04f)) use.Add(all[i]); if (use.Count == 0) return 0;
        var T = new List<Piece>(); foreach (var k in all) if (k.kind == kind) T.AddRange(k.pieces);
        foreach (var k in use) foreach (float f in new[] { 1f, .93f, 1.07f }) foreach (float dy in new[] { 0f, -.05f, .05f })
        {
            int W, L, R; var a = Strip(up, w, h, r, t, ph, k.off + dy - (f - 1) * k.dig / 2, k.dig * f, top, out W); if (a == null || !Inked(a, W, out L, out R)) continue;
            var fit = new float[T.Count][];
            for (int q = 0; q < T.Count; q++)
            {
                var p = T[q]; int n = p.wide * LH; float st = 0, stt = 0; foreach (float v in p.a) { st += v; stt += v * v; } float vt = stt - st * st / n; fit[q] = new float[W];
                for (int x = 0; x < W; x++)
                {
                    if (x + p.wide > W || x < L - 3 || x > R + 2) { fit[q][x] = -9; continue; } float sf = 0, sff = 0, sx = 0;
                    for (int y = 0; y < LH; y++) for (int i = 0, g = y * W + x, m = y * p.wide; i < p.wide; i++) { float v = a[g + i]; sf += v; sff += v * v; sx += v * p.a[m + i]; }
                    float vf = sff - sf * sf / n;
                    if (p.d == 10) { float dd = (sff - 2 * sx + stt) / n; fit[q][x] = 1 - 3 * dd; }        // the comma: nearly empty, so how far off, not how alike
                    else fit[q][x] = vf < n * .004f || vt < n * .004f ? -1 : (sx - sf * st / n) / (float)Math.Sqrt(vf * vt);
                }
            }
            float was = bestAll;
            for (int len = 5; len <= 7; len++)
            {
                var sc = new float[len + 1, W + 2]; var fr = new int[len + 1, W + 2]; for (int i = 0; i <= len; i++) for (int x = 0; x < W + 2; x++) sc[i, x] = -99; for (int x = Math.Max(0, L - 2); x <= L + 2 && x < W; x++) sc[0, x] = 0;
                for (int i = 0; i < len; i++) for (int x = 0; x < W; x++) { if (sc[i, x] < -50) continue; for (int q = 0; q < T.Count; q++) { if ((T[q].d == 10) != (i == len - 4) || fit[q][x] < .4f) continue; for (int j = -1; j <= 1; j++) { int e = x + T[q].wide + j; if (e <= x || e > W) continue; float v = sc[i, x] + fit[q][x] - Math.Abs(j) * .01f; if (v > sc[i + 1, e]) { sc[i + 1, e] = v; fr[i + 1, e] = x * 1000 + q; } } } }
                for (int e = Math.Max(0, R - 1); e <= R + 3 && e <= W; e++)
                {
                    float b = sc[len, e] / len; if (b <= bestAll) continue; int val = 0, mul = 1; float least = 1, sure = 1; string txt = "";
                    for (int i = len, x = e; i > 0; i--)
                    {
                        int q = fr[i, x] % 1000, at = fr[i, x] / 1000, d = T[q].d; least = Math.Min(least, fit[q][at]);
                        if (d < 10) { val += d * mul; mul *= 10; txt = d + txt; for (int q2 = 0; q2 < T.Count; q2++) if (T[q2].d < 10 && T[q2].d != d && Math.Abs(T[q2].wide - T[q].wide) < 5) for (int j = -1; j <= 1; j++) if (at + j >= 0 && at + j < W) sure = Math.Min(sure, fit[q][at] - fit[q2][at + j]); }
                        x = at;
                    }
                    bestAll = b; won = b > FIT && least > LEAST && sure > SURE && val >= 1000 && txt[0] != '0' ? val : 0; TaughtSaid = txt + " fit " + b.ToString("0.000") + " least " + least.ToString("0.000") + " sure " + sure.ToString("0.000");
                }
            }
            if (bestAll > was) { bT = fit; bL = L; bR = R; bW = W; }
        }
        // surely one it was shown; or, of the numbers a rock can have, the only one that fits: as well as anything does, and clearly better than the next
        var kn = known; if (won > 0 || kn == null || bT == null || bestAll < NEAR) return won;
        float one = -9, two = -9, oneLeast = 0; int pick = 0;
        foreach (int v in kn)
        {
            string txt = v.ToString(); if (txt.Length < 4 || txt.Length > 6) continue; int len = txt.Length + 1; bool all10 = true; foreach (char c in txt) if (!T.Exists(q => q.d == c - '0')) all10 = false; if (!all10) continue;
            var sc = new float[bW + 2]; var ls = new float[bW + 2]; for (int x = 0; x < sc.Length; x++) sc[x] = -99; for (int x = Math.Max(0, bL - 2); x <= bL + 2 && x < bW; x++) { sc[x] = 0; ls[x] = 1; }
            for (int i = 0, k = 0; i < len; i++)
            {
                int d = i == len - 4 ? 10 : txt[k++] - '0'; var s2 = new float[bW + 2]; var l2 = new float[bW + 2]; for (int x = 0; x < s2.Length; x++) s2[x] = -99;
                for (int x = 0; x < bW; x++) { if (sc[x] < -50) continue; for (int q = 0; q < T.Count; q++) { if (T[q].d != d || bT[q][x] < .4f) continue; for (int j = -1; j <= 1; j++) { int e = x + T[q].wide + j; if (e <= x || e > bW) continue; float f = sc[x] + bT[q][x] - Math.Abs(j) * .01f; if (f > s2[e]) { s2[e] = f; l2[e] = Math.Min(ls[x], bT[q][x]); } } } }
                sc = s2; ls = l2;
            }
            float b = -9, bl = 0; for (int e = Math.Max(0, bR - 1); e <= bR + 3 && e <= bW; e++) if (sc[e] / len > b) { b = sc[e] / len; bl = ls[e]; }
            b *= len; float per = b / len; if (per > one) { two = one; one = per; oneLeast = bl; pick = v; } else if (per > two) two = per;
        }
        TaughtSaid += "; of the rocks' " + pick + " fit " + one.ToString("0.000") + " least " + oneLeast.ToString("0.000") + " next " + two.ToString("0.000");
        return one >= NEAR && oneLeast >= LEAST1 && one - two >= CLEAR && bestAll - one <= .02f ? pick : 0;
    }
    public static float NEAR = .9f, LEAST1 = .8f, CLEAR = .022f;
    public static float FIT = .94f, LEAST = .88f, SURE = .07f;

    // Argo ships (MOLE) draw the scan number in a narrow face that the OCR mostly misses in a big picture (testers' MOLEs, reports
    // #45, #52, #53 and two screenshots, 15 Dec). So the pin is looked for first, and what's right of it is
    // read by the shapes of its digits
    Hit ByPin(byte[] px, int stride, int w, int h, Point origin, byte[] lo, float s, bool tryOcr)
    {
        var or = new bool[w * h]; var found = new List<int[]>();
        for (int y = 0; y < h; y++) for (int x = 0, i = y * stride; x < w; x++, i += 4) { int B = px[i], G = px[i + 1], R = px[i + 2]; or[y * w + x] = (R > 150 && G > 40 && G < 215 && B < 125 && R - B > 85) || (Cool(PinHue) && Maker(R, G, B, PinHue)); }   // warm makers (Argo, Drake) here made orange pills worse: the orange check has them
        var stack = new Stack<int>(); int near = s < 1.6f ? 3 : 2;   // the drop and its foot don't quite touch
        for (int i0 = 0; i0 < or.Length; i0++)
        {
            if (!or[i0]) continue;
            int l = w, r = 0, t = h, b = 0, n = 0; var part = new List<int>(); stack.Push(i0); or[i0] = false;
            while (stack.Count > 0)
            {
                int q = stack.Pop(), x = q % w, y = q / w; n++; if (part.Count < 4000) part.Add(q); l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y);
                for (int dy = -near; dy <= near; dy++) for (int dx = -near; dx <= near; dx++) { int xx = x + dx, yy = y + dy; if (xx >= 0 && xx < w && yy >= 0 && yy < h && or[yy * w + xx]) { or[yy * w + xx] = false; stack.Push(yy * w + xx); } }
            }
            int pw = r - l + 1, ph = b - t + 1;       // the pin: 15 x 18 at 1440p, a drop on a wide foot
            if (ph < 9 || ph > 60 || pw < ph * .65f || pw > ph * 1.25f || n < pw * ph * .3f || n > pw * ph * .85f) continue;
            int low = 0, mid = 0; foreach (int q in part) { int y = q / w; if (y > b - ph * .3f) low++; else if (y > t + ph * .45f && y < t + ph * .7f) mid++; }
            if (low < mid * 1.2f) continue;
            // what's beside it: as tall as the pin and a bit, up to six digits and a comma long
            int x0 = r + 2, x1 = Math.Min(w, r + (int)(ph * 3.2f)), y0 = Math.Max(0, t - ph / 10), y1 = Math.Min(h, b + 1 + ph / 10), cw = x1 - x0, ch = y1 - y0; if (cw < ph || ch < 8) continue;
            int top = 0, lit = 0, ink = x1; for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) top = Math.Max(top, lo[y * w + x]);
            if (top < 110) continue;
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) if (lo[y * w + x] > top / 2) { lit++; if (x < ink && y > y0 + ch / 4 && y < y1 - ch / 4) ink = x; }
            if (lit < ph || lit > cw * ch * .6f) continue;
            found.Add(new[] { l, t, r, ph, n, top });
        }
        // the most pin-sized first: 13 in a thousand of the screen's height
        float want = 37.4f / s; found.RemoveAll(p => p[3] < want * .62f || p[3] > want * 1.75f); found.Sort((p, q) => Math.Abs(Math.Log(p[3] / want)).CompareTo(Math.Abs(Math.Log(q[3] / want))));
        for (int i = 0; i < found.Count && i < 8; i++)
        {
            int l = found[i][0], t = found[i][1], r = found[i][2], ph = found[i][3], n = found[i][4], top = found[i][5], x0 = r + 2, b1 = t + ph - 1;
            int v = Narrow(lo, w, h, r + 1, t, ph, top);
            if (v == 0 && tryOcr && i < 2 && NarrowFit < .74f) v = Enlarged(lo, w, x0, t, r, b1, ph, top);
            if (v > 0) return new Hit { value = v, pin = n, box = new Rectangle(x0 + origin.X, t + ph / 4 + origin.Y, (int)(ph * 1.6f), ph / 2) };
        }
        return null;
    }

    // Argo's digits (Barlow Condensed SemiBold, the game's fonts_en.gfx), 12 x 22 with the digit 18 tall, and how wide each is
    static readonly string[] ArgoGlyphs = {
        "0AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABZM74981cAAAAAACS////////gwAAADP///mTl/n//jAAAIn//3MAAHb//4kAAK7//zUAADX//64AAK///zAAADD//68AAK///zAAADD//68AAK///zAAADD//68AAK///zAAADD//68AAK///zAAADD//68AAK///zAAADD//68AAK///zAAADD//68AAK///zAAADD//68AAK7//zUAADX//64AAIn//3MAAHb//4kAADP///mTl/n//jAAAACS////////gwAAAAAAXcb498VUAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAA",
        "1AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABFe1v785AAAAAAAc3v////9QAAAAAAAo//////9QAAAAAAASmGW4//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAACf//9QAAAAAAAAAABxv785AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        "2AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQLXm6LFDAAAAAABv/v/////+XAAAABn2//6xvv//8RMAAHb//54AAcT//1UAAJr//2QAAIb//3AAAIzv71QAAKD//2gAAAAAAAAAAuL//0EAAAAAAAAAUP//6gYAAAAAAAAG2v//dgAAAAAAAAB6///dCQAAAAAAACz5//0/AAAAAAAABdD//5EAAAAAAAAAjf//zQcAAAAAAABI/v/1KgAAAAAAABzr//9oAAAAAAAAAIn///7Pz8/Pz6EAAI///////////88AAGW/v7+/v7+/v5UAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        "3AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAE2/v7+/v7+/vzkAAHD//////////1AAAFC/v7+/0f///0kAAAAAAAAArv//vgMAAAAAAABs///rGwAAAAAAADD3//5PAAAAAAAADNf//5cAAAAAAAAASf7///iaBwAAAAAAAHOur///hAAAAAAAAAAAAMD/8wcAAAAAAAAAAIf//zgAAAAAAAAAAHj//1cAAHW/vzkAAHn//2AAAJX//2IAAIb//1AAAH///54AAMP//ysAADD///6vu///2gEAAACV///////8TQAAAAAAXL3o4q0+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        "4AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJ+/vzQAAAAAAAAAI///9wwAAAAAAAAAeP//sgAAAAAAAAAAzP//XQAAAAAAAAAj///6EQAAAAAAAAB2//+3AAAAAAAAAADH//9kAAAAAAAAAB7+//wWAKPf3yUAAHP//7wAAL///zAAAMf//2wAAL///zAAIP7//4pwcN7//4wmUP////////////9gUP////////////9gDDAwMDAwMM7//1gOAAAAAAAAAL///zAAAAAAAAAAAL///zAAAAAAAAAAAL///zAAAAAAAAAAAIu/vx8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        "5AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEW/v7+/v7+/v0UAAGD//////////2AAAGD//+rPz8/Pz0oAAGD//48AAAAAAAAAAGD//48AAAAAAAAAAGD//48AAAAAAAAAAGD//48AJiIBAAAAAGD//7TN///XMAAAAGD/////////4wkAAGD///uAcvD//1YAAEjPz4IAAID//4EAAAAAAAAAAFL//6MAAAAAAAAAAEX//64AAE3f34kAAFX//5wAADn//9kDAJP//4EAAAfm///Dqv3//0AAAABc/P//////pQAAAAAAQazh6cJqAwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        "6AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQrbj6cFOAAAAAABc/v//////agAAAA3y///Rxv//8xIAAE///9QEAsX//1oAAGD//5QAAIX//3AAAGD//48AADJwcCoAAGD//487bE8JAAAAAGD//+z////iNAAAAGD////59f//4gkAAGD//+seBrj//1sAAGD//5sAAFv//4oAAGD//4cAAEH//6YAAGD//4AAAED//68AAFP//5EAAE3//6QAADD//9IBAIr//4sAAALb//+2lvv//0kAAABK/P//////qwAAAAAAPajg6sVqAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        "7AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAFq/v7+/v7+/v3IAAID//////////58AAID//M/Pz+r//5wAAH//7QAAALv//2kAAAwgGQAAC/j//yAAAAAAAAAATv//1gAAAAAAAAAAlP//jQAAAAAAAAAA3f//RwAAAAAAAAAn///1CAAAAAAAAABw//+zAAAAAAAAAAC4//9sAAAAAAAAAAr3//8iAAAAAAAAAEz//9gAAAAAAAAAAJL//48AAAAAAAAAANv//0kAAAAAAAAAJP//9gkAAAAAAAAAbv//tgAAAAAAAAAAer+/VAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        "8AAAAAAAAAAAAAAAAAAAAAAAGBQAAAAAAAAAAYtX//9BbAAAAAACC////////ewAAABn7//6Rlf7/9hUAAGX//6gAAKn//2QAAH3//2QAAGn//30AAHD//2gAAGn//28AADX//68AALD//zEAAAC7//6jo///sQAAAAAT6P/////lEAAAAACd///Mz///oQAAACT+/8UCAsr//iMAAGP//3EAAHj//2UAAH3//2AAAGD//30AAHD//28AAG7//3UAAEL//64AALL//0AAAAjk//+rrv//3gQAAABK+v/////5QwAAAAAAMqbi4KYyAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        "9AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAGdMnq3qM1AAAAAAK8///////5PQAAAFn///iXwf//zQAAAJv//3kAA9v//yAAALb//zsAAKD//0IAAL///zAAAJL//1AAALn//zYAAJn//1AAAJ7//1AAAKz//1AAAGv//7MGI/P//1AAABDr///0+////1AAAAA+6P///vD//1AAAAAADFNwOZ///1AAADJwcCsAAJ///1AAAID//3UAAKT//1AAAGr//7gACuD//zoAACH8///D1v//6QQAAAB7///////6TgAAAAAAVLrq4aM4AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" };
    static readonly float[] ArgoWide = { .623f, .38f, .588f, .59f, .636f, .592f, .594f, .542f, .6f, .586f };
    static readonly float[][] Argo = Array.ConvertAll(ArgoGlyphs, g => Array.ConvertAll(Convert.FromBase64String(g.Substring(1)), b => (float)b));
    // another face: what's right of the pin through the OCR on its own, large, a few ways. Three have to give the same number, two more than any other
    int Enlarged(byte[] lo, int w, int x0, int t, int r, int b, int ph, int top, bool far = false)
    {
        int h = lo.Length / w, x1 = Math.Min(w, r + (int)(ph * (far ? 4.6f : 3.6f))), y0 = Math.Max(0, t - ph / 10), y1 = Math.Min(h - 1, b + 1 + ph / 10), cw = x1 - x0, ch = y1 - y0; if (cw < ph || ch < 8) return 0;
        int ink = x1; for (int x = x0; x < x1 && ink == x1; x++) { int c = 0; for (int y = y0 + ch / 4; y < y1 - ch / 4; y++) if (lo[y * w + x] > top / 2) c++; if (c >= 2) ink = x; }
        var votes = new Dictionary<int, int>(); int won = 0, most = 0, next = 0;
        for (int go = 0; go < 8 && (most < 3 || most - next < 2); go++)
        {
            if (go == 4 && most == 0) break;
            float tall = go % 2 == 0 ? 48f : 34f, sy = tall / (ph * .55f), sx = sy * new[] { 1f, 1.25f, 1.1f, .9f }[go / 2]; bool soft = go % 4 >= 2; int pad = (int)tall;
            int W = (int)(cw * sx) + 2 * pad, H = (int)(ch * sy) + 2 * pad; var o = new byte[W * H]; for (int i = 0; i < o.Length; i++) o[i] = 255;
            for (int Y = pad; Y < H - pad; Y++) for (int X = pad; X < W - pad; X++)
            {
                float fx = Math.Max(0, Math.Min(cw - 1.001f, (X - pad + .5f) / sx - .5f)), fy = Math.Max(0, Math.Min(ch - 1.001f, (Y - pad + .5f) / sy - .5f)); int xa = (int)fx, ya = (int)fy; float wx = fx - xa, wy = fy - ya; int k = (y0 + ya) * w + x0 + xa, xn = x0 + xa + 1 < w ? 1 : 0;
                float v = (lo[k] * (1 - wx) + lo[k + xn] * wx) * (1 - wy) + (lo[k + w] * (1 - wx) + lo[k + w + xn] * wx) * wy;
                o[Y * W + X] = soft ? (byte)(255 - Math.Max(0, Math.Min(255, (v - top * .25f) / (top * .6f) * 255))) : v > top * .5f ? (byte)0 : (byte)255;
            }
            var res = Ocr(o, W, H); var m = Num.Match(res.Text); if (!m.Success && known != null) { m = Loose.Match(res.Text); if (m.Success && !Listed(int.Parse(m.Groups[1].Value + m.Groups[2].Value))) continue; } if (!m.Success) continue;
            float from = float.MaxValue; foreach (var ln in res.Lines) foreach (var wd in ln.Words) from = Math.Min(from, (float)wd.BoundingRect.X);
            if (from - pad - (ink - x0) * sx > tall * .35f) continue;      // it begins further along than the number does
            int v1 = int.Parse(m.Groups[1].Value + m.Groups[2].Value), n; if (v1 < 1000) continue;
            votes.TryGetValue(v1, out n); votes[v1] = n + 1; most = next = 0;
            foreach (var e in votes) if (e.Value > most) { next = most; most = e.Value; won = e.Key; } else next = Math.Max(next, e.Value);
        }
        return most >= 3 && most - next >= 2 ? won : 0;
    }

    public float NarrowFit;                         // how well its digits fitted that face
    public string NarrowSaid = "";                  // what it made of the last one, for testing
    // the number right of a pin this tall, by the shapes of its digits: each has its own width, and there's a comma before the last
    // three. The run of digits that fits best, if it fits well, no digit could as well be another, and nothing is left over beside it
    int Narrow(byte[] lo, int w, int h, int x0, int t, int ph, int top)
    {
        const float SURE1 = .015f; const int TH = 18, GW = 12, GH = 22, YR = 3; float bestAll = 0, partly = 0; int won = 0; string said = "nothing";
        foreach (float f in new[] { .57f, .54f, .6f })
        {
            if (f != .57f && Math.Max(bestAll, partly) < .55f) break;       // nothing like a number at the likeliest size
            float k = ph * f / TH, cy = t + ph * .5f + ph * .055f; int W = (int)(Math.Min(w - 1 - x0, ph * 3.2f) / k), H = GH + 2 * YR; if (W < 30) continue;
            var a = new float[W * H];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                float fx = Math.Max(0, Math.Min(w - 1.001f, x0 + (x + .5f) * k - .5f)), fy = Math.Max(0, Math.Min(h - 1.001f, cy + (y + .5f - H / 2f) * k - .5f)); int xa = (int)fx, ya = (int)fy; float wx = fx - xa, wy = fy - ya; int i = ya * w + xa;
                int xn = xa + 1 < w ? 1 : 0, yn = ya + 1 < h ? w : 0;
                a[y * W + x] = (lo[i] * (1 - wx) + lo[i + xn] * wx) * (1 - wy) + (lo[i + yn] * (1 - wx) + lo[i + yn + xn] * wx) * wy;
            }
            // the shapes as soft as this screen draws them
            float sg = Math.Max(.35f, (1 / k - 1) * .42f); int sn = (int)Math.Ceiling(sg * 2.5f); var T = new float[10][];
            for (int d = 0; d < 10; d++)
            {
                T[d] = new float[GW * GH];
                for (int y = 0; y < GH; y++) for (int x = 0; x < GW; x++) { float p = 0, q = 0; for (int j = -sn; j <= sn; j++) for (int i = -sn; i <= sn; i++) { float e = (float)Math.Exp(-(i * i + j * j) / (2 * sg * sg)); q += e; if (y + j >= 0 && y + j < GH && x + i >= 0 && x + i < GW) p += e * Argo[d][(y + j) * GW + x + i]; } T[d][y * GW + x] = p / q; }
            }
            for (int dy = 0; dy <= 2 * YR; dy++)
            {
                var fit = new float[10, W];          // how well each digit fits with its middle here
                for (int d = 0; d < 10; d++) { int c = (int)Math.Ceiling(ArgoWide[d] * TH / 2); for (int x = 0; x < W; x++)
                {
                    float sf = 0, sff = 0, st = 0, stt = 0, s = 0; int n = 0;
                    for (int i = -c; i < c; i++) { int gx = x + i; if (gx < 0 || gx >= W || GW / 2 + i < 0 || GW / 2 + i >= GW) continue; for (int y = 0; y < GH; y++) { float u = a[(y + dy) * W + gx], v = T[d][y * GW + GW / 2 + i]; sf += u; sff += u * u; st += v; stt += v * v; s += u * v; n++; } }
                    float vf = sff - sf * sf / Math.Max(1, n), vt = stt - st * st / Math.Max(1, n); fit[d, x] = n < GH * 4 || vf < n * top * top * .004f || vt < 1 ? -1 : (s - sf * st / n) / (float)Math.Sqrt(vf * vt);
                } }
                for (int len = 4; len <= 6; len++)
                {
                    var sc = new float[len, W, 10]; var from = new int[len, W, 10];
                    for (int x = 0; x < W; x++) for (int d = 0; d < 10; d++) sc[0, x, d] = fit[d, x];
                    for (int i = 1; i < len; i++) for (int x = 0; x < W; x++) for (int d = 0; d < 10; d++)
                    {
                        float m = -99; int mf = 0;
                        for (int d0 = 0; d0 < 10; d0++) { int mid = (int)Math.Round((ArgoWide[d] + ArgoWide[d0]) * TH / 2 + (i == len - 3 ? .276f * TH : 0)); for (int j = -1; j <= 1; j++) { int xb = x - mid + j; if (xb < 0) continue; float v = sc[i - 1, xb, d0]; if (v > m) { m = v; mf = xb * 10 + d0; } } }
                        sc[i, x, d] = m + fit[d, x]; from[i, x, d] = mf;
                    }
                    float b = 0; int bx = 0, bd = 0; for (int x = 0; x < W; x++) for (int d = 0; d < 10; d++) if (sc[len - 1, x, d] > b) { b = sc[len - 1, x, d]; bx = x; bd = d; }
                    b /= len; if (b <= bestAll || b < .5f) continue;
                    int val = 0, mul = 1, lx = bx, ld = bd, rx = bx, rd = bd; float least = 1, sure = 1; string txt = "";
                    for (int i = len - 1, x = bx, d = bd; i >= 0; i--)
                    {
                        val += d * mul; mul *= 10; least = Math.Min(least, fit[d, x]); txt = d + txt; lx = x; ld = d;
                        for (int d2 = 0; d2 < 10; d2++) if (d2 != d) for (int j = -2; j <= 2; j++) if (x + j >= 0 && x + j < W) sure = Math.Min(sure, fit[d, x] - fit[d2, x + j]);
                        int p = from[i, x, d]; x = p / 10; d = p % 10;
                    }
                    // anything beside it that's as tall as a digit's half: it was cut short
                    int L = (int)(lx - ArgoWide[ld] * TH / 2) - 1, R = (int)(rx + ArgoWide[rd] * TH / 2) + 1; bool extra = false;
                    for (int x = Math.Max(0, L - 8); x < Math.Min(W, R + 9); x++) { if (x >= L && x <= R) continue; int n = 0; for (int y = YR + 2; y < YR + 2 + TH; y++) if (a[y * W + x] > top * .55f) n++; if (n >= 8) extra = true; }
                    if (extra) { if (bestAll == 0) said = txt + " with more beside it"; partly = Math.Max(partly, b); continue; }
                    bestAll = b; won = least > .7f && sure > SURE1 && val >= 1000 && txt[0] != '0' ? val : 0;
                    said = txt + " fit " + b.ToString("0.00") + " least " + least.ToString("0.00") + " sure " + sure.ToString("0.000");
                }
            }
        }
        NarrowSaid = said; NarrowFit = bestAll; return won;
    }

    // the most colourful pixel where the pin should be, as R,G,B and its hue: if HDR, a colour filter or a ship maker moves it, this says where to
    static string Orangest(byte[] px, int stride, int w, int h, Rectangle n)
    {
        int bh = Math.Max(6, n.Height);
        int x0 = Math.Max(0, n.Left - 2 * bh), x1 = Math.Max(0, n.Left - 1), y0 = Math.Max(0, n.Top - bh / 2), y1 = Math.Min(h - 1, n.Bottom + bh / 2);
        int best = int.MinValue; string rgb = "none";
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1 && x < w; x++)
            {
                int i = y * stride + x * 4; int B = px[i], G = px[i + 1], R = px[i + 2];
                int c = Math.Max(R, Math.Max(G, B)) - Math.Min(R, Math.Min(G, B));
                if (c > best) { best = c; rgb = R + "," + G + "," + B + " hue " + Hue(R, G, B); }
            }
        return rgb;
    }

    public static int HueOf(int R, int G, int B) { return Hue(R, G, B); }
    // 0-359
    static int Hue(int R, int G, int B)
    {
        int mx = Math.Max(R, Math.Max(G, B)), mn = Math.Min(R, Math.Min(G, B)), d = mx - mn; if (d == 0) return 0;
        float hh = mx == R ? (G - B) / (float)d : mx == G ? 2 + (B - R) / (float)d : 4 + (R - G) / (float)d;
        return ((int)Math.Round(hh * 60) + 360) % 360;
    }

    // not orange or red (MISC's yellow, 46, counts as cool here)
    static bool Cool(int hue) { return hue >= 40 && hue <= 330; }

    // the ship maker's pin colour: bright, plainly coloured (white chat text isn't) and within 25 degrees of the maker's hue. Measured in
    // 5.0 (22 Dec): the pin sits 10-15 degrees off the game files' colour (MISC 46 -> 56, Anvil 166 -> 176, Gatac's labels 266 -> 252)
    static bool Maker(int R, int G, int B, int hue)
    {
        if (hue < 0) return false;
        int mx = Math.Max(R, Math.Max(G, B)), mn = Math.Min(R, Math.Min(G, B));
        if (mx < 140 || mx - mn < 40) return false;
        int d = Math.Abs(Hue(R, G, B) - hue); if (d > 180) d = 360 - d;
        return d <= 25;
    }

    // something white and half as tall as a digit just left of the number: a first 1 the OCR left out (16,364 read as 6,364)
    static bool Before(byte[] lo, int w, int h, Rectangle n)
    {
        int y0 = Math.Max(0, n.Top), y1 = Math.Min(h, n.Bottom), tall = Math.Max(6, n.Height);
        for (int x = Math.Max(0, n.Left - (int)(tall * .55f)); x < n.Left - 1; x++) { int c = 0; for (int y = y0; y < y1; y++) if (lo[y * w + x] > 115) c++; if (c >= tall * .5f) return true; }
        return false;
    }

    // orange (or the ship maker's colour) pixels just left of the number: the scan's pin icon
    static int Pin(byte[] px, int stride, int w, int h, Rectangle n, int hue)
    {
        int bh = Math.Max(6, n.Height);
        int x0 = Math.Max(0, n.Left - 2 * bh), x1 = Math.Max(0, n.Left - 1), y0 = Math.Max(0, n.Top - bh / 2), y1 = Math.Min(h - 1, n.Bottom + bh / 2);
        int c = 0;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1 && x < w; x++)
            {
                int i = y * stride + x * 4; int B = px[i], G = px[i + 1], R = px[i + 2];
                if ((R > 170 && G > 90 && G < 215 && B < 110 && R - B > 100) || Maker(R, G, B, hue)) c++;
            }
        return c;
    }

}
