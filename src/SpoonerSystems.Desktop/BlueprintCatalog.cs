using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal sealed record BlueprintState
{
    public long T { get; init; }
    public string[] Hunt { get; init; } = [];
    public Dictionary<string, Dictionary<string, int>> Ticks { get; init; } = [];
    public Dictionary<string, int> Got { get; init; } = [];
    public Dictionary<string, int> Ranks { get; init; } = [];
    internal bool Done(string key, int index) => Ticks.GetValueOrDefault(key)?.ContainsKey(index.ToString()) == true;
    internal bool Owned(Recipe item, HashSet<string> receipts) => Got.TryGetValue(item.Key, out var manual) ?
        manual == 1 : !item.Trade && (item.Starter || receipts.Contains(item.Name.Trim().Replace('\u00a0', ' ')));
}

internal sealed record Material(string Name, double Quantity, bool Scu)
{
    internal static Material Read(JsonElement v) => v.Field("scu").ValueKind == JsonValueKind.Number ?
        new(v.Str("n"), v.Field("scu").Num(), true) : new(v.Str("n"), Math.Max(1, v.Field("x").Num()), false);
    public string Label => Scu ? $"{Name}   ·   {Quantity:0.####} SCU" : $"{Quantity} × {Name}";
    public override string ToString() => Label;
}

internal sealed record Ingredient(string Slot, Material[] Choices, int Any, string Effects)
{
    internal string Label => (Slot == "" ? "" : Slot + "   /   ") +
        (Any > 0 && Any < Choices.Length ? $"Any {Any} of   " : "") + string.Join("   ·   ", Choices.AsEnumerable());
}

internal sealed record Standing(string Key, string Name, string[] Ranks)
{
    public override string ToString() => Name;
}

internal sealed record Recipe(string Key, string Name, string Category, string Subtitle, string Description,
    bool Starter, Ingredient[] Parts, JsonElement Data, List<(JsonElement Mission, double Chance, int Pool)> Sources)
{
    internal bool Trade => Key.StartsWith("w:");
    internal string Search { get; } = $"{Name} {Category} {Subtitle} {string.Join(" ", Parts.Select(p => p.Label))} " +
        string.Join(" ", Data.Rows("ev").Select(e => e[3].ToString()));
}

internal sealed class BlueprintCatalog
{
    internal readonly Dictionary<string, Recipe> Items = [];
    internal readonly Standing[] Scopes;
    private readonly string[] factions;

    internal static string QualityEffects(JsonElement recipe,double quality)
    {
        var effects=new Dictionary<string,(bool Add,double Value)>();
        foreach (var fx in recipe.Rows("p").SelectMany(p=>p.Rows("fx")))
        {
            var lo=fx[2].Num();
            var hi=fx[3].Num();
            if (quality<lo || quality>hi) continue;
            var effect=fx[4].Num()+(fx[5].Num()-fx[4].Num())*(hi>lo?(quality-lo)/(hi-lo):1);
            var name=fx[0].ToString();
            bool add=fx[1].ToString()=="+";
            double value=effects.TryGetValue(name,out var prior)?prior.Value:add?0:1;
            effects[name]=(add,add?value+effect:value*effect);
        }
        return string.Join("   ·   ",effects.Select(pair=>pair.Key+"  "+(pair.Value.Add?
            Math.Floor(pair.Value.Value+.5).ToString("+0;-0;0"):
            (Math.Floor((pair.Value.Value-1)*1000+.5)/10).ToString("+0.#;-0.#;0")+"%")));
    }

