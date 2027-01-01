using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Appearance_uses_bundled_dictionaries_and_rejects_bad_settings()
    {
        var root = SpoonerSystems.Server.DashboardServer.DistributionDirectory;
        foreach (var language in Appearance.Languages.Skip(1))
            Assert.False(string.IsNullOrEmpty(Appearance.Words(root,language)["Flight"]));
        Assert.Equal("FLUG",Appearance.Words(root,"de")["flight"]);
        Assert.Equal("ПОЛЁТ",Appearance.Words(root,"ru")["flight"]);
        var invalid = new Appearance("red","", "unknown",0,"../file").Normalize();
        Assert.Equal(new Appearance(Opacity:45),invalid);
        var valid = new Appearance("#FF6600","#010203","Arial",80,"it");
        Assert.Equal(valid,JsonSerializer.Deserialize<Appearance>(JsonSerializer.Serialize(valid)));
    }

    [Theory]
    [InlineData("Lorville")]
    [InlineData("Area18")]
    [InlineData("ARC-L1")]
    [InlineData("Levski")]
    public void Shared_marker_preserves_coordinates_and_rejects_bad_checksum(string place)
    {
        var site = At(place);
        var code = MarkerCode.Encode(site, Epoch, "Mine 🛸", "Return here")!;
        Assert.StartsWith("SPOON-", code);
        var point = MarkerCode.Decode("Meet here " + code)!;
        Assert.True(point.Convert()!.DistanceTo(site, Epoch + 3600) < .001);
        Assert.Null(MarkerCode.Decode(code[..10] + (code[10] == 'A' ? "B" : "A") + code[11..]));
        if (site.Local) Assert.NotEmpty(MarkerCode.Sun(site, Epoch));
    }

    private static Live Frame(string json) => JsonSerializer.Deserialize<Live>(json,Json)!;

    [Fact]
    public async Task Legacy_import_filters_preferences_and_keeps_existing_saves()
    {
        var old = JsonSerializer.Deserialize<JsonElement>("""
            {"voice":"../file","voiceWas":"daniel","lowFly":true,"voiceOff":{"radar":true,"other":true},"token":"private"}
            """);
        var prefs = DesktopSettings.LegacyVoice(old,["daniel"])!;
        Assert.False(prefs.Enabled);
        Assert.True(prefs.LowFly);
        Assert.Equal("daniel",prefs.Pack);
        Assert.Equal(["radar"],prefs.Muted);
        Assert.DoesNotContain("private",JsonSerializer.Serialize(prefs));
        var temp = Directory.CreateTempSubdirectory("LegacyImport-");
        var original = Environment.GetEnvironmentVariable("SPOONER_TEST_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("SPOONER_TEST_ROOT",temp.FullName);
            await using var host = new DesktopHost();
            using var api = new HttpClient { BaseAddress = await host.StartAsync() };
            async Task<bool> Import(string name,object data)
            {
                var res = await api.PostAsJsonAsync("api/desktop/import",new {name,data});
                return (await res.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()).GetProperty("imported").GetBoolean();
            }
            Assert.True(await Import("markers",new { k="old",marks=new[]{SavedPoint.Create(At("Lorville"),Epoch,"Base","")} }));
            Assert.False(await Import("markers",new { marks=Array.Empty<object>() }));
            var list = await api.GetFromJsonAsync<JsonElement>("api/marks");
            Assert.NotEqual("old",list.Str("k"));
            Assert.Equal("Base",list.Rows("marks").Single().Str("name"));
            Assert.True(await Import("wheel-used",new { ship=new { v_lights=new {n=3} } }));
            Assert.True(await Import("blueprints-kept",new { hunt=new[]{"a"},token="private" }));
            Assert.DoesNotContain("private",await api.GetStringAsync("api/bpkeep"));
            Assert.Equal(HttpStatusCode.BadRequest,(await api.PostAsJsonAsync("api/desktop/import",new {name="config",data=old})).StatusCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SPOONER_TEST_ROOT",original);
            temp.Delete(true);
        }
    }

    [Fact]
    public void Navigation_ignores_other_shards_and_expired_reports_and_uses_matching_voice()
    {
        var spot=At("Lorville");
        var shard=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("my-shard"u8))[..10];
        var data=JsonSerializer.SerializeToElement(new {list=new object[]
        {
            new {s=shard,a=spot.Id,what="pirates",left=90},
            new {s=shard,a=spot.Id,what="pvp",left=0},
            new {s=shard,a=spot.Id,what="net",q=true},
            new {s=shard,a=spot.Id,what="trap",ago=650},
            new {s="other",a=spot.Id,what="camp",left=90}
        }});
        Assert.Empty(NavigationView.ForShard(data,null,Epoch));
        Assert.Empty(NavigationView.ForShard(data,"elsewhere",Epoch));
        var report=Assert.Single(NavigationView.ForShard(data,"my-shard",Epoch));
        Assert.Equal(Epoch+90,report.Until);
        Assert.True(report.Near(spot,Epoch));
        Assert.False(report.Near(At("Area18"),Epoch));
        var voice=new VoiceAlerts();
        voice.Danger(42,report.Kind,true);
        Assert.Equal("danger-pirates-near",voice.DangerClip);
        Assert.True(File.Exists(VoicePlayer.Clip(new(),"danger",voice.DangerClip)));
    }

    [Fact]
    public void Landing_projection_uses_fresh_descending_flight_only()
    {
        var live = Frame("""{"vehicle":{"flight":{"radarAlt":18,"vsi":-6,"gear":"up"}}}""");
        var f = live.Vehicle!.Flight!;
        Readings Display(Flight flight) => new(new(Live:live with { Vehicle=live.Vehicle with {Flight=flight} }));
        Assert.Equal(3d, Display(f).ClosingTime);
        Assert.Equal(Tone.Danger, Display(f).Instrument("landing").Tone);
        Assert.Equal(Tone.Caution, Display(f with {Vsi=-2}).ApproachTone);
        Assert.Null(Display(f with {RadarHeld=true}).ClosingTime);
        Assert.Null(Display(f with {Landed=true}).ClosingTime);
        Assert.Null(Display(f with {Vsi=3}).ClosingTime);
    }

    [Fact]
    public void Alert_priority_cooldowns_and_muting_are_independent()
    {
        var input = Frame("""{"actor":{"env":{"breathable":false},"vitals":{"oxygen":{"cur":40,"max":100}}},"vehicle":{"ann":{"misl":"major_flashing","radr":"major"},"health":0.2}}""");
        var options = new VoiceOptions { Enabled=true };
        var monitor = new VoiceAlerts();
        Assert.Equal("oxygen",monitor.Tick(input,options,10,false,null));
        Assert.Null(monitor.Tick(input,options,10.1,false,"oxygen"));
        Assert.Equal("incoming",monitor.Tick(input,options,11,false,null));
        Assert.Equal("hull",monitor.Tick(input,options,12,false,null));
        Assert.Null(monitor.Tick(input,options,13,false,null));
        Assert.Equal("oxygen",monitor.Tick(input,options,14,false,"incoming"));
        options.Muted.Add("oxygen");
        Assert.Equal("incoming",monitor.Tick(input,options,18,false,null));
        Assert.Null(monitor.Tick(null,options,19,false,null));
        Assert.Equal("incoming",monitor.Tick(input,options,20,false,null));
        options.Enabled=false;
        Assert.Null(monitor.Tick(input,options,50,false,null));
    }

    [Fact]
    public void Terrain_uses_closing_time_and_suppresses_braking_and_low_flying()
    {
        var options = new VoiceOptions {Enabled=true};
        var a = new VoiceAlerts();
        Live Fly(int radar,int descent) => Frame($$"""{"vehicle":{"type":"spaceship","flight":{"speed":90,"radarAlt":{{radar}},"vsi":{{-descent}} } } }""");
        Assert.Equal("terrain",a.Tick(Fly(190,20),options,10,false,null));
        Assert.Equal("pull",a.Tick(Fly(50,20),options,11,false,"terrain"));
        options.LowFly=true;
        Assert.Null(a.Tick(Fly(25,20),options,15,false,null));
        options.LowFly=false;
        a.Tick(Fly(500,60),options,20,false,null);
        Assert.Null(a.Tick(Fly(80,30),options,20.2,false,null));
    }

    [Fact]
    public void Shields_must_be_charged_on_the_same_ship_before_a_loss_alert()
    {
        var monitor = new VoiceAlerts();
        var opts = new VoiceOptions {Enabled=true};
        var low = Frame("""{"vehicle":{"name":"A","type":"spaceship","mode":"scm","shields":{"level":0}}}""");
        var full = low with {Vehicle=low.Vehicle! with {Shields=new(100,null)}};
        Assert.Null(monitor.Tick(low,opts,10,false,null));
        Assert.Null(monitor.Tick(full,opts,11,false,null));
        Assert.Equal("shields",monitor.Tick(low,opts,12,false,null));
        Assert.Null(monitor.Tick(low with {Vehicle=low.Vehicle! with {Name="B"}},opts,35,false,null));
    }

    [Fact]
    public void Cockpit_choice_ignores_regular_displays_and_handles_negative_origins()
    {
        Assert.Equal(-1, DesktopWindows.Preferred([new(0,0,1920,1080)]));
        Assert.Equal(1, DesktopWindows.Preferred([new(0,0,1920,1080),new(-2560,0,2560,720)]));
    }

    [Fact]
    public async Task Native_settings_are_reachable_at_minimum_width_and_remember_preferences()
    {
        using var session=HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp=Directory.CreateTempSubdirectory("SpoonerPreferences-");
        try
        {
            await session.Dispatch(() =>
            {
                string path=Path.Combine(temp.FullName,"desktop.json");
                var w=new MainWindow(path);
                w.Show();
                try
                {
                    w.Width=w.MinWidth;
                    w.Preferences.StartWizard();
                    foreach(var b in w.SettingsMenu.Children.OfType<Button>())
                    {
                        Click(b);
                        Render(w,"settings-"+b.Content);
                        Assert.True(w.SystemsPage.IsSelected);
                        Assert.True(w.SettingsBody.IsVisible || w.ConnectionSettings.IsVisible);
                    }
                    w.Preferences.Select("Display");
                    var option = w.SettingsBody.GetVisualDescendants().OfType<CheckBox>().First(c=>c.Content?.ToString()=="Trade");
                    option.IsChecked=false;
                    Assert.False(w.TradePage.IsVisible);
                    w.Preferences.ToggleVoice();
                }
                finally { w.Close(); }
                var next = new MainWindow(path);
                next.Show();
                try
                {
                    Assert.True(next.Preferences.Voice.Enabled);
                    Assert.False(next.TradePage.IsVisible);
                }
                finally { next.Close(); }
            },CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task Remote_keyboard_does_not_repeat_the_server_rpc_or_use_local_focus_transfer()
    {
        using var http = new HttpClient(new TestApi(path=>path switch {
            "/api/telemetry/link"=>new {host="localhost"},
            "/api/desktop/binds"=>new[]{Build},
            _=>throw new InvalidOperationException(path)
        })) {BaseAddress=new("http://127.0.0.1/")};
        var calls=0;
        var input = new GameInput(http,(_,_,_)=>throw new InvalidOperationException(),(exe,keys,hold)=>
        {
            Assert.Equal(600,hold);
            Assert.Equal([0x11d,0x26],keys);
            calls++;
            return null;
        });
        Assert.NotNull(await input.Forward("v_self_destruct",100,default));
        Assert.Null(await input.Forward("v_lights",5000,default));
        Assert.Equal(1,calls);
    }

    private sealed class SocialFixture : HttpMessageHandler
    {
        internal readonly List<string> Calls=[];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)
        {
            var path=req.RequestUri!.AbsolutePath;
            Calls.Add(path);
            if (req.Method==HttpMethod.Get)
            {
                var msg=path=="/friends/inbox" ? """{"type":"request","from":"example"}""" : """{"members":[{"id":"me"}],"leader":"me"}""";
                return new(HttpStatusCode.OK) { Content = new StringContent("data: "+msg+"\n\n",Encoding.UTF8,"text/event-stream") };
            }
            var doc=await req.Content!.ReadFromJsonAsync<JsonElement>(cancel);
            if(path=="/party/ABC-123/join") Assert.Empty(doc.Field("state").EnumerateObject());
            if(path=="/party/ABC-123/state") Assert.Equal("Vulture",doc.Field("state").Str("ship"));
            if(path=="/friends/request") Assert.Equal("mock",doc.Str("token"));
            if(path=="/friends/helped") Assert.Equal("none",doc.Str("how"));
            return new(HttpStatusCode.OK) {Content=JsonContent.Create(path switch
            {
                "/friends/hello" => (object)new {fid="local",token="mock",code="FRIEND01"},
                "/party/ABC-123/join" => new {code="ABC-123",id="me",key="test"},
                "/auth/start" => new {url="https://discord.com/oauth2/authorize",poll="test",state="test",code="1234"},
                "/auth/poll" => new {token="fake-session",account=new {name="Test"}},
                _=>new {ok=true}
            })};
        }
    }

    [Fact]
    public async Task Social_connect_party_and_sign_in_use_only_the_fixture()
    {
        var profile=new SocialProfile();
        var fixture=new SocialFixture();
        using var service=new SocialClient(profile,()=>{},fixture);
        Assert.Empty(fixture.Calls);
        var msg=new TaskCompletionSource<JsonElement>();
        var members=new TaskCompletionSource<JsonElement>();
        service.Message+=m=>msg.TrySetResult(m);
        service.Members+=m=>{if(m.ValueKind==JsonValueKind.Object)members.TrySetResult(m);};
        await service.Connect();
        Assert.Equal("request",(await msg.Task.WaitAsync(TimeSpan.FromSeconds(2))).Str("type"));
        await service.Call("friends/request",new {toCode="FRIEND02"});
        await service.RateHelp("first",null);
        Assert.DoesNotContain("/friends/helped",fixture.Calls);
        await service.RateHelp("second","none");
        Assert.Single(fixture.Calls,path=>path=="/friends/helped");
        await service.Party("abc123");
        Assert.True(service.IsLeader(await members.Task.WaitAsync(TimeSpan.FromSeconds(2))));
        service.SharedState=new {ship="Vulture",loc=new[]{"Hurston"}};
        await service.PublishPartyState();
        Assert.Contains("/party/ABC-123/state",fixture.Calls);
        await service.PartyAction("leave");
        Assert.Null(service.PartyCode);
        Assert.Equal("{}",JsonSerializer.Serialize(service.SharedState));
        Assert.False(SocialClient.ValidAuthorizationUrl("https://discord.com.example.org/test"));
        if (OperatingSystem.IsWindows())
        {
            await service.SignIn("discord",(_,code)=>Assert.Equal("1234",code),default);
            Assert.NotNull(profile.Session);
            Assert.DoesNotContain("fake-session",JsonSerializer.Serialize(profile));
            await service.SignOut();
            Assert.Null(profile.Session);
        }
    }
}
