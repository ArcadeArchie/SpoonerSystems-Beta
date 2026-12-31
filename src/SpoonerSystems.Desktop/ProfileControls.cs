using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace SpoonerSystems.Desktop;

public sealed partial class MainWindow
{
    private sealed record SourceDevice(string Inst, string Product);
    private sealed record ProfileInfo(string? File, string Name, int Actions, int Binds, int Unknown,
        Dictionary<string, int> Kinds, SourceDevice[] Devices, double? Saved);
    private sealed record ProfileList(ProfileInfo[] Profiles);
    private sealed record Operation(string Path, object Body, string Done);
    private static readonly JsonSerializerOptions ProfileJson = new(JsonSerializerDefaults.Web);
    private readonly List<ComboBox> slotTargets = [];
    private ProfileInfo[] files = [];
    private ProfileInfo? source;
    private string? inlineXml;
    private Operation? operation;
    private int profileGeneration;
    private bool profileBusy;

    private void InitializeProfileTools()
    {
        ImportMode.ItemTemplate = Appearance.LocalizedChoice;
        ImportMode.ItemsSource = new[] { "Merge matching actions", "Replace all action maps" };
        ImportMode.SelectedIndex = 0;
        SavedProfiles.SelectionChanged += (_, _) =>
        {
            int index = SavedProfiles.SelectedIndex;
            if (index >= 0 && index < files.Length)
                PreviewProfile(files[index], null);
        };
        for (int i = 1; i <= 8; i++)
        {
            var target = new ComboBox { Width = 86, ItemsSource = new[] { "Skip", "JS 1", "JS 2", "JS 3", "JS 4", "JS 5", "JS 6", "JS 7", "JS 8" }, SelectedIndex = i };
            slotTargets.Add(target);
            SwapSlots.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, Margin = new(0, 0, 10, 6),
                Children = { new TextBlock { Text = $"JS {i} →", VerticalAlignment = VerticalAlignment.Center }, target }
            });
        }
    }

    private void RefreshProfileTools()
    {
        bool ready = !profileBusy && !writingKeys && !loadingKeys;
        bool write = Profile?.CanWrite == true;
        bool edit = Profile?.CanEdit == true;
        if (profileBusy) Reload.IsEnabled = Builds.IsEnabled = KeyView.IsEnabled = false;
        SavedProfiles.IsEnabled = BrowseXml.IsEnabled = ready && Profile?.Executable != null && operation == null;
        PreviewAssignment.IsEnabled = ready && Profile?.Executable != null && operation == null;
        ExportProfile.IsEnabled = ready && write && Profile?.Saved != null && operation == null;
        RestoreOriginal.IsEnabled = ready && edit && operation == null;
        OpenFolder.IsEnabled = ready && write;
        InstallProfile.IsEnabled = ready && write && inlineXml != null;
        ImportProfile.IsEnabled = ready && edit && source is { Binds: > 0 };
        ConfirmProfile.IsEnabled = ready && operation != null && write;
    }

    private async void ResetProfileTools()
    {
        int generation = ++profileGeneration;
        operation = null;
        source = null;
        inlineXml = null;
        files = [];
        SavedProfiles.ItemsSource = null;
        ImportOptions.IsVisible = ConfirmTools.IsVisible = false;
        if (!ProfileView.IsVisible || lifetime.IsCancellationRequested) return;
        ReviewTitle.Text = Appearance.Translate("Profile preview");
        ReviewBody.Text = Appearance.Translate("Select a saved profile or open an XML file to inspect its assignments.");
        WriteHint.Text = Profile switch
        {
            { Executable: null } => Appearance.Translate("A game installation is required for profile management."),
            { CanWrite: false } => Appearance.Translate("Read only. Launch with SPOONER_ALLOW_GAME_WRITES=1 to enable game file writes."),
            { CanEdit: false } => Appearance.Translate("Close the game and check that actionmaps.xml exists before editing."),
            _ => Appearance.Translate("Changes to active bindings create an XML backup. Export creates a new file in Mappings.")
        };
        if (Profile is not { Executable: not null } build) return;
        try
        {
            var list = await client.GetFromJsonAsync<ProfileList>("api/keybinds/profiles?build=" + Uri.EscapeDataString(build.Build), lifetime.Token);
            if (generation != profileGeneration) return;
            files = list?.Profiles ?? [];
            SavedProfiles.ItemsSource = files.Select(f => f.File).ToArray();
            SavedProfiles.PlaceholderText = files.Length == 0 ? Appearance.Translate("No saved profiles") : Appearance.Translate("Choose a profile");
        }
        catch (Exception ex) when (IsRequestError(ex))
        { if (generation == profileGeneration) KeyStatus.Text = Appearance.Translate("Could not read the mappings folder."); }
    }

    private void PreviewProfile(ProfileInfo info, string? xml)
    {
        source = info;
        inlineXml = xml;
        ReviewTitle.Text = info.Name.Length == 0 ? Appearance.Translate("Shared profile") : info.Name;
        ReviewBody.Text = $"{info.Actions} {Appearance.Translate("recognized actions")}  ·  {info.Binds} {Appearance.Translate("assignments")}  ·  {info.Unknown} unknown\n" +
            string.Join("    ", info.Kinds.Select(p => $"{p.Key.ToUpperInvariant()}  {p.Value}")) +
            string.Concat(info.Devices.Select(d => $"\nJS {d.Inst}  ·  {d.Product}"));
        ImportMode.SelectedIndex = 0;
        for (int i = 0; i < slotTargets.Count; i++) slotTargets[i].SelectedIndex = i + 1;
        SwapSlots.IsVisible = info.Kinds.ContainsKey("js") || info.Devices.Length > 0;
        InstallProfile.IsVisible = xml != null;
        ImportOptions.IsVisible = true;
        RefreshProfileTools();
    }

    private async Task RunProfile(Func<Task> work)
    {
        if (profileBusy || writingKeys || loadingKeys || Profile == null) return;
        profileBusy = true;
        RefreshEnabled();
        try { await work(); }
        catch (Exception ex) when (IsRequestError(ex) || ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { KeyStatus.Text = Appearance.Translate("Could not complete the profile operation. Refresh and check the XML and game permissions."); }
        finally { profileBusy = false; RefreshEnabled(); }
    }

    private async void BrowseProfile(object? sender, RoutedEventArgs e) => await RunProfile(async () =>
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = Appearance.Translate("Open a Star Citizen control profile"),
            FileTypeFilter = [new FilePickerFileType("XML profiles") { Patterns = ["*.xml"] }]
        });
        if (picked.Count == 0) return;
        using var file = picked[0];
        await using var stream = await file.OpenReadAsync();
        if (stream.Length > 4194304) { KeyStatus.Text = Appearance.Translate("Choose an XML profile under 4 MiB."); return; }
        using var text = new StreamReader(stream);
        await PreviewXml(await text.ReadToEndAsync(lifetime.Token));
    });

    internal async Task PreviewXml(string xml)
    {
        using var response = await client.PostAsJsonAsync("api/keybinds/profile", new { build = Profile!.Build, xml }, lifetime.Token);
        if (!response.IsSuccessStatusCode)
        {
            ResetProfileTools();
            KeyStatus.Text = Appearance.Translate("This file is not a valid Star Citizen profile.");
            return;
        }
        var summary = await response.Content.ReadFromJsonAsync<ProfileInfo>(lifetime.Token);
        SavedProfiles.SelectedIndex = -1;
        PreviewProfile(summary!, xml);
        KeyStatus.Text = Appearance.Translate("Review the assignments before importing or installing.");
    }

    private void Review(Operation next, string title, string body, string label)
    {
        operation = next;
        ReviewTitle.Text = title;
        ReviewBody.Text = body;
        ImportOptions.IsVisible = false;
        ConfirmTools.IsVisible = true;
        ConfirmProfile.Content = label;
        RefreshProfileTools();
    }

    private void CancelOperation(object? sender, RoutedEventArgs e)
    {
        operation = null;
        ConfirmTools.IsVisible = false;
        if (source != null) PreviewProfile(source, inlineXml);
        else
        {
            ReviewTitle.Text = Appearance.Translate("Profile preview");
            ReviewBody.Text = Appearance.Translate("Select a profile or open an XML file.");
            RefreshProfileTools();
        }
    }

    private void PrepareImport(object? sender, RoutedEventArgs e)
    {
        if (Profile is not { CanEdit: true } p || source == null) return;
        var swap = slotTargets.Select((c, i) => (From: i + 1, To: c.SelectedIndex))
            .Where(s => s.From != s.To).ToDictionary(s => s.From.ToString(), s => s.To);
        bool replace = ImportMode.SelectedIndex == 1;
        var body = new { build = p.Build, saved = p.Saved, file = source.File, sourceSaved = source.Saved,
            xml = inlineXml, mode = replace ? "replace" : "add", swap, requireBindings = true };
        Review(new("keybinds/import", body, "Profile imported"), $"Import into {p.Build}?",
            (replace ? "This replaces ALL current action maps and updates matching device options." :
            "This replaces all bindings of matching actions. Other actions stay unchanged.") +
            $"\n\n{source.Name}  ·  {source.Binds} assignments before filtering" +
            string.Concat(swap.Select(s => $"\nJS {s.Key} → " + (s.Value == 0 ? "Skip" : $"JS {s.Value}"))),
            replace ? "Replace all" : "Merge");
    }

    private void PrepareRestore(object? sender, RoutedEventArgs e)
    {
        if (Profile is not { CanEdit: true } p) return;
        Review(new("keybinds/restore", new { build = p.Build, saved = p.Saved }, "Original profile restored."),
            $"Restore {p.Build}?", "Replace the active profile with the original XML kept by Spooner. Your current XML will be backed up.", "Restore original");
    }

    private async void PreviewAuto(object? sender, RoutedEventArgs e) => await RunProfile(async () =>
    {
        var plan = await client.GetFromJsonAsync<JsonObject>("api/binds/assign", lifetime.Token);
        if (plan?["builds"] is not JsonObject builds) return;
        var lines = new List<string>();
        bool changes = false;
        foreach (var (build, data) in builds)
        {
            lines.Add(build + "  ·  " + (data?["why"]?.ToString() ?? "Dashboard shortcuts"));
            if (data?["add"] is not JsonObject add) continue;
            changes |= add.Count > 0;
            lines.AddRange(add.Select(k => $"{k.Key}   →   {k.Value?.ToString() ?? "Default"}"));
        }
        if (!changes) { KeyStatus.Text = Appearance.Translate("No automatic changes available. ") + string.Join("   ", lines); return; }
        Review(new("binds/assign", new { }, "Automatic assignment complete."), "All installed builds",
            "The server recalculates assignments before writing. If the game is running, changes queue until it closes.\n\n" +
            string.Join("\n", lines), plan["gameRunning"]?.GetValue<bool>() == true ? "Queue for all" : "Apply to all");
    });

    private async void ConfirmOperation(object? sender, RoutedEventArgs e)
    {
        if (operation != null) await ExecuteProfile(operation);
    }

    private async void ExportCurrent(object? sender, RoutedEventArgs e) =>
        await ExecuteProfile(new("keybinds/export", new { build = Profile?.Build, name = ExportName.Text }, "Profile exported."));
    private async void InstallCopy(object? sender, RoutedEventArgs e) =>
        await ExecuteProfile(new("keybinds/install", new { build = Profile?.Build, xml = inlineXml }, "Profile installed."));
    private async void ShowFolder(object? sender, RoutedEventArgs e) =>
        await ExecuteProfile(new("keybinds/folder", new { build = Profile?.Build }, "Mappings folder opened."));

    private Task ExecuteProfile(Operation next) => RunProfile(async () =>
    {
        using var response = await client.PostAsJsonAsync("api/" + next.Path, next.Body, lifetime.Token);
        var result = await response.Content.ReadFromJsonAsync<JsonObject>(lifetime.Token);
        if (!response.IsSuccessStatusCode)
        {
            KeyStatus.Text = result?["why"]?.ToString() switch
            {
                "changed" => Appearance.Translate("Profile changed. Refresh and review it again."),
                "game" => Appearance.Translate("Close the game before editing bindings."),
                "exists" => Appearance.Translate("That export already exists. Choose a new name."),
                "bad name" => Appearance.Translate("Use letters, numbers, underscores or hyphens in the profile name."),
                "nothing kept" => Appearance.Translate("There is no original backup for this build."),
                var why => Appearance.Translate("Could not apply the change. ") + why
            };
            return;
        }
        string message = next.Done;
        if (result?["file"] != null) message += " " + result["file"];
        if (next.Path == "keybinds/import") message += $" · {result?["took"]} actions, {result?["skipped"]} skipped.";
        if (next.Path == "binds/assign")
        {
            if (result?["pending"]?.GetValue<bool>() == true) message = "Queued until the game closes.";
            else if (result?["builds"] is JsonObject builds)
                message = string.Join("   ", builds.Select(p => p.Key + " · " +
                    (p.Value?["why"]?.ToString() ?? (p.Value?["written"]?.GetValue<bool>() == true ? "Saved" : "Unchanged"))));
        }
        if (next.Path == "keybinds/folder") KeyStatus.Text = message;
        else await LoadKeysAsync(message);
    });
}