    internal BlueprintCatalog()
    {
        var root = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "LogData", "blueprints.json")));
        factions = root.Rows("factions").Select(f => f.Str("n")).ToArray();
        Scopes = root.Rows("scopes").Select(s => new Standing(s.Str("k"), $"{Faction(s)}   /   {s.Str("n")}",
            s.Rows("r").Select(r => $"{r[0]} ({r[1]})").ToArray())).ToArray();
        var texts = root.Field("texts");
        var recipes = new List<Recipe>();
        foreach (var b in root.Rows("bps"))
        {
            var parts = b.Rows("p").Select(p => new Ingredient(p.Str("slot"), p.Rows("o").Select(Material.Read).ToArray(),
                (int)p.Field("any").Num(), string.Join("\n", p.Rows("fx").Select(x =>
                    $"{x[0]}   ·   {x[1]}{x[4]} to {x[1]}{x[5]}   (quality {x[2]}–{x[3]})")))).ToArray();
            var subtitle = string.Join("   ·   ", new[] { b.Str("mk"), b.Str("st"), b.Str("ty") }.Where(s => s != ""));
            var description = b.Field("d").ValueKind == JsonValueKind.Number ? texts[(int)b.Field("d").Num()].ToString() : "";
            var recipe = new Recipe("b:" + b.Str("id"), b.Str("n"), b.Str("c"), subtitle, description,
                b.Field("own").Num() == 1, parts, b, []);
            recipes.Add(recipe);
            Items[recipe.Key] = recipe;
        }
        foreach (var mission in root.Rows("missions"))
        foreach (var offer in mission.Rows("p"))
        {
            var pool = root.Field("pools")[offer[0].GetInt32()];
            foreach (var index in pool.Rows())
                recipes[index.GetInt32()].Sources.Add((mission, offer[1].Num(), pool.GetArrayLength()));
        }
        foreach (var w in root.Rows("wikelo"))
        {
            var parts = w.Rows("ask").Select(p => new Ingredient("", [Material.Read(p)], 0, "")).ToArray();
            var give = (w.Field("any").Num() > 0 ? "Receive one of   " : "Receive   ") + string.Join("   ·   ", w.Rows("give").Select(Material.Read));
            var recipe = new Recipe("w:" + w.Str("id"), w.Str("t"), w.Str("k"), give, w.Str("words"), false, parts, w, []);
            Items[recipe.Key] = recipe;
        }
    }

    private string Faction(JsonElement data) => factions.ElementAtOrDefault((int)data.Field("f").Num()) ?? "";
    internal IEnumerable<string> Sources(Recipe item, BlueprintState state)
    {
        if (item.Starter) yield return Appearance.Translate("Included by default");
        foreach (var e in item.Data.Rows("ev")) yield return $"{e[3]} event   ·   {e[1]} points   ·   pool of {e[2]}";
        if (item.Trade) yield return Requirements(item.Data, state);
        foreach (var (mission, chance, size) in item.Sources)
        {
            var places = string.Join(", ", mission.Rows("sys").Concat(mission.Rows("at")));
            yield return $"{mission.Str("t")}   /   {Faction(mission)}\n{chance}% pool chance   ·   {size} possible   {places}\n" +
                Requirements(mission, state);
        }
    }

    private string Requirements(JsonElement data, BlueprintState state)
    {
        var notes = new List<string>();
        foreach (var need in data.Rows("need"))
        {
            var scope = Scopes[need[0].GetInt32()];
            var min = need[1].GetInt32();
            var max = need[2].GetInt32();
            var match = !state.Ranks.TryGetValue(scope.Key, out int rank) ? "Standing unknown" :
                rank < min ? "Rank too low" : rank > max ? "Past rank limit" : "Rank met";
            notes.Add($"{Appearance.Translate(match)}   ·   {scope.Name}   ·   {scope.Ranks.ElementAtOrDefault(min)}" +
                (max >= scope.Ranks.Length - 1 ? "" : $" through {scope.Ranks[max]}"));
        }
        foreach (var gain in data.Rows("rep")) notes.Add($"{Scopes[gain[0].GetInt32()].Name}   {gain[1]} rep");
        return string.Join("\n", notes);
    }

    internal IEnumerable<Recipe> Hunt(BlueprintState state) => state.Hunt.Select(k => Items.GetValueOrDefault(k)).OfType<Recipe>();

    internal IEnumerable<(Recipe Recipe, int Part, Material Material)> Outstanding(BlueprintState state)
    {
        foreach (var recipe in Hunt(state))
        for (int i = 0; i < recipe.Parts.Length; i++)
        {
            if (state.Done(recipe.Key, i)) continue;
            var part = recipe.Parts[i];
            foreach (var m in part.Any > 0 ? part.Choices.Take(part.Any) : part.Choices)
                yield return (recipe, i, m);
        }
    }

    internal IEnumerable<Material> Shopping(BlueprintState state) => Outstanding(state).Select(x => x.Material)
        .GroupBy(m => (m.Name, m.Scu)).OrderBy(g => g.Key.Name)
        .Select(group => group.First() with { Quantity = group.Sum(x => x.Quantity) });
}
