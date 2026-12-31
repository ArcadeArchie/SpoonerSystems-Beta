using System.Drawing;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using SpoonerSystems.Desktop.Scanning;

namespace SpoonerSystems.Desktop;

public sealed partial class MainWindow
{
    internal readonly Overlays overlay = new();
    private readonly OverlayTarget target = new();
    private readonly Dictionary<Layer,OverlaySurface> surfaces = [];
    private readonly DispatcherTimer overlayTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private MiningScanner? spotReader;
    private (PosReader.Spot Fix, double Time)? spot;
    private readonly ServiceReminder reminder = new();
    private bool stripListening;
    private bool calibrating;
    private Dictionary<string,double> centres = [];
    private List<ControllerSample> stripSamples = [];
    private InputBindings? bindings;
    private long guideUntil;
    private bool warnedFullscreen;
    private static double UnixTime => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000d;

    private void InitializeOverlays()
    {
        var o = overlay.Options = ReadDesk<OverlayOptions>("overlays");
        centres = ReadDesk<Dictionary<string,double>>("centres");
        CentreInputs.Click += async (_,_) =>
        {
            calibrating = true;
            CentreInputs.IsEnabled = ResetInputs.IsEnabled = false;
            OverlayStatus.Text = Appearance.Translate("Move the sticks briefly, then release them. Reading centres in 3 seconds…");
            MonitorControllers();
            try { await Task.Delay(3000,Stop); }
            catch (OperationCanceledException) { return; }
            var values = InputBindings.Centres(reader?.Read() ?? []);
            if (values.Count == 0) OverlayStatus.Text = Appearance.Translate("No centred axes detected. Check the Controllers view in Keybinds.");
            else if (Keep("centres",values))
            {
                centres = values;
                OverlayStatus.Text = $"{Appearance.Translate("Calibrated")} {centres.Count} {Appearance.Translate("axes for the flight input overlay.")}";
            }
            calibrating = false;
            CentreInputs.IsEnabled = ResetInputs.IsEnabled = true;
            MonitorControllers();
        };
        ResetInputs.Click += (_,_) =>
        {
            if (!Keep("centres",new Dictionary<string,double>())) return;
            centres.Clear();
            OverlayStatus.Text = Appearance.Translate("Restored default stick centres.");
        };
        ShowNotices.IsChecked = o.Notices;
        ShowGuide.IsChecked = o.Guide;
        ShowService.IsChecked = o.Service;
        ShowMining.IsChecked = o.Mining;
        SpotRead.IsChecked = o.Spot;
        ShowInputs.IsChecked = o.Inputs;
        InputAlways.IsChecked = o.Always;
        foreach (var (box,index) in new[] { (NoticeSize,o.Size),(ScanSize,o.ScanSize),(InputSize,o.InputSize) })
        {
            box.ItemsSource = new[] { "Small","Medium","Large" };
            box.SelectedIndex = Math.Clamp(index,0,2);
            box.SelectionChanged += (_,_) => ChangeOverlays();
        }
        foreach (var (box,value) in new[] { (ScanAcross,o.ScanX),(ScanDown,o.ScanY),(ScanFill,o.ScanBackground),
            (InputAcross,o.InputX),(InputDown,o.InputY),(InputFill,o.InputBackground) })
        {
            box.Value = Math.Clamp(value,box.Minimum,box.Maximum);
            box.ValueChanged += (_,_) => ChangeOverlays();
        }
        foreach (var box in new[] { ShowNotices,ShowGuide,ShowService,ShowMining,SpotRead,ShowInputs,InputAlways })
            box.IsCheckedChanged += (_,_) => ChangeOverlays();
        OverlayTest.Click += (_,_) =>
        {
            overlay.PreviewUntil = Environment.TickCount64 + 6000;
            DrawOverlays();
        };
        overlayTimer.Tick += (_,_) => DrawOverlays();
        Opened += (_,_) =>
        {
            if (TryGetPlatformHandle()?.HandleDescriptor == "HWND") overlayTimer.Start();
        };
    }

