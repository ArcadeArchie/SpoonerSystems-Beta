using System.Net.Http.Json;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpoonerSystems.Desktop;

internal static class OperationData
{
    internal static JsonElement Field(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) ? item : default;
    internal static IEnumerable<JsonElement> Rows(this JsonElement value, string? name = null)
    {
        if (name != null) value = value.Field(name);
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    }
    internal static string Str(this JsonElement value, string name) => value.Field(name).ToString();
    internal static double Num(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) && double.IsFinite(n) ? n : 0;
    internal static bool Matches(this string text, string? query) =>
        (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    internal static string Stamp(double seconds) => seconds is > 0 and < 253402300800 ?
        DateTimeOffset.FromUnixTimeSeconds((long)seconds).ToLocalTime().ToString("g") : "unknown";
}

public sealed partial class MainWindow
{
    internal readonly HttpClient Feeds = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(125) };
    internal CancellationToken Stop => lifetime.Token;
    private HashSet<string> pinned = [];

    internal T ReadDesk<T>(string name) where T : new()
    {
        var path = Path.ChangeExtension(settingsPath, name + ".json");
        try
        {
            if (path != null && File.Exists(path)) return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { Feedback($"Could not read {name} data."); }
        return new();
    }

    internal bool Keep<T>(string name, T data)
    {
        try
        {
            if (settingsPath != null) WindowSettings.SaveJson(Path.ChangeExtension(settingsPath, name + ".json"), data);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Feedback($"Could not save {name}. Check the data folder."); return false; }
    }

    internal async Task LoadFeed(string name, Button button, TextBlock status, Action<JsonElement> apply)
    {
        if (Feeds.BaseAddress == null) { status.Text = Appearance.Translate("Waiting for the local server."); return; }
        button.IsEnabled = false;
        status.Text = Appearance.Translate("Loading UEX data…");
        try
        {
            var data = await Feeds.GetFromJsonAsync<JsonElement>("api/" + name, Stop);
            if (data.Field("rows").ValueKind != JsonValueKind.Array ||
                data.Str("error") != "" && data.Field("rows").GetArrayLength() == 0) throw new JsonException();
            apply(data);
            status.Text = (data.Str("error") == "" ? Appearance.Translate("UEX  ·  ") : Appearance.Translate("Refresh failed  ·  Cached UEX data  ·  ")) +
                OperationData.Stamp(data.Field("at").Num());
        }
        catch (Exception e) when (IsRequestError(e))
        { status.Text = Appearance.Translate("UEX data unavailable. Try again later."); }
        finally { button.IsEnabled = true; }
    }

    private void InitializeOperations()
    {
        Cargo.Attach(this);
        Trade.Attach(this);
        Recipes.Attach(this);
        Mining.Attach(this);
        Navigation.Attach(this);
        pinned = ReadDesk<HashSet<string>>("pins");
        ContractType.ItemTemplate = Appearance.LocalizedChoice;
        ContractType.SelectionChanged += (_, _) => FilterContracts();
        ContractQuery.TextChanged += (_, _) => FilterContracts();
    }

    private void UpdateProgress(Tracked? tracked)
    {
        if (tracked == null) return;
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(tracked.Giver)) parts.Add(tracked.Giver);
        MissionProgress.IsVisible = tracked.Total > 0;
        if (tracked.Total is > 0)
        {
            MissionProgress.Maximum = tracked.Total.Value;
            MissionProgress.Value = Math.Clamp(tracked.Done ?? 0, 0, tracked.Total.Value);
            parts.Add($"{tracked.Done ?? 0} / {tracked.Total}");
        }
        if (tracked.EndsAt is > 0 and < 253402300800000)
        {
            var left = DateTimeOffset.FromUnixTimeMilliseconds(tracked.EndsAt.Value) - DateTimeOffset.UtcNow;
            parts.Add(left <= TimeSpan.Zero ? "Expired" : $"{(int)left.TotalHours:D2}:{left.Minutes:D2}:{left.Seconds:D2} left");
        }
        ProgressText.Text = string.Join("   ·   ", parts);
    }

