using System.Text.Json;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    private static readonly Snapshot FlightSample = new(Live: new(
        new("Demo pilot", ["Stanton", "ArcCorp"], new(new(97, 100), new(84, 100), new(68, 100), new(76, 100),
            new(36.8, 42), 82, 1, 101.325, 0), new("Supply run", "Deliver cargo to Baijini Point", "Covalex", 1, 3),
            "seated", "pilot", "Pilot", Uec: 108420, Crimestat: 0, Jurisdiction: "ArcCorp", Armistice: true, Env: new(21, 0, true)),
        new("Drake Cutlass Black", null, "SCM", .94, new(.76, [.84, .71, .8, .69]),
            new(186, 2180, 842, 4.8, 67, .72, .89, "up", false, new(1.7, 4.2), new(false, 0, .87, false),
                "off", Density: .98, Coupled: true, Esp: true, Gsafe: true, Cruise: false, Limiter: true,
                Prox: true, Gcomp: true, More: new() { ["stability"] = true, ["advScm"] = true, ["lightAmp"] = false }),
            new("Baijini Point", "spooling", .73, .48, 36, 1240000), "Drake", "spaceship", true, new("closed", "locked"),
            new() { ["pwr"] = "nominal", ["wpn"] = "nominal", ["thr"] = "nominal", ["shld"] = "nominal",
                ["cool"] = "nominal", ["qdrv"] = "nominal", ["radr"] = "nominal", ["prox"] = "off", ["hit"] = "off", ["misl"] = "off" },
            new() { ["powerplants"] = true, ["engines"] = true, ["shield_generators"] = true, ["weapons"] = true,
                ["shield_emitters"] = true, ["life_support"] = true, ["coolers"] = true, ["sensors"] = true, ["gravity_generators"] = true }),
        null, new(1, "Group A", new() { ["decoy"] = 42, ["noise"] = 5 },
            [new("Laser repeater", true, true, true), new("Ballistic cannon", true, false, false)], false,
            new() { ["precision_lines"] = JsonSerializer.SerializeToElement(true), ["staggered_fire"] = JsonSerializer.SerializeToElement(false),
                ["use_lag_pips"] = JsonSerializer.SerializeToElement(true) })), Kit: new()
        {
            ["Armor_Helmet"] = new("Field helmet", "on", "m_kap_combat_light_helmet_02_01"),
            ["Armor_Torso"] = new("Light core", Mesh: "m_kap_combat_light_core_02_01"),
            ["Armor_Arms"] = new("Light arms", Mesh: "m_kap_combat_light_arms_01"),
            ["Armor_Legs"] = new("Light legs", Mesh: "m_kap_combat_light_legs_01"),
            ["Armor_Undersuit"] = new("Undersuit", Mesh: "m_qrt_mantis_undersuit_01"),
            ["backpack"] = new("Light pack", Mesh: "rrs_combat_light_backpack_01")
        },
        Loadout: new([new("P4-AR", "Rifle", true, Slot: "wep_stocked_2", Item: "behr_rifle_ballistic_01"),
            new("Medgun", "Utility", false, Slot: "utility_attach_1", Item: "crlf_medgun_01")]),
        Events: [new("contract_accepted", "Supply run", null, 0), new("location", "ArcCorp", null, 0)]);

    private static Snapshot SampleFor(string page)
    {
        var live = FlightSample.Live!;
        var vehicle = live.Vehicle!;
        return page switch
        {
            "On Foot" => FlightSample with { Live = live with { Actor = live.Actor! with { Locomotion = "on_foot", Seat = null },
                Vehicle = null, Weapons = null } },
            "Ground" => FlightSample with { Live = live with { Actor = live.Actor! with { Seat = "Driver" },
                Vehicle = vehicle with { Name = "RSI Ursa Rover", Maker = "RSI", Type = "ground", Mode = "drive", Qt = null,
                    Flight = vehicle.Flight! with { Speed = 17.5, Gear = null, Vsi = 0, RadarAlt = null, QtFuel = null } } } },
            _ => FlightSample
        };
    }
}
