using System.Net.Http.Json;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Cargo_stages_remaining_objectives_and_splits_shipments_at_hold_capacity()
    {
        var job = new Mission("a", "Test", "Hauling", null, null,
            ["Collect 10 SCU of Iron from Area18", "Deliver Iron to Lorville: 2/10 SCU"]);
        var load = Assert.Single(ContractCargo.Drafts(job));
        Assert.Equal(new Shipment("Iron", "Area18", "Lorville", 8, Source: "Test"), load);
        Assert.Equal(load, Assert.Single(ContractCargo.Drafts(job with
            { Objectives = ["Pick up 10 SCU of Iron at Area18", "Deliver 2/10 SCU of Iron to Lorville"] })));
        var plan = new Manifest { Capacity = 5, Loads = [load, new("Gold", "Lorville", "Orison", 3)] };
        Assert.Null(plan.Transfer(0, 6, true));
        Assert.Null(plan.Transfer(0, 1, false));
        var aboard = plan.Transfer(0, 4, true)!;
        Assert.Null(aboard.Transfer(1, 2, true));
        var stops = aboard.Stops().ToList();
        Assert.Contains("Deliver 4 Iron", stops[0]);
        Assert.Contains("Pick up 3 Gold", stops[0]);
        Assert.Contains("Pick up 4 Iron", stops[2]);
        Assert.Contains("0 SCU aboard", stops.Last());
        Assert.Equal(2, aboard.Transfer(0, 2, false)!.Loads[0].Delivered);
        Assert.False((aboard with { Capacity = 3 }).Valid);
        var paused = plan with { Loads = [load with { Paused = true }] };
        Assert.Empty(paused.Stops());
        Assert.Null(paused.Transfer(0, 1, true));
    }

    [Fact]
    public void Market_limits_margin_to_stock_demand_and_funds_and_deduplicates_cycles()
    {
        Quote Price(string name, string good, int buy, int sell) => new(good, good, false, name, name, "Stanton", "", buy, sell, 13, 9, 0);
        Quote[] quotes = [Price("a", "X", 10, 0), Price("b", "X", 0, 25), Price("b", "Y", 12, 0),
            Price("a", "Y", 0, 21), Price("c", "Y", 0, 19), Price("c", "Z", 5, 0), Price("a", "Z", 0, 10)];
        var loop = Assert.Single(CargoMarket.Routes(quotes, 10, 68, false, 2));
        Assert.Equal(6, loop[0].Amount);
        Assert.Equal(90, loop[0].Profit);
        Assert.Equal(5, loop[1].Amount);
        var triangle = Assert.Single(CargoMarket.Routes(quotes, 100, 0, false, 3));
        Assert.All(triangle, l => Assert.Equal(9, l.Amount));
        Assert.Equal(triangle[0].From.Name, triangle[^1].To.Name);
        quotes[0] = quotes[0] with { Stock = 0 };
        Assert.Empty(CargoMarket.Routes(quotes, 10, 68, false, 2));
        Assert.Single(CargoMarket.Routes(quotes, 10, 68, true, 2));
    }

    [Fact]
    public void Catalogue_resolves_every_reward_and_aggregates_only_unchecked_ingredients()
    {
        var catalog = new BlueprintCatalog();
        Assert.True(catalog.Items.Count >= 1784);
        var recipe = catalog.Items["b:behr_lmg_ballistic_01_mag"];
        var state = new BlueprintState { Hunt = [recipe.Key], Ticks = new() { [recipe.Key] = new() { ["0"] = 1 } } };
        Assert.Equal(new Material("Iron", 0.03, true), Assert.Single(catalog.Shopping(state)));
        Assert.True(state.Owned(recipe, [recipe.Name]));
        state.Got[recipe.Key] = 0;
        Assert.False(state.Owned(recipe, [recipe.Name]));
        Assert.Contains(catalog.Items.Values, r => r.Trade && r.Parts.Length > 0);
        Assert.True(catalog.Items.Values.SelectMany(i => catalog.Sources(i, state)).Count() > 435);
    }

    [Fact]
    public void Pickup_alerts_have_two_stages_and_only_safe_listing_links_are_enabled()
    {
        var listing = Listing.Read(default, JsonSerializer.Deserialize<JsonElement>("""{"id":99,"slug":"test-45"}"""));
        Assert.True(listing.CanOpen);
        Assert.False((listing with { Slug = "../spoof" }).CanOpen);
        var now = DateTimeOffset.UtcNow;
        var pickup = new Pickup(listing, now);
        Assert.Equal(0, pickup.Due(now.AddMinutes(-16)));
        Assert.Equal(1, pickup.Due(now.AddMinutes(-15)));
        Assert.Equal(2, pickup.Due(now));
        Assert.Equal(0, pickup.Due(now.AddMinutes(61)));
        Assert.Equal(0, (pickup with { Muted = true }).Due(now));
    }

    [Fact]
    public async Task Contracts_filter_pin_and_open_editable_cargo_and_blueprint_rewards()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(async () =>
        {
            var window = new MainWindow(null);
            window.Show();
            try
            {
                var job = new Mission("a", "Cargo run", "Hauling", "Test corp", null,
                    ["Collect 12 SCU of Iron from Mine", "Deliver 12 SCU of Iron to City"], true, null,
                    [new("Hurston", [1,2,3], null, "pick", null, "Mine")], JsonSerializer.Deserialize<JsonElement>("""
                    {"bp":[{"chance":25,"names":["FS-9 Magazine (75 cap)"]}],"rep":[200],"items":[["Gem",3]],"oneof":[[[["Armor",1]],[["Ore",2]]]]}
                    """));
                Assert.Contains("Hurston", job.Extras);
                Assert.Contains("3 × Gem", job.Extras);
                Assert.Contains("Armor", job.Extras);
                var tracked = new Tracked("Cargo run", "Collect iron", null, 2, 5, DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds());
                window.ShowSnapshot(new(Live: new(new(null, null, null, tracked), null, null),
                    Helper: new([new("b", "Other", null, null, null, []), job], null, true)));
                window.ContractsPage.IsSelected = true;
                window.ContractQuery.Text = "Gem";
                await Until(() => window.Jobs.ItemCount == 1);
                Render(window, "contract-rewards");
                Assert.Equal(2, window.MissionProgress.Value);
                Button Action(string label) => window.Jobs.GetVisualDescendants().OfType<Button>().Single(b => b.Content?.ToString() == label);
                Click(Action("Pin to top"));
                window.ContractQuery.Text = "";
                await Until(() => window.Jobs.ItemCount == 2);
                Assert.True(((Mission)window.Jobs.Items[0]!).Pinned);
                window.ContractType.SelectedIndex = 1;
                Render(window, "pinned");
                Click(Action("Plot course"));
                Assert.True(window.MapPage.IsSelected);
                Assert.Equal("Stanton1", window.Navigation.Scene.Body?.Id);
                window.ContractsPage.IsSelected = true;
                Render(window, "pinned");
                Click(Action("Plan cargo"));
                Assert.True(window.CargoPage.IsSelected);
                Assert.Equal("City", window.Cargo.Destination.Text);
                window.Cargo.Capacity.Text = "32";
                Click(window.Cargo.Resize);
                Assert.Equal("Iron", window.Cargo.Good.Text);
                Assert.Equal(0, window.Cargo.Loads.ItemCount);
                Click(window.Cargo.Apply);
                Assert.Equal(1, window.Cargo.Loads.ItemCount);
                window.Cargo.Import(job);
                Assert.Equal(0, window.Cargo.Loads.SelectedIndex);
                Click(window.Cargo.Pause);
                Assert.False(window.Cargo.Pick.IsEnabled);
                Click(window.Cargo.Pause);
                Assert.True(window.Cargo.Pick.IsEnabled);
                window.ContractsPage.IsSelected = true;
                Render(window, "pinned");
                Click(Action("Find blueprint"));
                await Until(() => window.Recipes.Rows.ItemCount == 1);
                Assert.Equal("FS-9 Magazine (75 cap)", window.Recipes.Title.Text);
            }
            finally { window.Close(); }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Native_operations_share_blueprint_edits_and_reopen_local_progress_with_isolated_feeds()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerOperations-");
        string[] names = ["SPOONER_TEST_ROOT", "SPOONER_TEST_LOG", "SPOONER_TEST_TELEMETRY_PORT", "SPOONER_TEST_SOCIAL_PORT"];
        var original = names.ToDictionary(x => x, Environment.GetEnvironmentVariable);
        var host = new DesktopHost();
        try
        {
            foreach (var name in names) Environment.SetEnvironmentVariable(name, null);
            Environment.SetEnvironmentVariable("SPOONER_TEST_ROOT", temp.FullName);
            var live = Directory.CreateDirectory(Path.Combine(temp.FullName, "game", "LIVE"));
            File.WriteAllText(Path.Combine(live.FullName, "Game.log"),
                "<2026-01-21T11:22:34Z> Added notification \"Received Blueprint: P8-AR Rifle Magazine (15 Cap): \" [1] to queue.\n");
            var uex = Directory.CreateDirectory(Path.Combine(temp.FullName, "uex")).FullName;
            void Feed(string name, string rows) => File.WriteAllText(Path.Combine(uex, name + ".json"), "{\"data\":" + rows + "}");
            Feed("categories", """[{"id":7,"section":"Items","name":"Armor"}]""");
            Feed("star_systems", """[{"id":3,"name":"Stanton"}]""");
            Feed("marketplace_listings", """
                [{"id":1,"operation":"sell","title":"Gloves","user_name":"Pilot","location":"Area18","id_category":7,"id_star_system":3,"price":300,"in_stock":3,"slug":"gloves"},
                {"id":2,"operation":"buy","title":"Helmet","is_sold_out":1}]
                """);
            Feed("vehicles", """[{"name":"Sample ship","scu":40}]""");
            Feed("commodities", """[{"id":1,"name":"Iron"}]""");
            Feed("terminals", """
                [{"id":3,"name":"Mine","type":"commodity","is_available_live":1},{"id":4,"name":"Lorville","type":"commodity","is_available_live":1}]
                """);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Feed("commodities_prices_all", $$"""
                [{"id_terminal":3,"id_commodity":1,"price_buy":10,"scu_buy":62,"date_modified":{{now}}},
                 {"id_terminal":4,"id_commodity":1,"price_sell":30,"scu_sell":55,"date_modified":{{now}}}]
                """);
            Feed("commodities_raw_prices_all", "[]");
            var url = await host.StartAsync();
            var path = Path.Combine(temp.FullName, "data", "desktop.json");
            await session.Dispatch(async () =>
            {
                var window = new MainWindow(path);
                window.Show();
                var run = window.ConnectAsync(Task.FromResult(url));
                try
                {
                    await Until(() => window.Save.IsEnabled);
                    window.CargoPage.IsSelected = true;
                    var cargo = window.Cargo;
                    Click(cargo.Prices);
                    await Until(() => cargo.Offers.ItemCount == 1);
                    cargo.Ship.SelectedIndex = 0;
                    await Until(() => cargo.Details.Text!.Contains("40 SCU"));
                    Render(window, "cargo-routes");
                    Click(cargo.AddRoute);
                    cargo.Amount.Text = "22";
                    Click(cargo.Pick);
                    Click(cargo.Drop);
                    Click(cargo.Undo);
                    Assert.Contains("22 / 40", cargo.Hold.Text);
                    Render(window, "cargo");
                    Click(cargo.MapStops);
                    Assert.True(window.MapPage.IsSelected);
                    Assert.Equal("Lorville", window.Navigation.Scene.Selection?.Name);
                    window.TradePage.IsSelected = true;
                    var trade = window.Trade;
                    Click(trade.LoadListings);
                    await Until(() => trade.Rows.ItemCount == 1);
                    Assert.Equal("Gloves", trade.Title.Text);
                    Click(trade.Contact);
                    trade.When.Text = "2030-01-02 12:00";
                    trade.Note.Text = "Hangar 4";
                    Click(trade.Schedule);
                    trade.Mode.SelectedIndex = 1;
                    Assert.Equal(1, trade.Rows.ItemCount);
                    Render(window, "trade");
                    Click(trade.MapPickup);
                    Assert.True(window.MapPage.IsSelected);
                    Assert.Equal("Area18", window.Navigation.Scene.Route!.Legs.Last().To.Name);
                    window.BlueprintPage.IsSelected = true;
                    var bp = window.Recipes;
                    await Until(() => bp.Actions.IsEnabled && bp.Rows.ItemCount > 1000);
                    Assert.Contains(bp.Rows.Items.OfType<RecipeRow>(), row =>
                        row.Name == "P8-AR Rifle Magazine (15 Cap)" && row.Info.Contains("Owned"));
                    Assert.Contains("1 logged receipt", bp.Status.Text);
                    bp.Query.Text = "FS-9 Magazine (75 cap)";
                    await Until(() => bp.Rows.ItemCount == 1);
                    Click(bp.Hunt);
                    await Until(() => bp.Hunt.IsEffectivelyEnabled && bp.Parts.Children.OfType<CheckBox>().Any());
                    var check = bp.Parts.Children.OfType<CheckBox>().First();
                    check.IsChecked = true;
                    Click(check);
                    await Until(() => bp.Actions.IsEnabled);
                    Click(bp.Owned);
                    await Until(() => bp.Actions.IsEnabled);
                    bp.Rank.SelectedIndex = 1;
                    Click(bp.SetRank);
                    await Until(() => bp.Actions.IsEnabled);
                    bp.Mode.SelectedIndex = 2;
                    Render(window, "blueprints");
                    Assert.True(bp.Parts.Children.OfType<CheckBox>().First().IsChecked);
                    bp.Mode.SelectedIndex = 3;
                    Assert.Equal(1, bp.Materials.ItemCount);
                    Assert.Contains("Iron", bp.Title.Text);
                    Render(window, "shopping");
                    Assert.True(bp.FindOre.IsVisible);
                    Click(bp.FindOre);
                    await Until(() => window.Mining.Title.Text == "Iron" && bp.CanEdit);
                    Assert.True(window.MiningPage.IsSelected);
                    Assert.Single(window.Mining.Needs.Children);
                    Render(window, "mining-target");
                    window.BlueprintPage.IsSelected = true;
                    await Until(() => bp.CanEdit);
                    Click(bp.FindMaterial);
                    await Until(() => cargo.Offers.ItemCount == 1 && cargo.Details.Text!.Contains("Stock"));
                    Assert.Equal("Iron", cargo.Query.Text);
                    window.BlueprintPage.IsSelected = true;
                    await Until(() => bp.Actions.IsEnabled);
                    bp.Mode.SelectedIndex = 2;
                    var saved = (await window.Feeds.GetFromJsonAsync<JsonElement>("api/bpkeep")).GetProperty("s");
                    var key = saved.GetProperty("hunt")[0].GetString()!;
                    Assert.Equal(1, saved.GetProperty("got").GetProperty(key).GetInt32());
                    Assert.Equal(1, saved.GetProperty("ticks").GetProperty(key).GetProperty("0").GetInt32());
                    Assert.Single(saved.GetProperty("ranks").EnumerateObject());
                    using var invalid = await window.Feeds.PostAsJsonAsync("api/desktop/blueprints/edit",
                        new { tick = key, part = -1, on = true });
                    Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalid.StatusCode);
                    using var response = await window.Feeds.PostAsJsonAsync("api/bpkeep", new { s = new { t = saved.GetProperty("t").GetInt64()+1, hunt = new[] { key } } });
                    response.EnsureSuccessStatusCode();
                    await Until(() => bp.Parts.Children.OfType<CheckBox>().FirstOrDefault()?.IsChecked == false);
                    bp.Mode.SelectedIndex = 3;
                    Assert.Equal(2, bp.Materials.ItemCount);
                    Click(bp.FindOre);
                    await Until(() => window.Mining.Needs.Children.Count == 1 && bp.CanEdit);
                    Click(window.Mining.Needs.Children.OfType<CheckBox>().Single());
                    await Until(() => bp.Materials.ItemCount == 1);
                    Assert.Empty(window.Mining.Needs.Children);
                    window.BlueprintPage.IsSelected = true;
                    await Until(() => bp.CanEdit);
                    Click(bp.Parts.Children.OfType<CheckBox>().Single());
                    await Until(() => bp.Materials.ItemCount == 0);
                    bp.Mode.SelectedIndex = 1;
                    Assert.Equal(69, bp.Rows.ItemCount);
                    Render(window, "wikelo");
                }
                finally { window.Close(); }
                await run.WaitAsync(TimeSpan.FromSeconds(4));
                var reopened = new MainWindow(path);
                reopened.Show();
                var secondRun = reopened.ConnectAsync(Task.FromResult(url));
                try
                {
                    Assert.Contains("22 / 40", reopened.Cargo.Hold.Text);
                    Assert.Equal("Hangar 4", reopened.Trade.Note.Text);
                    Assert.Equal("2030-01-02 12:00", reopened.Trade.When.Text);
                    Assert.Contains("Messaged", reopened.Trade.Contact.Content?.ToString());
                    reopened.BlueprintPage.IsSelected = true;
                    reopened.Recipes.Mode.SelectedIndex = 2;
                    await Until(() => reopened.Recipes.Rows.ItemCount == 1);
                }
                finally { reopened.Close(); }
                await secondRun.WaitAsync(TimeSpan.FromSeconds(4));
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            await host.DisposeAsync();
            foreach (var (name, value) in original) Environment.SetEnvironmentVariable(name, value);
            temp.Delete(true);
        }
    }
}
