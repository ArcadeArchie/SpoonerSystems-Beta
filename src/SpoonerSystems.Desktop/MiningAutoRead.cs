using Avalonia.Threading;
using SpoonerSystems.Desktop.Scanning;

namespace SpoonerSystems.Desktop;

internal sealed record ScanScope(bool Rocks, bool Refinery, RefineryStation? Station, string? System, string? Vehicle)
{
    internal int Hue => MakerHue(Vehicle);

    internal static ScanScope? For(Snapshot frame, bool mining, bool preview)
    {
        if (preview) return null;
        var actor = frame.Live?.Actor;
        bool rocks = mining && (frame.Live == null || actor?.Locomotion == "seated");
        bool terminal = actor?.Locomotion == "on_foot" || frame.Live == null && mining;
        if (!rocks && !terminal) return null;
        string? system = actor?.Location?.Select(StarAtlas.SystemOf).FirstOrDefault(s => s != null)
            ?? StarAtlas.SystemOf(frame.Place?.System);
        var locations = actor?.Location is { Length: > 0 } path ? path : [frame.Place?.Name ?? ""];
        var station = terminal ? locations.Reverse().Select(n => RefineryStation.FromLog(n,system))
            .FirstOrDefault(RefineryStation.Known.Contains) : null;
        terminal &= station != null || mining && (frame.Live == null || locations.All(string.IsNullOrWhiteSpace));
        if (!rocks && !terminal) return null;
        return new(rocks,terminal,station,system,rocks ? frame.Live?.Vehicle?.ClassName : null);
    }

    private static int MakerHue(string? vehicle)
    {
        int color = vehicle?.Split('_')[0].ToLowerInvariant() switch
        {
            "aegs" => 0x6cb8c7, "anvl" => 0x36ffd0, "argo" => 0xf16604, "banu" => 0xff4300,
            "cnou" => 0xebfafb, "crus" => 0x0084dd, "drak" => 0xff9e39, "espr" or "vncl" => 0xb982fb,
            "gama" => 0xa56dfd, "grin" => 0x93caa0, "glsn" => 0x7ebf3f, "krig" => 0xdddbb7,
            "misc" => 0xc2a957, "mrai" => 0x4488ea, "orig" => 0x77a9f4, "rsi" => 0xaba7d5,
            "tmbl" => 0xee4925, "xian" or "xnaa" => 0x2b92cc, _ => -1
        };
        return color < 0 ? -1 : MiningScanner.HueOf(color >> 16, color >> 8 & 255, color & 255);
    }
}

public sealed partial class MiningView
{
    private MiningScanner? scanner;
    internal Action<MiningScanner> StartReader { get; set; } = reader => reader.Start();
    private Snapshot currentFrame = new();
    private ScanScope? scope;
    private int lastSignature;
    private string? lastLists, scanNote;
    private long noteUntil;
    private readonly RefineryScan terminal = new();

