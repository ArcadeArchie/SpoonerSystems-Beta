using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal static class ShipLab
{
    private static readonly JsonElement Lab = BundledTables.Read("hangar_data");
    internal static readonly JsonElement Ships = Lab.Field("ships");
    internal static readonly JsonElement Items = Lab.Field("items");
    internal static readonly JsonElement Salvage = BundledTables.Read("salvage_data");
    internal static readonly JsonElement Wrecks = BundledTables.Read("wreck_data");

    internal static ShipChoice[] Choices(JsonElement table) => table.EnumerateObject()
        .Select(p => new ShipChoice(p.Name, Ships.Field(p.Name).Str("name") is {Length: > 0} title
            ? title : p.Name.Replace('_',' ').ToUpperInvariant())).OrderBy(x => x.Label).ToArray();

    internal static ShipChoice[] Compatible(JsonElement slot) => Items.EnumerateObject().Where(p =>
        slot.Str("kind") switch
        {
            "flight" => slot.Rows("choices").Any(c => c.ToString() == p.Name),
            "shead" => p.Name == slot.Str("id"),
            _ => p.Value.Str("kind") == slot.Str("kind") && p.Value.Str("size") == slot.Str("size")
        }).Select(p => new ShipChoice(p.Name, p.Value.Str("name"))).OrderBy(x => x.Label).ToArray();

    // Fracture and disintegration limits (metres), conversion rates and storage (SCU)
    // from the 0.2.14 salvage page. The field multiplier varies with operator control.
    internal sealed record Rig(double Fracture, double Disintegrate, double Rate, double Best, int Depot, int Hold, string Material);
    internal static readonly Dictionary<string,Rig> Rigs = new()
    {
        ["drak_vulture"] = new(40.5,44.55,.0027,1.4,16,12,"rubble"),
        ["misc_fortune"] = new(45,49.5,.0039,1.6,14,16,"rubble"),
        ["rsi_salvation"] = new(23.4,18,.00175,1.3,8,6,"rubble"),
        ["argo_moth"] = new(60.75,60.75,.0055,1.5,240,224,"pieces"),
        ["gama_hyun"] = new(87.75,67.5,.00385,1.3,40,32,"pieces"),
        ["aegs_reclaimer"] = new(255,255,.00525,1,448,420,"salvage")
    };

    internal sealed record Estimate(double Radius, double Rmc, double Low, double High, bool Fits);
    internal static Estimate Yield(Rig rig, JsonElement wreck)
    {
        double radius = wreck[0].Num();
        bool fits = radius <= rig.Fracture;
        double material = fits ? wreck[1].Num() * rig.Rate : 0;
        return new(radius, wreck[2].Num() * .00277, material * .5, material * rig.Best, fits);
    }
}
