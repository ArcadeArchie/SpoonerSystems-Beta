using System.Net;
using System.Text.Json;
using System.Xml.Linq;

namespace SpoonerSystems.Acceptance;

public class KeybindTests : DashboardTest
{
    private bool running;
    protected override bool ReplayLog => running;

    [Fact]
    public async Task Assignment_waits_for_shutdown_and_rechecks_the_file_after_restart()
    {
        running = true;
        await RestartAsync();
        var saved = (await User()).GetProperty("saved");
        var changes = new[] { new { map = "ship", action = "v_lights", kind = "kb", input = "f" } };
        var refused = await Change("set", new {build="LIVE",saved,changes}, HttpStatusCode.Conflict);
        Assert.Equal("game", refused.GetProperty("why").GetString());
        var original = File.ReadAllText(FileName);
        var result = await Send(new HttpRequestMessage(HttpMethod.Post, "binds/assign"));
        Assert.True(result.GetProperty("pending").GetBoolean());
        Assert.Equal(original, File.ReadAllText(FileName));
        File.WriteAllText(FileName, original.Replace("kb1_u", "kb1_rctrl+np_1"));
        running = false;
        await RestartAsync();
        for (int i = 0; i < 65 && (await Get("binds/assign")).GetProperty("pending").GetBoolean(); i++)
            await Task.Delay(200);
        var after = (await Get("binds")).GetProperty("LIVE");
        Assert.Equal("rctrl+np_2", after.GetProperty("v_flightready").GetProperty("keys").GetString());
        Assert.Equal("rctrl+np_1", after.GetProperty("v_lights").GetProperty("keys").GetString());
    }

    [Fact]
    public async Task Invalid_batch_is_atomic_and_clear_is_distinct_from_reset()
    {
        var original = File.ReadAllBytes(FileName);
        var saved = (await User()).GetProperty("saved");
        object Edit(string? input) => new { map = "ship", action = "v_lights", kind = "kb", input };
        await Change("set", new {build="LIVE",saved,changes=new[]{Edit("j"),Edit("not a key")}},HttpStatusCode.Conflict);
        Assert.Equal(original,File.ReadAllBytes(FileName));
        await Change("set", new {build="LIVE",saved,changes=new[]{Edit("")}});
        var cleared = (await Get("binds")).GetProperty("LIVE").GetProperty("v_lights");
        Assert.True(cleared.GetProperty("yours").GetBoolean());
        AssertJson("null",cleared.GetProperty("keys"));
        saved = (await User()).GetProperty("saved");
        await Change("set", new {build="LIVE",saved,changes=new[]{Edit(null)}});
        var reset = (await Get("binds")).GetProperty("LIVE").GetProperty("v_lights");
        Assert.False(reset.GetProperty("yours").GetBoolean());
        Assert.Equal("l",reset.GetProperty("keys").GetString());
        AssertJson("""["js1_button1"]""",reset.GetProperty("pads"));
    }

    private string FileName => Path.Combine(Live, "user", "client", "0", "Profiles", "default", "actionmaps.xml");
    private const string Custom = """
        <ActionMaps profileName="Shared Setup"><options instance="2" type="joystick" Product="Stick {ABC1}"/>
          <actionmap name="ship">
            <action name="v_lights"><rebind input="js2_button5" activationMode="hold"/><rebind input="kb1_y"/></action>
            <action name="unknown"><rebind input="kb1_q"/></action>
          </actionmap>
        </ActionMaps>
        """;

    protected override void SeedData()
    {
        var lists = Directory.CreateDirectory(Path.Combine(Data,"..","keybinds"));
        File.WriteAllText(Path.Combine(lists.FullName,"LIVE.json"), """
            {"groups":[{"id":"ship","actions":[
              {"id":"v_lights","label":"Lights","mode":"press","kb":"l"},
              {"id":"v_power_toggle","label":"Power","mode":"press","kb":"u"},
              {"id":"v_flightready","label":"Flight","mode":"press","kb":"-"},
              {"id":"other","label":"Other","mode":"hold","kb":"rctrl+np_0"}]}]}
            """);
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        File.WriteAllText(FileName, """
            <ActionMaps><ActionProfiles profileName="default">
              <options type="joystick" instance="1" Product="Real Stick"/>
              <actionmap name="ship">
                <action name="v_lights"><rebind input="kb1_u" activationMode="press"/><rebind input="js1_button1"/></action>
                <action name="other"><rebind input="mo1_mouse1"/></action>
              </actionmap></ActionProfiles></ActionMaps>
            """);
    }

    private async Task<JsonElement> User() => await Get("keybinds/user?build=LIVE");
    private Task<JsonElement> Change(string endpoint, object body, HttpStatusCode expected = HttpStatusCode.OK)
        => Post("keybinds/" + endpoint, JsonSerializer.Serialize(body), expected);

