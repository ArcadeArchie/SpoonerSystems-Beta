using System.Net;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class MissionTests : DashboardTest
{
    protected override bool ReplayLog => true;
    protected override void SeedData()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Live, "Data", "Localization", "fixture"));
        File.WriteAllText(Path.Combine(folder.FullName, "global.ini"),
            "mobiglas_ui_missionevent_activated=Auftrag angenommen: %s\n" +
            "mobiglas_ui_objectiveevent_activated=Neues Ziel: %s\n");
    }

    [Fact]
    public async Task Language_pack_notifications_keep_localized_text_and_expand_item_rewards()
    {
        Append("""
            <2026-01-21T11:22:30Z> Added notification "Auftrag angenommen: Flug nach Köln: " [1] to queue. MissionId: [MID]
            <2026-01-21T11:22:31Z> Added notification "Neues Ziel: Fracht übernehmen: " [2] to queue. MissionId: [MID] ObjectiveId: [pickup1]
            Creating objective marker: missionId [MID], generator name [Covalex_HaulCargo], contract [HaulCargo], contractDefinitionId[31f004c2-9b77-4a0f-a500-89f89b606a96], objectiveId [pickup1]
            """);
        var card = Cards(await WaitForState(s => Cards(s).GetArrayLength() > 0))[0];
        Assert.Equal("Flug nach Köln", card.GetProperty("title").GetString());
        AssertJson("""["Fracht übernehmen"]""", card.GetProperty("objectives"));
        AssertJson("""["Parallax Rifle Battery (80 Cap)",20]""", card.GetProperty("pays").GetProperty("items")[1]);
    }
    private const string Mid = "11111111-2222-3333-4444-555555555555";
    private const string Second = "22222222-2222-3333-4444-555555555555";
    private string PathName => Path.Combine(Live, "Game.log");

    private void Append(string lines) => File.AppendAllText(PathName, lines.Replace("MID", Mid).Replace("SECOND", Second) + "\n");

    private static JsonElement Cards(JsonElement s) => s.GetProperty("helper").GetProperty("missions");

    [Fact]
    public async Task Replaced_log_resets_the_session_but_recalls_steps_for_the_same_contract_definition()
    {
        Append("""
            <2026-01-21T11:22:30Z> Added notification "Contract Accepted: Old Cargo: " [1] to queue. MissionId: [MID]
            <2026-01-21T11:22:31Z> Added notification "New Objective: Load cargo: " [2] to queue. MissionId: [MID] ObjectiveId: [pickup1]
            Creating objective marker: missionId [MID], generator name [Covalex_HaulCargo], contract [HaulCargo], contractDefinitionId[1464ed09-2099-4102-8672-25f764e278d2], objectiveId [pickup1]
            """);
        await WaitForState(s => Cards(s).GetArrayLength() == 1);
        File.WriteAllText(PathName, """
            <2026-01-25T10:00:00Z> Added notification "Contract Accepted: New Cargo: " [1] to queue. MissionId: [SECOND]
            Creating objective marker: missionId [SECOND], generator name [Covalex_HaulCargo], contract [HaulCargo], contractDefinitionId[1464ed09-2099-4102-8672-25f764e278d2], objectiveId [pickup1]
            """.Replace("SECOND", Second) + new string(' ', 250) + "\n");
        var state = await WaitForState(s => Cards(s).GetArrayLength() == 1 && Cards(s)[0].GetProperty("mid").GetString() == Second);
        var card = Cards(state)[0];
        Assert.Equal("New Cargo", card.GetProperty("title").GetString());
        Assert.Equal("11:22 UTC", card.GetProperty("recalled").GetString());
        AssertJson("""["Load cargo"]""", card.GetProperty("objectives"));
    }

    [Fact]
    public async Task Contract_card_has_objective_map_pin_and_reward_and_can_be_hidden_and_restored()
    {
        Append("""
            <2026-01-21T11:22:30.000Z> <SHUDEvent_OnNotification> Added notification "Contract Accepted: <EM4>Test Cargo</EM4>: " [1] to queue. MissionId: [MID] ObjectiveId: []
            <2026-01-21T11:22:31.000Z> <SHUDEvent_OnNotification> Added notification "New Objective: Load cargo: " [2] to queue. MissionId: [MID] ObjectiveId: [pickup1]
            Planet 'OOC_Stanton_2b' (entity 123)
            Creating objective marker: missionId [MID], generator name [Covalex_HaulCargo], contract [HaulCargo], contractDefinitionId[1464ed09-2099-4102-8672-25f764e278d2], objectiveId [pickup1], zoneHostId [123], position [x: 150000, y: -250000, z: 300000]
            """);
        var first = await WaitForState(s => Cards(s).GetArrayLength() == 1);
        var card = Cards(first)[0];
        Assert.Equal(Mid, card.GetProperty("mid").GetString());
        Assert.Equal("Test Cargo", card.GetProperty("title").GetString());
        Assert.Equal("11:22", card.GetProperty("accepted").GetString());
        Assert.Equal("Covalex Shipping", card.GetProperty("giver").GetString());
        Assert.Equal("HAULING", card.GetProperty("category").GetString());
        AssertJson("""{"aff":[100]}""", card.GetProperty("pays"));
        AssertJson("""["Load cargo"]""", card.GetProperty("objectives"));
        AssertJson("""[{"b":"Stanton2b","km":[150,-250,300],"do":"pick","o":"pickup1","say":"Load cargo"}]""", card.GetProperty("pins"));

        await Post("contracts/remove", "{}", HttpStatusCode.BadRequest);
        AssertJson("""{"ok":true,"removed":1}""", await Post("contracts/remove", $$"""{"mid":"{{Mid}}"}"""));
        AssertJson("[]", Cards(await Get("state")));
        await RestartAsync();
        var hidden = await WaitForState(s => s.GetProperty("helper").TryGetProperty("removed", out var r) && r.GetProperty("n").GetInt32() == 1);
        AssertJson("[]", Cards(hidden));
        AssertJson("""{"ok":true,"removed":0}""", await Post("contracts/remove", """{"back":true}"""));
        AssertJson(card.GetRawText(), Cards(await Get("state"))[0]);
    }

    [Fact]
    public async Task Completed_objectives_and_ended_missions_do_not_leak_into_other_contracts()
    {
        Append("""
            Added notification "Contract Accepted: Job One: " [1] to queue. MissionId: [MID]
            Added notification "Contract Accepted: Claim #41: Gladius Salvage Rights: " [2] to queue. MissionId: [SECOND]
            Added notification "New Objective: Collect: " [1] to queue. MissionId: [MID] ObjectiveId: [o1]
            Added notification "New Objective: Deliver: " [1] to queue. MissionId: [MID] ObjectiveId: [o2]
            Added notification "Objective Complete: Collect: " [1] to queue. MissionId: [MID] ObjectiveId: [o1]
            """);
        var first = Cards(await WaitForState(s => Cards(s).GetArrayLength() == 2));
        AssertJson("""["Deliver"]""", first[0].GetProperty("objectives"));
        AssertJson("""["Locate Claim #41","Salvage the Gladius"]""", first[1].GetProperty("objectives"));
        Assert.True(first[1].GetProperty("derived").GetBoolean());
        Append("""
            <EndMission> MissionId[MID]
            Added notification "New Objective: Late: " [1] to queue. MissionId: [MID] ObjectiveId: [o3]
            """);
        var state = await WaitForState(s => Cards(s).GetArrayLength() == 1);
        Assert.Equal(Second, Cards(state)[0].GetProperty("mid").GetString());
        Assert.Equal(Mid, state.GetProperty("helper").GetProperty("ended")[0].GetString());
    }

    [Fact]
    public async Task Split_notifications_progress_templates_and_hidden_objectives()
    {
        Append("""
            <SHUDEvent_OnNotification> Added notification "Contract Accepted: Cargo
            : " [1] to queue. MissionId: [MID]
            <CMissionLogEntry::UpdateActiveObjective> Objective updated id=deliver, flags=ShowProgress, [Text=Unload containers]
            <ObjectiveUpserted> mission_id MID - objective_id deliver - MISSION_OBJECTIVE_STATE_INPROGRESS
            <CMissionLogEntry::UpdateActiveObjective> Objective updated id=secret, flags=ShowProgress, hidden=1, [Text=Hidden]
            <ObjectiveUpserted> mission_id MID - objective_id secret - MISSION_OBJECTIVE_STATE_INPROGRESS
            """);
        var first = Cards(await WaitForState(s => Cards(s).GetArrayLength() == 1))[0];
        Assert.Equal("Cargo", first.GetProperty("title").GetString());
        Assert.Equal("Unload containers  ·  % shows on the game HUD only",
            Assert.Single(first.GetProperty("objectives").EnumerateArray()).GetString());
    }
}
