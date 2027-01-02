using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    private sealed class PartyFixture : HttpMessageHandler
    {
        internal readonly List<(string Path, JsonElement Body)> Calls = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancel)
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get)
            {
                var events = path == "/friends/inbox" ? "data: {\"type\":\"presence\",\"online\":[]}\n\n" :
                    """
                    data: {"private":true,"leader":"me","squads":["A"],"members":[{"id":"me","fid":"one","name":"Arrow","state":{"ship":"Vulture","model":"drak_vulture","hull":86,"faces":[67,48],"aboard":{"owner":"Pilot","ship":"Vulture"},"role":"pilot"}},{"id":"mate","name":"Wing","fid":"two","squad":"A","away":true,"state":{"aboard":{"owner":"Pilot","ship":"Vulture"},"role":"gunner"}}]}

                    event: say
                    data: {"from":"mate","k":5,"to":"me"}

                    """;
                return new(HttpStatusCode.OK) { Content = new StringContent(events, Encoding.UTF8, "text/event-stream") };
            }
            var body = await req.Content!.ReadFromJsonAsync<JsonElement>(cancel);
            Calls.Add((path, body));
            object reply = path switch
            {
                "/friends/hello" => new { fid = "one", token = "fixture", code = "FRIEND01" },
                "/party" or "/party/ABC-123/join" => new { code = "ABC-123", id = "me", key = "test" },
                "/org/opjoin" => new { code = "ABC-123" },
                "/org/who" => new { who = new { two = new { rel = "same" }, three = new { rel = "ally" } } },
                "/org/me" => new
                {
                    orgs = new[]{new {id="club",tag="FLY",name="Flyers",mine=new {can=new[]{"diplo"}},
                    dip=new {asks=new[]{new {id="other",tag="AAA",name="Allies"}}},
                    ops=new[]{new {id="night",title="Fly together",at=DateTimeOffset.UtcNow.AddMinutes(25).ToUnixTimeMilliseconds(),
                    dur=90,party=true,roles=new[]{new {name="Pilot",n=1}},rs=new[]{new {name="Wing",slot=0,st="yes",me=true}}}}}}
                },
                _ => new { ok = true }
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(reply) };
        }
    }

    [Fact]
    public void Party_telemetry_is_opt_in_and_normalizes_health()
    {
        var snapshot = new Snapshot(Live: Frame("""{"vehicle":{"name":"Vulture","health":0.74,"shields":{"level":70,"faces":[0.5,23]}}}"""),
            Aboard: new("Vulture", "Pilot"));
        Assert.Equal("{}", JsonSerializer.Serialize(SocialClient.State(snapshot, false, false)));
        Assert.Equal("""{"idle":true}""", JsonSerializer.Serialize(SocialClient.State(snapshot, false, true)));
        var state = JsonSerializer.SerializeToElement(SocialClient.State(snapshot, true, false));
        Assert.Equal(74, state.Field("hull").Num());
        Assert.Equal(50, state.Field("faces")[0].Num());
        Assert.Equal("Pilot", state.Field("aboard").Str("owner"));
    }

    [Fact]
    public async Task Party_client_handles_speech_squads_danger_and_operation_invitations()
    {
        var fixture = new PartyFixture();
        using var relay = new SocialClient(new() { Friends = new() { { "two", "Wing" }, { "three", "Ally" } } }, () => { }, fixture);
        var speech = new TaskCompletionSource<string>();
        relay.Speech += (from, index, to) => speech.TrySetResult(from + " " + index + " " + to);
        await relay.Connect();
        Assert.Equal(["two"], await relay.OrgFriends());
        await relay.OperationParty("club", "night", false);
        Assert.Equal("mate 5 me", await speech.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(relay.Private);
        Assert.True(relay.Leader);
        await relay.PartyCommand("squad-new");
        await relay.PartyCommand("squad-set", "mate", "A");
        await relay.PartyCommand("private", on: false);
        await relay.PartyCommand("say", "mate", message: 4);
        await Assert.ThrowsAsync<InvalidOperationException>(() => relay.PartyCommand("say", "mate", message: 3));
        await Assert.ThrowsAsync<InvalidOperationException>(() => relay.PartyCommand("squad-set", "mate", "Z"));
        await relay.AnswerDanger("spot", true);
        await relay.AnswerDanger("spot", false);
        Assert.Contains(fixture.Calls, x => x.Path == "/danger/yes" && x.Body.Str("rid") == "spot");
        Assert.Contains(fixture.Calls, x => x.Path == "/danger/no" && x.Body.Str("rid") == "spot");
        Assert.Contains(fixture.Calls, x => x.Path == "/org/opparty" && x.Body.Str("code") == "ABC-123");
        Assert.Contains(fixture.Calls, x => x.Path == "/party/ABC-123/act" && x.Body.Str("squad") == "A" && x.Body.Str("target") == "mate");
        await relay.PartyAction("leave");
        await relay.OperationParty("club", "night", true);
        Assert.Equal("ABC-123", relay.PartyCode);
        await relay.PartyAction("disband");
        Assert.Null(relay.PartyCode);
    }

    [Fact]
    public async Task Party_roster_shares_one_crew_display_and_org_controls_use_fixture()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch<bool>(async () =>
        {
            var fixture = new PartyFixture();
            var window = new MainWindow(null, fixture);
            window.Show();
            try
            {
                var settings = window.Preferences;
                IEnumerable<T> All<T>() => window.SettingsBody.GetLogicalDescendants().OfType<T>();
                Button Find(string name) => All<Button>().First(b => b.Content?.ToString() == name);
                settings.Select("Social");
                Click(Find("Connect"));
                await Until(() => settings.relay.Online);
                await settings.relay.Party(null);
                await Until(() => All<TextBlock>().Any(t => t.Text == "Hull 86%"));
                Assert.Single(All<HologramView>());
                Assert.Contains(All<TextBlock>(), t => t.Text == "Face 2 48%");
                Assert.Contains(All<TextBlock>(), t => t.Text?.Contains("Good job!") == true);
                Assert.True(window.Navigation.SendPartyPoint.IsEnabled);
                var inspector = All<Expander>().First(e => e.Header?.ToString()?.StartsWith("Inspect ship") == true);
                inspector.IsExpanded = true;
                window.UpdateLayout();
                await Until(() => All<HologramView>().Single().Canvas.Ready);
                inspector.BringIntoView();
                window.UpdateLayout();
                Render(window, "party");
                window.ShowSnapshot(new(Live: Frame("""{"game":{"shard":"my-shard"}}""")));
                ComboBox Choice(string name) => All<ComboBox>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == name);
                Choice("Beacon audience").SelectedIndex = 1;
                Click(Find("Send beacon"));
                await Until(() => fixture.Calls.Any(c => c.Path == "/friends/beacon"));
                Assert.Contains(fixture.Calls, c => c.Path == "/friends/beacon" && c.Body.Str("scope") == "org" && c.Body.Str("shard") == "my-shard");
                Choice("Group visibility").SelectedIndex = 2;
                Click(Find("Post group"));
                await Until(() => fixture.Calls.Any(c => c.Path == "/lfg/create"));
                Assert.Contains(fixture.Calls, c => c.Path == "/lfg/create" && c.Body.Str("vis") == "org" && c.Body.Field("to").ValueKind == JsonValueKind.Array);
                window.Navigation.OpenParty(At("Lorville"));
                window.Navigation.Mode.SelectedIndex = 3;
                Click(window.Navigation.SendPartyPoint);
                await Until(() => fixture.Calls.Any(c => c.Path == "/friends/marker"));
                var marker = fixture.Calls.Single(c => c.Path == "/friends/marker").Body;
                Assert.Equal("two", Assert.Single(marker.Rows("to")).GetString());
                Assert.NotNull(MarkerCode.Decode(marker.Str("code")));
                settings.Select("Orgs");
                Click(Find("My organizations"));
                await Until(() => All<Button>().Any(b => b.Content?.ToString() == "FLY   /   Flyers"));
                Click(Find("FLY   /   Flyers"));
                await Until(() => All<Button>().Any(b => b.Content?.ToString() == "Pilot · Standby"));
                Assert.NotNull(Find("Host now and invite attendees"));
                Click(Find("Accept alliance"));
                await Until(() => fixture.Calls.Any(c => c.Path == "/org/dip"));
                Assert.Contains(fixture.Calls, c => c.Path == "/org/dip" && c.Body.Str("other") == "other" && c.Body.Str("act") == "accept");
            }
            finally { window.Close(); }
            return true;
        }, CancellationToken.None);
    }
}