    private void ChangeOverlays()
    {
        static int Value(NumericUpDown n,int fallback) => (int)Math.Clamp(n.Value ?? fallback,n.Minimum,n.Maximum);
        var o = overlay.Options = new()
        {
            Notices = ShowNotices.IsChecked == true, Guide = ShowGuide.IsChecked == true,
            Service = ShowService.IsChecked == true, Mining = ShowMining.IsChecked == true,
            Spot = SpotRead.IsChecked == true, Inputs = ShowInputs.IsChecked == true, Always = InputAlways.IsChecked == true,
            Size = NoticeSize.SelectedIndex, ScanSize = ScanSize.SelectedIndex, InputSize = InputSize.SelectedIndex,
            ScanX = Value(ScanAcross,50), ScanY = Value(ScanDown,8), ScanBackground = Value(ScanFill,95),
            InputX = Value(InputAcross,50), InputY = Value(InputDown,88), InputBackground = Value(InputFill,55)
        };
        if (!o.Notices) overlay.Clear(Layer.Notice);
        if (!o.Mining) ClearScanNotice();
        Keep("overlays",o);
        UpdateOverlays(latest);
    }

    internal void ReceiveNotification(JsonElement msg) => Dispatcher.UIThread.Post(() =>
    {
        if (!lifetime.IsCancellationRequested) overlay.Social(msg,Environment.TickCount64);
    });

    internal void RefineryNotice(RefineryOrder[] jobs)
    {
        if (!overlay.Options.Notices) return;
        int count = jobs.Sum(j=>j.Count);
        overlay.Show(Layer.Notice,new("REFINERY   /   READY",string.Join(", ",jobs.Select(j=>j.Station.Name).Distinct()),
            $"{count} {(count == 1 ? "order" : "orders")} ready for collection",Accent:0x72e7ae),20000);
    }

    internal void ClearScanNotice() => overlay.Clear(Layer.Scan);

    internal void ScanNotice(int value, ScanZone zone)
    {
        if (!overlay.Options.Mining) return;
        var matches = MiningCatalog.Identify(value,zone);
        var first = matches.FirstOrDefault();
        var tier = first?.Deposit.Data.Str("tier") ?? "";
        var color = tier.ToLowerInvariant() switch
        {
            "legendary" => 0xffbc68, "epic" => 0xd895ff, "rare" => 0x68adff, "uncommon" => 0x72e7ae, _ => 0x8fbece
        };
        var detail = first == null ? "Check mixed clusters in Mining" :
            matches.Length > 1 ? $"{matches.Length} possible matches   ·   Check Mining" :
            string.Join("   ·   ",new[] { first.Deposit.Kind,tier }.Where(x=>x.Length > 0));
        overlay.Show(Layer.Scan,new($"MINING SCAN   /   {value:N0} RS",first?.ToString() ?? "Unknown signal",detail,Accent:color),2500);
    }

    internal void BreakNotice(LaserView laser,RockReader.Rock rock)
    {
        if (!overlay.Options.Mining) return;
        if (rock.mass <= 0 || rock.res is < 0 or > 100) { ClearScanNotice(); return; }
        var result = laser.SolveScan(rock);
        var detail = result.Advice.Split('\n')[0];
        var title = result.Verdict + (result.Setting.HasValue && result.Verdict != "Short bursts" ? $"   ·   {result.Setting:0.#}%" : "");
        overlay.Show(Layer.Scan,new($"BREAK   /   {rock.mass:N0} KG   ·   {rock.res}% RES",title,detail,
            Accent:result.Setting == null ? 0xff7581 : result.Verdict == "Can break" ? 0x72e7ae : 0xffbc68),2500);
    }

