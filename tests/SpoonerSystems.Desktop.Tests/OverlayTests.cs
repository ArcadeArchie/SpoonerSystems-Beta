using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Headless;
using SpoonerSystems.Desktop.Scanning;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    private static Overlays OverlayFixture()
    {
        var hud = new Overlays
        {
            Options = new() { Inputs = true },
            Inputs = new(.4,.8,-.25,.25,-.6,.15,true),
            Route = new(new("MARKER   /   DAYMAR","South ridge","1.8 km   ·   062°   ·   Right 25°",Angle:25), -12)
        };
        hud.Show(Layer.Notice,new("REFINERY   /   READY","Levski","1 order ready for collection",Accent:0x72e7ae),6000,at:0);
        hud.Show(Layer.Scan,new("MINING SCAN   /   9,555 RS","Stileron","3 rocks   ·   Legendary",Accent:0xffbc68),6000,at:0);
        return hud;
    }
    private static readonly Rectangle GameArea = new(-1920,70,1920,1080);

    [Fact]
    public void Overlay_service_reminder_waits_for_atc_or_a_stop_in_armistice()
    {
        var state = new ServiceReminder();
        bool Tick(long time,bool landed,long contact = 0,bool safe = false) => state.Update(new(
            Live:new(new(null,null,null,null,Armistice:safe),new("Ship","MISC_Prospector",null,null,null,
                new(0,null,null,0,0,null,null,null,landed),null,Type:"spaceship"),null),AtcAt:contact),time);
        Assert.False(Tick(1000,true,900));
        Assert.False(Tick(1010,false));
        Assert.False(Tick(1020,true,safe:true));
        Assert.False(Tick(1023,false));
        Assert.False(Tick(1030,true));
        Assert.True(Tick(1031,true,1030));
        Assert.False(Tick(1033,true,1032));
        Assert.False(Tick(1040,false));
        Assert.False(Tick(1050,true));
        Assert.True(Tick(1056,false));
        Assert.False(Tick(1057,false));
    }

    [Fact]
    public async Task Overlay_bridge_forwards_local_notifications_and_rejects_foreign_origins()
    {
        var temp = Directory.CreateTempSubdirectory("SpoonerOverlayServer-");
        string[] names = ["SPOONER_TEST_ROOT","SPOONER_TEST_LOG","SPOONER_TEST_TELEMETRY_PORT","SPOONER_TEST_SOCIAL_PORT"];
        var original = names.ToDictionary(x=>x,Environment.GetEnvironmentVariable);
        var host = new DesktopHost();
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(temp.FullName,"app","app-js"));
            var source = Path.Combine(DashboardServer.DistributionDirectory,"app","app-js","friends.js");
            File.Copy(source,Path.Combine(dir.FullName,"friends.js"));
            foreach (var name in names) Environment.SetEnvironmentVariable(name,null);
            Environment.SetEnvironmentVariable("SPOONER_TEST_ROOT",temp.FullName);
            var messages = new List<JsonElement>();
            host.Notification += messages.Add;
            using var client = new HttpClient { BaseAddress = await host.StartAsync() };
            string module = await client.GetStringAsync("app-js/friends.js");
            Assert.Contains("spoonerNotice({type:\"overlay\"",module);
            Assert.Contains("spoonerNotice({type:\"overlay-done\"",module);
            Assert.Contains("fetch('/api/desktop/overlay'",module);
            const string sample = """{"type":"overlay","id":"one","title":"Invite","name":"Sample"}""";
            async Task<HttpStatusCode> Send()
            {
                using var result = await client.PostAsync("api/desktop/overlay",new StringContent(sample,Encoding.UTF8,"application/json"));
                return result.StatusCode;
            }
            Assert.Equal(HttpStatusCode.NoContent,await Send());
            client.DefaultRequestHeaders.Add("Origin","https://unrelated.invalid");
            Assert.Equal(HttpStatusCode.Forbidden,await Send());
            Assert.Equal("one",Assert.Single(messages).Str("id"));
        }
        finally
        {
            await host.DisposeAsync();
            foreach (var item in original) Environment.SetEnvironmentVariable(item.Key,item.Value);
            temp.Delete(true);
        }
    }

    [Fact]
    public void Overlay_cards_stack_clip_and_expire_on_a_secondary_monitor()
    {
        var hud = OverlayFixture();
        var cards = hud.Compose(GameArea,300);
        Assert.Equal(5,cards.Count);
        using var sample = new Bitmap(1920,1080);
        using var g = Graphics.FromImage(sample);
        g.Clear(Color.FromArgb(46,57,65));
        foreach (var card in cards)
        {
            Assert.True(GameArea.Contains(card.Bounds));
            Assert.DoesNotContain(cards,other=>other != card && card.Bounds.IntersectsWith(other.Bounds));
            using var face = OverlaySurface.Render(card);
            Assert.Equal(card.Bounds.Size,face.Size);
            g.DrawImageUnscaled(face,card.Bounds.X-GameArea.X,card.Bounds.Y-GameArea.Y);
        }
        if (Environment.GetEnvironmentVariable("SPOONER_TEST_SCREENSHOTS") is { Length: >0 } dir)
            sample.Save(Path.Combine(dir,"overlays.png"),ImageFormat.Png);
        hud.Route = null; hud.Inputs = null;
        Assert.Empty(hud.Compose(GameArea,6100));
        hud.Options = new() { ScanX = 0, ScanY = 100, ScanSize = 2 };
        hud.Show(Layer.Scan,new("SCAN","Ore","Detail"),2500,at:7000);
        Assert.Empty(hud.Compose(Rectangle.Empty,7300));
        var scan = Assert.Single(hud.Compose(GameArea,7400));
        Assert.Equal(GameArea.Left,scan.Bounds.Left);
        Assert.Equal(GameArea.Bottom,scan.Bounds.Bottom);
        Assert.Equal(255,scan.Opacity);
        Assert.True(Assert.Single(hud.Compose(GameArea,9450)).Opacity < 100);
        Assert.Empty(hud.Compose(GameArea,9500));
    }

    [Fact]
    public void Overlay_guidance_handles_heading_wrap_camera_projection_and_missing_fixes()
    {
        var here = new Site("fix","Position","fix","stanton","Stanton1",new(1000,0,0));
        var target = new Site("mark:x","North ridge","marker","stanton","Stanton1",new(1000,0,3));
        var flight = new Flight(0,null,null,null,355,null,null,null,false);
        var guide = Guidance.From(here,target,flight,1000,true)!;
        Assert.Equal(5,guide.Card.Angle);
        var centre = GameArea.Left + GameArea.Width/2;
        Assert.True(guide.Project(GameArea,90)!.Value.X > centre);
        Assert.True(guide.Project(GameArea,60)!.Value.X > guide.Project(GameArea,90)!.Value.X);
        Assert.Null(Guidance.From(here,target,flight with { Heading=180 },1000,true)!.Project(GameArea,90));
        Assert.Null(Guidance.From(here,target,flight,1000,false)!.Project(GameArea,90));
        Assert.Null(Guidance.From(here,target,null,1000,true)!.Project(GameArea,90));
        Assert.Null(Guidance.From(null,target,flight,1000,true));
        var first = PosReader.Parse(["Zone: SolarSystem Pos: 12345.000k 23456.123k 8765.000m",
            "Zone: Stanton_1 Pos: 1000.000k -1.300k 0.000m"]);
        Assert.Null(PosReader.Settle([first]));
        var fix = PosReader.Settle([first,first]);
        Assert.Equal("Stanton1",fix.local.name);
        Assert.Equal(-1300,fix.local.m[1]);
    }

    [Fact]
    public void Overlay_input_strip_matches_products_inversion_and_held_bindings()
    {
        static DesktopBinding Bind(string id,string slot,string input) =>
            new("v_"+id,"spaceship_movement","","",null,false,[],[],Inputs:new() { [slot]=input });
        var build = new DesktopBuild("LIVE",null,0,false,null,
            [Bind("strafe_forward","kb1","w"), Bind("pitch","js2","y"),Bind("afterburner","js1","button1"),
             Bind("strafe_right","kb1","d"),Bind("strafe_left","kb1","a"),Bind("yaw","gp1","thumbrx"),
             Bind("strafe_lateral","gp1","shoulderl+thumbrx")],
            Devices:new() { ["js1"]=new("1234",[]),["js2"]=new("ABCD",["flight_move_pitch"]) });
        var strip = new InputBindings(build);
        var inputs = strip.Read([new("HID  1111:1234  ·  8",false,new() { ["y"]=.7 },["button1"],"1234"),
            new("HID  1111:abcd  ·  9",false,new() { ["y"]=.4 },[],"abcd"),
            new("XInput 1",true,new() { ["thumbrx"]=.5 },[])],key => key is "w" or "d" or "a");
        Assert.Equal(new FlightInputs(0,1,0,-.4,.5,0,true),inputs);
        var stick = new ControllerSample("HID",false,new() { ["y"]=.1 },[],"ABCD");
        var centres = InputBindings.Centres([stick]);
        Assert.Equal(0,strip.Read([stick],_=>false,centres).Pitch);
        stick.Axes["y"] = .55;
        Assert.Equal(-.5,strip.Read([stick],_=>false,centres).Pitch);
        var shifted = strip.Read([new("XInput 1",true,new() { ["thumbrx"]=.5 },["shoulderl"])],_=>false);
        Assert.Equal(0,shifted.Yaw);
        Assert.Equal(.5,shifted.Side);
    }

    [Fact]
    public async Task Overlay_settings_save_and_live_alerts_clear_without_a_game()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerOverlays-");
        try
        {
            await session.Dispatch(async () =>
            {
                var window = new MainWindow(Path.Combine(temp.FullName,"desktop.json"));
                window.Show();
                try
                {
                    window.SystemsPage.IsSelected = true;
                    window.Height = 1050;
                    window.Width = 1050;
                    window.ShowInputs.IsChecked = true;
                    window.ShowService.IsChecked = true;
                    window.ScanAcross.Value = 71;
                    window.ScanSize.SelectedIndex = 2;
                    var state = window.ReadDesk<OverlayOptions>("overlays");
                    Assert.True(state.Inputs);
                    Assert.Equal(71,state.ScanX);
                    Assert.Equal(2,state.ScanSize);
                    Assert.False(state.Spot);
                    Render(window,"overlay-settings");
                    var flight = new Flight(50,null,null,0,0,null,null,null,false);
                    Snapshot Frame(bool landed) => new(Live:new(null,new("Ship","MISC_Prospector",null,null,null,
                        flight with { Landed=landed },null,Type:"spaceship"),null),
                        AtcAt:landed ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : null);
                    window.ShowSnapshot(Frame(false));
                    window.ShowSnapshot(Frame(true));
                    window.ScanNotice(3170,ScanZone.Anywhere);
                    List<Placard> Cards() => window.overlay.Compose(GameArea,Environment.TickCount64+200);
                    Assert.Contains(Cards(),c=>c.Card.Label.Contains("SERVICES"));
                    Assert.Contains(Cards(),c=>c.Layer == Layer.Scan);
                    window.ClearScanNotice();
                    window.RefineryNotice([new(Guid.NewGuid(),RefineryStation.Known[0],"Iron","","",1,2)]);
                    Assert.Contains("REFINERY",Assert.Single(Cards()).Card.Label);
                    window.ReceiveNotification(JsonSerializer.SerializeToElement(new { type="overlay",kind="medical",id="xx",title="Beacon",name="Pilot" }));
                    await Until(()=>Cards().Any(c=>c.Card.Title=="Pilot"));
                    window.ReceiveNotification(JsonSerializer.SerializeToElement(new { type="overlay-done",id="xx" }));
                    await Until(()=>Cards().Count==0);
                }
                finally { window.Close(); }
                return true;
            },CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window,int index);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint window,out uint mode);

    [Fact]
    public void Overlay_native_surface_is_nonactivating_transparent_and_releases_the_window()
    {
        if (!Environment.UserInteractive || Environment.GetEnvironmentVariable("SPOONER_TEST_OVERLAY_WINDOWS") != "1") return;
        var card = OverlayFixture().Compose(new(-25000,-25000,1280,720),100)[0];
        var foreground = GetForegroundWindow();
        nint handle;
        using (var surface = new OverlaySurface())
        {
            Assert.True(surface.Present(card));
            handle = surface.Handle;
            Assert.True(IsWindowVisible(handle));
            Assert.Equal(0x080800A8,GetWindowLongW(handle,-20)&0x080800A8);
            Assert.True(GetWindowDisplayAffinity(handle,out var mode));
            Assert.Equal(0x11u,mode);
            Assert.Equal(foreground,GetForegroundWindow());
            surface.Hide();
            Assert.False(IsWindowVisible(handle));
            Assert.True(surface.Present(card with { Opacity=80 }));
        }
        Assert.False(IsWindow(handle));
    }
}