    private void UpdateContracts(Mission[] jobs)
    {
        string[] filters = ["All contracts", "Pinned", "Blueprints", ..jobs.Select(x => x.Category)
            .OfType<string>().Distinct().Order()];
        var old = ContractType.SelectedItem as string;
        ContractType.ItemsSource = filters;
        ContractType.SelectedItem = old != null && filters.Contains(old) ? old : filters[0];
        FilterContracts();
    }

    private void FilterContracts()
    {
        var jobs = latest.Helper?.Missions ?? [];
        var shown = jobs.Where(j => ((ContractType.SelectedItem as string) switch
        {
            "Pinned" => pinned.Contains(j.Mid), "Blueprints" => j.HasBlueprint,
            null or "All contracts" => true, var type => j.Category == type
        }) && $"{j.Title} {j.Detail} {j.Steps} {j.Extras}".Matches(ContractQuery.Text))
            .Select(j => j with { Pinned = pinned.Contains(j.Mid) }).OrderByDescending(j => j.Pinned).ToArray();
        Count.Text = shown.Length != jobs.Length ? $"{shown.Length} {Appearance.Translate("of")} {jobs.Length} {Appearance.Translate("contracts")}" :
            jobs.Length == 1 ? Appearance.Translate("1 active contract") : $"{jobs.Length} {Appearance.Translate("active contracts")}";
        NoJobs.IsVisible = shown.Length == 0;
        NoJobs.Text = jobs.Length == 0 ? Appearance.Translate("Accepted contracts appear here when the game log is available.") : Appearance.Translate("No matching contracts.");
        Jobs.ItemsSource = shown;
    }

    private void PinContract(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: Mission job }) return;
        var next = new HashSet<string>(pinned);
        if (!next.Remove(job.Mid)) next.Add(job.Mid);
        if (Keep("pins", next)) { pinned = next; FilterContracts(); }
    }

    private void PlanContract(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: Mission job }) return;
        CargoPage.IsSelected = true;
        Cargo.Import(job);
    }

    private void MapContract(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: Mission job }) return;
        var system = StarAtlas.Locate(latest, DateTimeOffset.UtcNow.ToUnixTimeSeconds())?.SystemId;
        Navigation.OpenRun(MapDestinations.ForMission(job, system));
    }

    private void FindReward(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: Mission job }) return;
        BlueprintPage.IsSelected = true;
        Recipes.Find(job.RewardNames);
    }
}

internal sealed record MissionPin(string? B, double[]? Km, double[]? Gm, string? Do, string? O, string? Say)
{
    internal string Location => $"{B} {string.Join(", ", (Km ?? Gm ?? []).Select(x => x.ToString("0.###")))} {(Km != null ? "km" : "Gm")}".Trim();
}

internal sealed partial record Mission
{
    public bool Pinned { get; init; }
    public string PinLabel => Appearance.Translate(Pinned ? "Unpin" : "Pin to top");
    public string Source => Derived ? Appearance.Translate("Inferred from waypoints") : Recalled == null ? "" : string.Format(Appearance.Translate("Recalled from {0}"), Recalled);
    public bool HasSource => Source != "";
    public bool HasDetails => Extras != "";
    public bool HasBlueprint => RewardNames.Any();
    internal IEnumerable<string> RewardNames => (Pays ?? default).Rows("bp").SelectMany(x => x.Rows("names")).Select(n => n.ToString());
    public string Extras => string.Join("\n", Details());

    private IEnumerable<string> Details()
    {
        static string Items(JsonElement list) => string.Join(" + ", list.Rows().Select(x => $"{x[1]} × {x[0]}"));
        var data = Pays ?? default;
        foreach (var key in new[] { "rep", "aff" })
            if (data.Rows(key).Any()) yield return Appearance.Translate(key == "rep" ? "Reputation" : "Affinity") + "  " + string.Join(", ", data.Rows(key));
        if (data.Rows("items").Any()) yield return Items(data.Field("items"));
        foreach (var group in data.Rows("oneof")) yield return Appearance.Translate("One of") + "  " + string.Join("  /  ", group.Rows().Select(Items));
        foreach (var pool in data.Rows("bp")) yield return $"{Appearance.Translate("Blueprint pool")}  ·  {pool.Str("chance")}%  ·  {string.Join(", ", pool.Rows("names"))}";
        foreach (var pin in Pins ?? []) yield return $"{pin.Do?.ToUpperInvariant()}   {pin.Say}   ·   {pin.Location}";
    }
}
