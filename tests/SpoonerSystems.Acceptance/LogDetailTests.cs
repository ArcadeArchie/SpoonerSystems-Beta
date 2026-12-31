using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class LogDetailTests : DashboardTest
{
    protected override bool ReplayLog => true;
    private void Append(string lines) => File.AppendAllText(Path.Combine(Live, "Game.log"), lines + "\n");

    [Fact]
    public async Task Localized_jurisdiction_and_inventory_name_survive_another_location_update()
    {
        Append("""
            <Update Inventory Location> Player [TestPilot] is changing location. Location [123] -> [99999]. Pending
            <RequestLocationInventory> Player[TestPilot] requested inventory for Location[location_ht_a_001 (Aster Base)]
            Added notification "Betretene Jurisdiktion: Hurston: " [1] to queue.
            """);
        // The legacy reader can publish between lines of a single append.
        var first = await WaitForState(s => s.GetProperty("locAs").GetString() == "Aster Base" &&
            s.GetProperty("place").ValueKind == JsonValueKind.Object &&
            s.GetProperty("place").GetProperty("jurisdiction").ValueKind == JsonValueKind.String);
        Assert.Equal("Hurston", first.GetProperty("place").GetProperty("jurisdiction").GetString());
        Assert.Equal(99999, first.GetProperty("loc").GetInt64());
        Append("<Update Inventory Location> Player [TestPilot] is changing location. Location [99999] -> [123]. Pending");
        var next = await WaitForState(s => s.GetProperty("loc").GetInt64() == 123);
        AssertJson("null", next.GetProperty("locAs"));
    }

    [Fact]
    public async Task Only_recent_vehicle_destructions_create_alerts_and_terminate_the_route()
    {
        Append("""
            <2020-01-21T11:22:33Z> <Vehicle Destroyed> Vehicle 'Old' [978] class 'Test' destroyed: reason [Impact] level [1] -> [2]
            <2026-01-21T11:22:33Z> <Player Selected Quantum Target> [978]|Pilot| selected point 123 as their destination
            """);
        var initial = await WaitForState(s => s.GetProperty("nav").ValueKind == JsonValueKind.Object);
        AssertJson("[]", initial.GetProperty("events"));
        Append($"<{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss}Z> <Vehicle Destroyed> Vehicle 'New' [978] class 'Test' destroyed: reason [Impact] level [1] -> [2]");
        var after = await WaitForState(s => s.GetProperty("events").GetArrayLength() != 0 &&
            s.GetProperty("nav").ValueKind == JsonValueKind.Null);
        var alert = Assert.Single(after.GetProperty("events").EnumerateArray());
        Assert.Equal("vehicle_destroyed", alert.GetProperty("type").GetString());
        Assert.Equal("New", alert.GetProperty("name").GetString());
        Assert.Equal("Impact", alert.GetProperty("reason").GetString());
        Assert.Equal(2, alert.GetProperty("to").GetInt32());
        AssertJson("null", after.GetProperty("nav"));
    }

    [Fact]
    public async Task Navigation_resolves_location_and_ship_specific_fuel_and_records_arrival()
    {
        Append("""
            <Update Inventory Location> Player [TestPilot] is changing location. Location [123] -> [467417103]. Pending
            <2026-01-21T11:22:33.000Z> <Player Selected Quantum Target> [978]|Pilot| selected point 123 as their destination
            Slot Host [location_ht_a_001 (Area 18)][123]
            [979]|Pilot|Successfully calculated route to 123 fuel estimate 123.5
            [978]|Pilot|Successfully calculated route to 123 fuel estimate 2.5
            """);
        var first = await WaitForState(s => s.GetProperty("nav").ValueKind == JsonValueKind.Object &&
            s.GetProperty("nav").TryGetProperty("fuel", out var fuel) && fuel.ValueKind == JsonValueKind.Number);
        Assert.Equal("Lorville", first.GetProperty("place").GetProperty("name").GetString());
        Assert.Equal("Stanton", first.GetProperty("place").GetProperty("system").GetString());
        Assert.Equal(467417103, first.GetProperty("loc").GetInt64());
        AssertJson("""{"to":"place:Area 18","t":1768994553,"fuel":2.5}""", first.GetProperty("nav"));
        Append("<2026-01-21T11:22:34Z> <Arrived at Final Destination> [978]");
        var next = await WaitForState(s => s.GetProperty("arr").ValueKind == JsonValueKind.Object);
        AssertJson("""{"at":"place:Area 18","t":1768994554}""", next.GetProperty("arr"));
        AssertJson("null", next.GetProperty("nav"));
    }

    [Fact]
    public async Task Boarding_refining_ship_sightings_and_ATC_use_the_correct_time_sources()
    {
        Append("""
            Added notification "You have joined channel 'Aegis Avenger Titan : Pilot'.: "
            <2026-01-21T11:22:32.000Z> Added notification "2 Refinery Work Orders have been Completed at Area 18: "
            <2026-01-21T11:22:35.000Z> Added notification "2 Refinery Work Orders have been Completed at Area 18: "
            <2026-01-21T11:22:36Z> DoEstablishCommunicationCommon partner ATC_DataManager_Test
            AEGS_Gladius_1234567890 AEGS_Gladius_1234567890
            """);
        var state = await WaitForState(s => s.GetProperty("ships").TryGetProperty("1234567890", out var sighting) &&
            sighting[2].GetInt32() >= 2);
        AssertJson("""{"ship":"Aegis Avenger Titan","owner":"Pilot","cls":"aegs_avenger_titan"}""", state.GetProperty("aboard"));
        AssertJson("""[{"t":1768994552,"at":"Area 18","n":2}]""", state.GetProperty("refined"));
        Assert.Equal(1768994556, state.GetProperty("atcAt").GetInt64());
        var ship = state.GetProperty("ships").GetProperty("1234567890");
        Assert.Equal("AEGS_Gladius", ship[0].GetString());
        Assert.Equal(2, ship[2].GetInt32());
        Append("""Added notification "You have left the channel 'Aegis Avenger Titan : Pilot'.: " """);
        await WaitForState(s => s.GetProperty("aboard").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Equipment_follows_the_local_player_and_healing_clears_only_the_repaired_limb()
    {
        Append("""
            Handle[TestPilot]
            Added notification "Severe Injury Detected - Left Arm - Tier 1"
            Added notification "Minor Injury Detected - Left Arm - Tier 3"
            Added notification "Minor Injury Detected - Right Leg - Tier 2"
            <AttachmentReceived> Player[Other] Attachment[object, unwanted, 22] Port[Armor_Torso]
            <AttachmentReceived> Player[TestPilot] Attachment[object, testhelmet, 23] Port[Armor_Helmet]
            <AttachmentReceived> Player[TestPilot] Attachment[object, apar_hmg_ballistic_01, 42] Port[wep_stocked_1]
            <AttachmentReceived> Player[TestPilot] Attachment[object, apar_hmg_ballistic_01, 42] Port[weapon_attach_hand_right]
            """);
        var initial = await WaitForState(s => s.GetProperty("loadout").ValueKind == JsonValueKind.Object &&
            s.GetProperty("loadout").TryGetProperty("hand", out var hand) && hand.ValueKind == JsonValueKind.String);
        AssertJson("""{"armL":1,"legR":2}""", initial.GetProperty("injuries"));
        Assert.False(initial.GetProperty("kit").TryGetProperty("Armor_Torso", out _));
        Assert.Equal("wep_stocked_1", initial.GetProperty("loadout").GetProperty("hand").GetString());
        Assert.Equal("Vendetta HMG", initial.GetProperty("loadout").GetProperty("slots")[0].GetProperty("name").GetString());
        Append("""
            <MED BED HEAL> Actor: TestPilot Perform surgery event Success head: false torso: false leftArm: true rightArm: false leftLeg: false rightLeg: false
            <StoreItem> Request[11] store 'helmet' [23]
            """);
        var after = await WaitForState(s => s.GetProperty("kit").GetProperty("Armor_Helmet").GetProperty("where").GetString() == "off");
        AssertJson("""{"legR":2}""", after.GetProperty("injuries"));
        Append("<AttachmentReceived> Player[TestPilot] Attachment[object, Default, 12] Port[Body_ItemPort]");
        var respawn = await WaitForState(s => s.GetProperty("kit").ValueKind == JsonValueKind.Null);
        AssertJson("{}", respawn.GetProperty("injuries"));
        AssertJson("null", respawn.GetProperty("loadout"));
    }

    [Fact]
    public async Task Blueprint_history_merges_backups_and_keeps_latest_complete_receipt()
    {
        var backups = Directory.CreateDirectory(Path.Combine(Live, "logbackups"));
        File.WriteAllText(Path.Combine(backups.FullName, "old.log"), """
            <2026-01-20T11:22:34Z> Added notification "Received Blueprint: Boots: " [1] to queue.
            <2026-01-20T11:22:35Z> Added notification "Received Blueprint: Helmet: " [1] to queue.

            """);
        Append("""<2026-01-21T11:22:34Z> Added notification "Received Blueprint: <EM1>Boots</EM1>: " [1] to queue.""");
        File.AppendAllText(Path.Combine(Live, "Game.log"), """<2026-01-21T11:23:00Z> Added notification "Received Blueprint: Partial: " [1]""");
        AssertJson("""{"got":[["Boots","2026-01-21T11:22:34Z"],["Helmet","2026-01-20T11:22:35Z"]]}""", await Get("blueprints/got"));
    }
}