    [Fact]
    public async Task Edit_respects_device_mode_backup_and_stale_timestamp()
    {
        var user = await User();
        var changes = new[] { new { map = "ship", action = "v_lights", kind = "kb", input = "lctrl+l" } };
        var original = File.ReadAllText(FileName);
        var refused = await Change("set", new {build = "LIVE", saved = 1, changes}, HttpStatusCode.Conflict);
        Assert.Equal("changed", refused.GetProperty("why").GetString());
        Assert.Equal(original, File.ReadAllText(FileName));
        var result = await Change("set", new {build = "LIVE", saved = user.GetProperty("saved"), changes});
        var backup = Path.Combine(Data, "keybinds", "LIVE", "backups", result.GetProperty("backup").GetString()!);
        Assert.Equal(original, File.ReadAllText(backup));
        var binds = XDocument.Load(FileName).Descendants("rebind").ToArray();
        Assert.Contains(binds, b => (string?)b.Attribute("input") == "kb1_lctrl+l" && (string?)b.Attribute("activationMode") == "press");
        Assert.Contains(binds, b => (string?)b.Attribute("input") == "js1_button1");
        Assert.Contains(binds, b => (string?)b.Attribute("input") == "mo1_mouse1");
    }

    [Theory]
    [InlineData("add",true)]
    [InlineData("replace",false)]
    public async Task Profile_preview_install_and_import_filter_unknown_actions_and_remap_sticks(string mode, bool preserve)
    {
        var preview = await Change("profile", new {build="LIVE",xml=Custom});
        Assert.Equal(1, preview.GetProperty("unknown").GetInt32());
        Assert.Equal(2, preview.GetProperty("binds").GetInt32());
        var result = await Change("install", new {build="LIVE",xml=Custom});
        var file = result.GetProperty("file").GetString();
        Assert.Equal("layout_Shared_Setup_exported.xml",file);
        var saved = (await User()).GetProperty("saved");
        var imported = await Change("import", new {build="LIVE",file,mode,saved,swap=new Dictionary<string,int>{{"2",1}}});
        Assert.Equal(1, imported.GetProperty("took").GetInt32());
        Assert.Equal(1, imported.GetProperty("skipped").GetInt32());
        var xml = XDocument.Load(FileName);
        Assert.Contains(xml.Descendants("rebind"), r => (string?)r.Attribute("input") == "js1_button5");
        Assert.Equal(preserve, xml.Descendants("action").Any(a => (string?)a.Attribute("name") == "other"));
        Assert.DoesNotContain(xml.Descendants("action"), a => (string?)a.Attribute("name") == "unknown");
    }

    [Fact]
    public async Task Export_is_readable_and_refuses_implicit_overwrite_or_invalid_names()
    {
        var body = new {build="LIVE",name="Pilot"};
        var export = await Change("export",body);
        var file = export.GetProperty("file").GetString();
        Assert.Equal("layout_Pilot_exported.xml",file);
        Assert.Equal("Pilot",(await Change("profile",new {build="LIVE",file})).GetProperty("name").GetString());
        var again = await Change("export",body,HttpStatusCode.Conflict);
        Assert.Equal("exists",again.GetProperty("why").GetString());
        await Change("export",new {build="LIVE",name="../bad"},HttpStatusCode.Conflict);
        await Change("profile",new {build="LIVE",xml="<wrong/>"},HttpStatusCode.Conflict);
        await Change("profile",new {build="LIVE",file="../bad.xml"},HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Assignment_preview_resolves_conflicts_and_skips_taken_spares()
    {
        var original = File.ReadAllText(FileName);
        var binds = (await Get("binds")).GetProperty("LIVE");
        AssertJson("""["v_power_toggle"]""",binds.GetProperty("v_lights").GetProperty("clash"));
        AssertJson("""["js1_button1"]""",binds.GetProperty("v_lights").GetProperty("pads"));
        AssertJson("[]",binds.GetProperty("v_power_toggle").GetProperty("pads"));
        var plan = (await Get("binds/assign")).GetProperty("builds").GetProperty("LIVE").GetProperty("add");
        Assert.Equal("rctrl+np_1",plan.GetProperty("v_flightready").GetString());
        Assert.Equal(original, File.ReadAllText(FileName));
        var run = await Send(new HttpRequestMessage(HttpMethod.Post, "binds/assign"));
        Assert.True(run.GetProperty("builds").GetProperty("LIVE").GetProperty("written").GetBoolean());
        var after = (await Get("binds")).GetProperty("LIVE");
        AssertJson("[]",after.GetProperty("v_lights").GetProperty("clash"));
        Assert.Equal("rctrl+np_1",after.GetProperty("v_flightready").GetProperty("keys").GetString());
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(FileName)!, "actionmaps.before-spooner-*.xml"));
    }

    [Fact]
    public async Task Shared_profile_cannot_inject_xml_or_overwrite_an_installed_layout()
    {
        await Change("profile", new {build="LIVE",xml="""<!DOCTYPE ActionMaps [<!ENTITY x "test">]><ActionMaps/>"""},HttpStatusCode.Conflict);
        var source = new {build="LIVE",xml=Custom.Replace("kb1_y", "kb1_y!").Replace("activationMode=\"hold\"", "extra=\"bad\"")};
        var first = await Change("install",source);
        var second = await Change("install",source);
        Assert.Equal("layout_Shared_Setup_2_exported.xml",second.GetProperty("file").GetString());
        var file = Path.Combine(Live,"user","client","0","Controls","Mappings",first.GetProperty("file").GetString()!);
        var clean = File.ReadAllText(file);
        Assert.DoesNotContain("extra=",clean);
        Assert.DoesNotContain("kb1_y!",clean);
        Assert.Contains("js2_button5",clean);
    }
}