    private void UpdateOverlays(Snapshot snapshot)
    {
        var o = overlay.Options;
        var vehicle = snapshot.Live?.Vehicle;
        var flight = vehicle?.Flight;
        var service = !preview && reminder.Update(snapshot,UnixTime) && o.Service;
        Preferences?.Tick(snapshot,service,preview);
        if (service && o.Notices)
            overlay.Show(Layer.Notice,new("SERVICES   /   REMINDER","Repair   ·   Rearm   ·   Refuel","Check your ship before departure",Accent:0xffbc68),10000);
        if (!MapPage.IsSelected && o.Guide && !preview) Navigation.SyncGuide(snapshot);
        var marker = o.Guide && !preview ? Navigation.GuideTarget : null;
        overlay.Route = null;
        if (marker == null || !o.Spot) StopSpot();
        else if (spotReader == null && overlayTimer.IsEnabled)
        {
            var scanner = spotReader = new MiningScanner(_=>{}) { Enabled = true, Wanted = true };
            scanner.PositionFound = found => Dispatcher.UIThread.Post(() =>
            {
                if (scanner == spotReader) spot = (found,UnixTime);
            });
            scanner.Start();
        }
        if (marker == null) return;
        var now = UnixTime;
        var location = snapshot;
        if (spot is { } pos && now-pos.Time is >= 0 and < 3 && pos.Time > (snapshot.Fix?.T ?? 0)
            && pos.Time >= (snapshot.Hop?.T ?? 0))
            location = snapshot with { Fix = new(pos.Fix.sys[0],pos.Fix.sys[1],pos.Fix.sys[2],pos.Time) };
        var here = StarAtlas.Locate(location,now);
        if (spot is { } exact && exact.Time == location.Fix?.T && exact.Fix.local is { } local &&
            StarAtlas.Index.TryGetValue(local.name,out var body) && body.IsBody && (here == null || here.SystemId == body.SystemId))
        {
            var p = new Km(local.m[0],local.m[1],local.m[2])*.001;
            if (p.Length > .8*body.Radius && p.Length < 4*body.Radius)
                here = new("fix","Display info","fix",body.SystemId,body.Id,p);
        }
        var fresh = location.Fix != null && now-location.Fix.T is >= 0 and < 3;
        overlay.Route = Guidance.From(here,marker,flight,now,fresh);
        guideUntil = Environment.TickCount64 + 1600;
    }

    private void StopSpot()
    {
        spotReader?.Stop();
        spotReader = null;
        spot = null;
    }

    private void UpdateStrip(bool enabled)
    {
        var profile = enabled ? profiles.FirstOrDefault(p=>string.Equals(p.Executable,target.Executable,StringComparison.OrdinalIgnoreCase))
            ?? profiles.FirstOrDefault(p=>p.Executable == null && p.Error == null) : null;
        if (stripListening != (profile != null))
        {
            stripListening = profile != null;
            stripSamples = [];
            MonitorControllers();
        }
        if (profile != null && !ReferenceEquals(bindings?.Build,profile)) bindings = new(profile);
        overlay.Inputs = profile == null ? null : bindings?.Read(stripSamples,GameKeyboard.Held,centres);
    }

    private void DrawOverlays()
    {
        if (!overlayTimer.IsEnabled) return;
        long now = Environment.TickCount64;
        bool test = now < overlay.PreviewUntil;
        if (now >= guideUntil) overlay.Route = null;
        bool inputs = !preview && overlay.Options.Inputs && (overlay.Options.Always || latest.Live?.Actor?.Locomotion == "seated");
        Rectangle area = default;
        if (test && Screens.ScreenFromWindow(this) is { } screen)
        {
            var r = screen.Bounds;
            area = new(r.X,r.Y,r.Width,r.Height);
        }
        else if (!preview && (overlay.Active || inputs))
        {
            area = target.Find(now,overlay.Route?.Elevation != null);
            if (target.Exclusive && !warnedFullscreen)
            {
                warnedFullscreen = true;
                Feedback("Game overlays need Borderless or Windowed mode.");
            }
        }
        UpdateStrip(inputs && !test && !area.IsEmpty);
        var cards = overlay.Compose(area,now,target.Fov);
        foreach (var (layer,window) in surfaces)
            if (!cards.Any(c=>c.Layer == layer)) window.Hide();
        foreach (var card in cards)
        {
            if (!surfaces.TryGetValue(card.Layer,out var window)) surfaces[card.Layer] = window = new();
            try
            {
                if (window.Present(card)) continue;
            }
            catch (System.Runtime.InteropServices.ExternalException ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
            window.Hide();
            OverlayStatus.Text = Appearance.Translate("Windows could not show the overlay. Check desktop composition and capture protection.");
        }
        var interval = TimeSpan.FromMilliseconds(cards.Count == 0 ? 150 : 33);
        if (overlayTimer.Interval != interval) overlayTimer.Interval = interval;
    }

    private void StopOverlays()
    {
        overlayTimer.Stop();
        StopSpot();
        foreach (var window in surfaces.Values) window.Dispose();
        surfaces.Clear();
    }
}