    internal void CheckScanner()
    {
        ScanState.IsVisible = AutoRead.IsChecked == true;
        var wanted = ScanState.IsVisible && owner.IsVisible ?
            ScanScope.For(currentFrame, owner.MiningPage.IsSelected, owner.IsPreview) : null;
        if (wanted == scope) { ShowScanner(); return; }
        StopScanner();
        if (wanted == null) { ShowScanner(); return; }
        scope = wanted;
        var reader = scanner = new MiningScanner(_ => { })
        {
            PinHue = wanted.Hue, Enabled = true, Wanted = wanted.Rocks, RefWanted = wanted.Refinery
        };
        if (owner.DataFile("scanner-learned.txt") is { } lessons) reader.LoadLessons(lessons);
        reader.Asks = AskLesson.IsChecked == true;
        reader.SetKnown(string.Join(",", MiningCatalog.Ores.Concat(MiningCatalog.Signals)
            .Select(d => $"{d.Rs}x{(d.Ship ? 12 : 24)}")));
        // Ignore queued results when switching vehicle, station or tab or closing.
        void Deliver(Action callback) => Dispatcher.UIThread.Post(() =>
        {
            if (scanner == reader && reader.Enabled) callback();
        });
        reader.Ask = tag => Deliver(() => ShowLesson(tag));
        reader.Found = (value, _) => Deliver(() =>
        {
            if (!showingRock) owner.ScanNotice(value,(ScanZone)Zone.SelectedIndex);
            if (lastSignature == value) return;
            lastSignature = value;
            Rs.Text = value.ToString();
            ReportScan($"RS {value}");
        });
        reader.Lost = () => Deliver(() => { lastSignature = 0; if (!showingRock) owner.ClearScanNotice(); });
        reader.RockFound = result => Deliver(() =>
        {
            Break.ApplyScan(result);
            showingRock = true;
            if (result.extract) owner.ClearScanNotice();
            else owner.BreakNotice(Break,result);
            ReportScan(result.extract ? "Extraction mode" : $"Mass {result.mass:N0}   ·   Resistance {result.res}%");
        });
        reader.RockLost = () => Deliver(() => { showingRock = false; owner.ClearScanNotice(); });
        reader.RockGone = () => Deliver(() => { showingRock = false; owner.ClearScanNotice(); Break.ClearScan(); lastLists = null; });
        reader.ListsFound = (read,mass) => Deliver(() =>
        {
            var key = $"{mass}/{read.scu}/{read.comp}/{read.used}/{read.cap}/{read.cargo}";
            if (lastLists == key) return;
            lastLists = key;
            Rock.ReadScan(read,mass);
        });
        reader.RefFound = look => Deliver(() =>
        {
            var orders = terminal.Read(look, wanted.Station, wanted.System, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (orders.Length > 0) Refinery.Import(orders);
            ReportScan(orders.Length > 0 ? $"Refinery   ·   {orders.Length} confirmed" :
                look.unread > 0 ? "Refinery   ·   move closer to read the timers" : "Checking refinery orders");
        });
        StartReader(reader);
        ShowScanner();
    }

    private bool showingRock;
    private void StopScanner()
    {
        CloseLesson();
        showingRock = false;
        owner.ClearScanNotice();
        scanner?.Stop();
        scanner = null;
        scope = null;
        terminal.Reset();
        lastLists = scanNote = null;
        lastSignature = 0;
        Break.ClearScan();
    }

    private void ReportScan(string note)
    {
        scanNote = note;
        noteUntil = Environment.TickCount64 + 4000;
        ShowScanner();
    }

    private void ShowScanner()
    {
        if (!ScanState.IsVisible) return;
        var status = scanner?.Why ?? "paused until seated or at a refinery";
        ScanState.Text = Appearance.Translate("Windows OCR   ·   ") + status +
            (scanNote != null && Environment.TickCount64 < noteUntil ? "   ·   " + scanNote : "");
    }
}

public sealed partial class LaserView
{
    private (string? Mass, string? Resistance, string? Instability, bool Adjusted)? automatic;
    private (string? Mass, string? Resistance, string? Instability, bool Adjusted) manual;
    private int lastMass;
    private (string?,string?,string?,bool) Fields => (Mass.Text, Resistance.Text, Instability.Text, Adjusted.IsChecked == true);

    internal void ApplyScan(RockReader.Rock rock)
    {
        if (rock.extract) { ClearScan(); return; }
        if (rock.mass <= 0 || rock.res is < 0 or > 100) return;
        if (lastMass == rock.mass && automatic != Fields) return;
        if (Mass.IsFocused || Resistance.IsFocused || Instability.IsFocused) return;
        if (automatic != Fields) manual = Fields;
        lastMass = rock.mass;
        Mass.Text = rock.mass.ToString();
        Resistance.Text = rock.res.ToString();
        Instability.Text = rock.inst < 0 ? "" : rock.inst.ToString("0.00");
        Adjusted.IsChecked = rock.side != 0;
        automatic = Fields;
    }

    internal void ClearScan()
    {
        if (automatic == Fields)
        {
            Mass.Text = manual.Mass;
            Resistance.Text = manual.Resistance;
            Instability.Text = manual.Instability;
            Adjusted.IsChecked = manual.Adjusted;
        }
        automatic = null;
        lastMass = 0;
    }
}
