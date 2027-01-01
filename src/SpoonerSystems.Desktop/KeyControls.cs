using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal sealed record ActionRow(DesktopBinding Binding, bool Favorite)
{
    internal static string Format(string? keys) => keys?.Replace("+", " + ").ToUpperInvariant() ?? "Unbound";
    public string Chord => Format(Binding.Keys);
    public string Title => (Favorite ? "★  " : "") + (Binding.Clash.Length > 0 ? "⚠  " : "") + Binding.Label;
}

public sealed partial class MainWindow
{
    private DesktopBuild[] profiles = [];
    private DesktopBuild? Profile => profiles.ElementAtOrDefault(Builds.SelectedIndex);
    private DesktopBinding? Selected => (ActionList.SelectedItem as ActionRow)?.Binding;
    internal GameInput input = null!;
    private KeyState? keyRevision;
    private bool loadingKeys, writingKeys, sendingKeys, recording, staged;
    private string? candidate;
    private readonly List<string> modifiers = [];
    private bool soloModifier, finding;
    private string? exactInput;
    private List<string> favorites = ["v_lights", "v_toggle_landing_system", "v_vtol_toggle", "v_flightready"];
    private string? FavoritesPath => settingsPath == null ? null : Path.ChangeExtension(settingsPath, "favorites.json");
    private bool CanSend => !sendingKeys && !loadingKeys && !writingKeys && !recording && !profileBusy &&
        (latest.Live != null || latest.Keybinds?.Game == true);

    private void InitializeKeys()
    {
        KeyView.ItemTemplate = Appearance.LocalizedChoice;
        KeyView.ItemsSource = new[] { "Dashboard", "All actions", "Controllers", "Profiles" };
        KeyView.SelectedIndex = 0;
        KeyView.SelectionChanged += (_, _) =>
        {
            KeyStatus.Text = KeyView.SelectedIndex switch
            {
                1 => Appearance.Translate("Conflicts compare the selected input within the same action map and activation mode."),
                2 => Appearance.Translate("Raw Input and XInput monitoring stops when you leave this view."),
                3 => Appearance.Translate("Review profiles and automatic assignments before applying changes."),
                _ => Appearance.Translate("Send uses the game API first. Keyboard fallback returns focus to the selected game.")
            };
            ShowProfile(null);
        };
        Section.SelectionChanged += (_, _) => { if (!settingFilters) ListActions(null); };
        Device.SelectionChanged += (_, _) => { if (!settingFilters) ListActions(Selected?.Id); };
        InitializeProfileTools();
        InitializeControllers();
        // Inspect only the visible bindings. Never record the input stream.
        if (OperatingSystem.IsWindows())
        {
            var held = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            held.Tick += (_, _) => HighlightInputs(GameKeyboard.Held);
            ActionList.AttachedToVisualTree += (_, _) => held.Start();
            ActionList.DetachedFromVisualTree += (_, _) => held.Stop();
            Closed += (_, _) => held.Stop();
        }
        input = new GameInput(client, GameKeyboard.Send, (exe,codes,ms) => GameKeyboard.Send(exe,codes,ms,false));
        if (FavoritesPath is string path && File.Exists(path))
        {
            try
            {
                var ids = JsonSerializer.Deserialize<List<string>>(File.ReadAllBytes(path));
                if (ids != null) favorites = ids.Where(DashboardServer.IsDashboardAction).Distinct().Take(6).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { KeyStatus.Text = Appearance.Translate("Could not read quick controls. Using defaults."); }
        }
        AddHandler(KeyDownEvent, RecordKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, ReleaseModifier, RoutingStrategies.Tunnel);
        FindInput.LostFocus += (_, _) => { if (finding) DiscardEdit(); };
        Capture.LostFocus += (_, _) => { if (recording) DiscardEdit(); };
        Deactivated += (_, _) => { if (recording) DiscardEdit(); };
        ShowSelection();
    }

    internal void HighlightInputs(Func<string, bool> held)
    {
        if (!ActionList.IsEffectivelyVisible || WindowState == WindowState.Minimized) return;
        bool check = !recording && Slot is "kb1" or "mo1";
        foreach (var item in ActionList.GetRealizedContainers().OfType<ListBoxItem>())
        {
            bool active = check && item.DataContext is ActionRow { Binding.Keys: { Length: > 0 } chord } && held(chord);
            item.Classes.Set("held", active);
        }
    }

    private void UpdateKeys(Snapshot state)
    {
        RefreshEnabled();
        if (state.Keybinds == null || client.BaseAddress == null || loadingKeys || writingKeys || profileBusy) return;
        var key = state.Keybinds;
        if (keyRevision?.Game == key.Game && key.Files != null && keyRevision.Files != null &&
            key.Files.Count == keyRevision.Files.Count && key.Files.All(p => keyRevision.Files.TryGetValue(p.Key, out var saved)
                && saved == p.Value)) return;
        keyRevision = key;
        _ = LoadKeysAsync();
    }

    private async void ReloadKeys(object? sender, RoutedEventArgs e) => await LoadKeysAsync();

    private async Task LoadKeysAsync(string? message = null)
    {
        if (client.BaseAddress == null || loadingKeys) return;
        string? build = Profile?.Build;
        var id = Selected?.Id;
        loadingKeys = true;
        DiscardEdit();
        RefreshEnabled();
        try
        {
            profiles = await client.GetFromJsonAsync<DesktopBuild[]>("api/desktop/binds?catalog=true", lifetime.Token) ?? [];
            // Stamps in /state are cached. Don't discard a new edit when the
            // dashboard catches up with a change we just applied ourselves.
            if (message != null && keyRevision != null)
                keyRevision = keyRevision with { Files = profiles.Where(p => p.Executable != null)
                    .ToDictionary(p => p.Build, p => p.Saved) };
            Builds.ItemsSource = profiles.Select(p => p.Error != null ? p.Build : p.Executable == null ? "Defaults" : p.Build).ToArray();
            int found = Array.FindIndex(profiles, p => p.Build == build);
            if (found < 0) found = Array.FindIndex(profiles, p => p.Build == "LIVE");
            Builds.SelectedIndex = profiles.Length == 0 ? -1 : Math.Max(0, found);
            KeyStatus.Text = message ?? Appearance.Translate("Send uses the game API first. Keyboard fallback returns focus to the selected game.");
        }
        catch (Exception ex) when (IsRequestError(ex))
        {
            profiles = [];
            Builds.ItemsSource = null;
            KeyStatus.Text = Appearance.Translate("Could not read keybinds. Refresh to try again.");
        }
        finally
        {
            loadingKeys = false;
            if (!lifetime.IsCancellationRequested) ShowProfile(id);
        }
    }

    private void SelectBuild(object? sender, SelectionChangedEventArgs e)
    {
        if (!loadingKeys) ShowProfile(Selected?.Id);
    }

    private bool settingFilters;
    private bool FullCatalog => KeyView.SelectedIndex == 1;
    private string Slot => Device.SelectedIndex switch { 1 => "mo1", 2 => "gp1", >= 3 => $"js{Device.SelectedIndex - 2}", _ => "kb1" };
    private DesktopBinding[] VisibleActions => FullCatalog ? Profile?.Catalog ?? [] : Profile?.Actions ?? [];
    private bool CanTrigger => Selected != null && !FullCatalog && DashboardServer.IsDashboardAction(Selected.Id);
    private string? InputOf(DesktopBinding a) => a.Inputs?.GetValueOrDefault(Slot) ?? (Slot == "kb1" ? a.Keys : null);

    private void ShowProfile(string? id)
    {
        settingFilters = true;
        var section = Section.SelectedItem as string;
        int device = Device.SelectedIndex;
        var sections = new[] { Appearance.Translate("All categories") }.Concat((Profile?.Catalog ?? []).Select(x => x.Section).Distinct()).ToArray();
        Section.ItemsSource = sections;
        Section.SelectedIndex = Math.Max(0, Array.IndexOf(sections, section));
        Section.IsVisible = FullCatalog;
        Device.ItemsSource = new[] { "Keyboard", "Mouse", "Gamepad" }.Concat(Enumerable.Range(1, 8)
            .Select(i => $"Joystick {i}" + (Profile?.Sticks?.GetValueOrDefault($"js{i}") is string name ? " · " + name : ""))).ToArray();
        Device.SelectedIndex = FullCatalog ? Math.Max(0, device) : 0;
        Device.IsEnabled = FullCatalog;
        settingFilters = false;
        FindInput.IsVisible = ActionEditor.IsVisible = Search.IsVisible = Conflicts.IsVisible = KeyView.SelectedIndex < 2;
        ControllerView.IsVisible = KeyView.SelectedIndex == 2;
        ProfileView.IsVisible = KeyView.SelectedIndex == 3;
        ResetProfileTools();
        if (Profile?.Error != null) KeyStatus.Text = Profile.Error;
        ListActions(id);
        ShowShortcuts();
    }

    private void SearchKeys(object? sender, TextChangedEventArgs e)
    {
        if (Search.Text != exactInput) exactInput = null;
        ListActions(Selected?.Id);
    }

    private void FindBinding(object? sender,RoutedEventArgs e)
    {
        if (finding) { DiscardEdit(); return; }
        if (!FullCatalog) KeyView.SelectedIndex=1;
        Section.SelectedIndex=0;
        Conflicts.IsChecked=false;
        DiscardEdit();
        FindInput.Focus();
        finding=recording=soloModifier=true;
        FindInput.Content=Appearance.Translate("Cancel");
        BeginInputCapture();
        RefreshEnabled();
        KeyStatus.Text=PendingKey.Text;
    }
    private void FilterKeys(object? sender, RoutedEventArgs e) => ListActions(Selected?.Id);

    private void ListActions(string? id)
    {
        var query = Search.Text?.Trim() ?? "";
        var map = Selected?.Map;
        var actions = VisibleActions;
        var duplicates = actions.Where(a => InputOf(a) != null).ToLookup(a => (a.Map, a.Mode, InputOf(a)));
        var rows = actions.Where(a => !FullCatalog || Section.SelectedIndex <= 0 || a.Section == Section.SelectedItem as string)
            .Select(a => !FullCatalog ? a : a with
            {
                Keys = InputOf(a), Yours = a.Overrides?.Contains(Slot) == true,
                Clash = duplicates[(a.Map, a.Mode, InputOf(a))].Where(b => b.Id != a.Id).Select(b => b.Label).ToArray()
            })
            .Where(a => Conflicts.IsChecked != true || a.Clash.Length != 0)
            .Where(a => exactInput != null ? string.Equals(a.Keys,exactInput,StringComparison.OrdinalIgnoreCase) : $"{a.Label} {a.Id} {a.Group} {a.Map} {a.Keys} {string.Join(' ', a.Pads)}".Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(a => new ActionRow(a, !FullCatalog && favorites.Contains(a.Id))).OrderByDescending(a => a.Favorite).ToArray();
        ActionCount.Text = rows.Length == 1 ? Appearance.Translate("1 ACTION") : $"{rows.Length} {Appearance.Translate("ACTIONS")}";
        ActionList.ItemsSource = rows;
        ActionList.SelectedIndex = rows.Length == 0 ? -1 : Math.Max(0, Array.FindIndex(rows, r => r.Binding.Id == id && (map == null || r.Binding.Map == map)));
        if (Selected != null) ActionList.ScrollIntoView(ActionList.SelectedIndex);
        ShowSelection();
    }

    private void SelectAction(object? sender, SelectionChangedEventArgs e) => ShowSelection();

    private void ShowSelection()
    {
        var key = Selected;
        SelectedTitle.Text = key?.Label ?? Appearance.Translate("No action selected");
        ActionId.Text = FullCatalog && key != null ? $"{key.Group}  /  {key.Map}  /  {key.Id}" : key?.Id;
        InputEntry.IsVisible = FullCatalog && Slot != "kb1";
        Capture.Content = Slot switch { "kb1" => Appearance.Translate("Record keys"), "mo1" => Appearance.Translate("Record mouse"), _ => Appearance.Translate("Record input") };
        InputName.Text = "";
        InputName.ItemsSource = InputOptions(Slot);
        InputHelp.Text = Slot == "mo1" ? Appearance.Translate("Choose an axis or record a click or scroll.") :
            Appearance.Translate("Record a movement or enter an input name. The selected game slot determines where it is saved.");
        SendAction.IsVisible = Favorite.IsVisible = !FullCatalog;
        KeyInfo.Text = key == null ? "" : ActionRow.Format(key.Keys) + (key.Yours ? Appearance.Translate("  ·  Custom") : Appearance.Translate("  ·  Default")) +
            (key.Mode.Length > 0 ? "  ·  " + key.Mode : "") +
            (key.Pads.Length > 0 ? Environment.NewLine + string.Join(", ", key.Pads) : "");
        ConflictInfo.Text = key?.Clash.Length > 0 ? Appearance.Translate("Also bound to ") + string.Join(", ", key.Clash) : "";
        ConflictInfo.IsVisible = key?.Clash.Length > 0;
        Favorite.Content = key != null && favorites.Contains(key.Id) ? Appearance.Translate("Remove from quick controls") : Appearance.Translate("Add to quick controls");
        Permissions.Text = Profile switch
        {
            null => Appearance.Translate("Waiting for keybinds."),
            { Error: not null } p => p.Error,
            { Executable: null } => Appearance.Translate("No game build found. Showing packaged defaults."),
            { Saved: null } => Appearance.Translate("Start the game once to create actionmaps.xml."),
            { CanEdit: false } when latest.Keybinds?.Game == true => Appearance.Translate("Close the game before editing bindings."),
            { CanEdit: false } => Appearance.Translate("Enable SPOONER_ALLOW_GAME_WRITES=1 before launching to edit bindings."),
            _ when key?.Map == null => Appearance.Translate("No unique action map for this selection."),
            _ when Slot != "kb1" => Appearance.Translate("Apply saves this device only and creates a backup."),
            _ => Appearance.Translate("Record a key with up to two modifiers. Applying creates a backup.")
        };
        DiscardEdit();
    }

    private void RefreshEnabled()
    {
        Reload.IsEnabled = client.BaseAddress != null && !loadingKeys && !writingKeys;
        Builds.IsEnabled = KeyView.IsEnabled = ActionList.IsEnabled = !loadingKeys && !writingKeys;
        RefreshProfileTools();
        Favorite.IsEnabled = CanTrigger && !writingKeys && !loadingKeys;
        FindInput.IsEnabled = !loadingKeys && !writingKeys;
        EditKeys.IsEnabled = !finding && Profile?.CanEdit == true && Selected?.Map != null && !loadingKeys && !writingKeys;
        InputEntry.IsEnabled = EditKeys.IsEnabled;
        SendAction.IsEnabled = CanSend && CanTrigger;
        foreach (var board in ActiveBoards())
        {
            board.Shortcuts.IsEnabled = CanSend && draft == null;
            board.EnableCommands();
        }
    }

    private void ToggleFavorite(object? sender, RoutedEventArgs e)
    {
        if (!CanTrigger || Selected is not { } key) return;
        var next = new List<string>(favorites);
        if (!next.Remove(key.Id)) next.Add(key.Id);
        if (next.Count > 6) { KeyStatus.Text = Appearance.Translate("Remove a favorite first. Quick controls holds six actions."); return; }
        try { if (FavoritesPath is string path) WindowSettings.SaveJson(path, next); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { KeyStatus.Text = Appearance.Translate("Unable to save quick controls."); return; }
        favorites = next;
        KeyStatus.Text = Appearance.Translate("Favorites saved. Add Quick controls from Flight → Edit layout.");
        ShowProfile(key.Id);
    }

    private void ShowShortcuts()
    {
        RefreshDeckProfiles();
        foreach (var board in ActiveBoards()) PopulateShortcuts(board);
        RefreshEnabled();
    }

    private void PopulateShortcuts(InstrumentBoard board)
    {
        board.Shortcuts.Children.Clear();
        foreach (var id in favorites)
        {
            if (Profile?.Actions.FirstOrDefault(a => a.Id == id) is not { } action) continue;
            string label = action.Label == action.Id
                ? (id.StartsWith("v_") ? id[2..] : id).Replace('_', ' ') : action.Label;
            var button = new Button
            {
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                Margin = new Thickness(3), Padding = new Thickness(5),
                Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxLines = 3,
                    TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            ToolTip.SetTip(button, action.Label + " · " + ActionRow.Format(action.Keys));
            button.Click += async (_, _) => await TriggerAsync(action);
            board.Shortcuts.Children.Add(button);
        }
        board.SizeShortcuts();
        board.ShortcutStatus.Text = board.Shortcuts.Children.Count == 0 ? Appearance.Translate("Choose favorites in Keybinds.") :
            Profile?.Executable == null ? Appearance.Translate("Game API only") : Appearance.Translate("Keyboard profile · ") + Profile.Build;
    }

    private async void SendSelected(object? sender, RoutedEventArgs e)
    {
        if (CanTrigger && Selected != null) await TriggerAsync(Selected);
    }

    private async Task TriggerAsync(DesktopBinding action)
    {
        if (!CanSend || Profile is not { } profile) return;
        sendingKeys = true;
        RefreshEnabled();
        try { KeyStatus.Text = await input.Trigger(profile, action, lifetime.Token); }
        catch (Exception e) when (IsRequestError(e)) { KeyStatus.Text = Appearance.Translate("Action could not be confirmed."); }
        finally
        {
            foreach (var board in ActiveBoards()) board.ShortcutStatus.Text = KeyStatus.Text;
            sendingKeys = false;
            RefreshEnabled();
        }
    }

    private void StartCapture(object? sender, RoutedEventArgs e)
    {
        DiscardEdit();
        soloModifier = true;
        Capture.Focus();
        recording = true;
        BeginInputCapture();
        EditButtons.IsVisible = true;
        RefreshEnabled();
    }

    private void ReleaseModifier(object? sender, KeyEventArgs e)
    {
        if (recording && Slot == "kb1" && GameKeyboard.KeyName(e.PhysicalKey) is string name && modifiers.Remove(name)
            && FullCatalog && soloModifier && modifiers.Count == 0 && GameKeyboard.IsModifier(name)) Stage(name);
    }

    private void RecordKey(object? sender, KeyEventArgs e)
    {
        if (!recording) return;
        e.Handled = true;
        if (e.Key == Key.Escape) { DiscardEdit(); return; }
        if (Slot != "kb1") return;
        var name = GameKeyboard.KeyName(e.PhysicalKey);
        if (name == null || !GameKeyboard.IsModifier(name) || modifiers.Any(m => m != name)) soloModifier = false;
        if (name == null || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            PendingKey.Text = Appearance.Translate("Unsupported key. Try another combination.");
            return;
        }
        if (GameKeyboard.IsModifier(name))
        {
            if (!modifiers.Contains(name)) modifiers.Add(name);
            return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) != modifiers.Any(m => m.EndsWith("ctrl")) ||
            e.KeyModifiers.HasFlag(KeyModifiers.Shift) != modifiers.Any(m => m.EndsWith("shift")) ||
            e.KeyModifiers.HasFlag(KeyModifiers.Alt) != modifiers.Any(m => m.EndsWith("alt")))
        {
            PendingKey.Text = Appearance.Translate("Release all modifiers, then press the full combination.");
            return;
        }
        string chord = string.Join('+', modifiers.Append(name));
        if (GameKeyboard.Parse(chord) == null)
        {
            PendingKey.Text = Appearance.Translate("Use up to two modifiers and one key.");
            return;
        }
        Stage(chord);
    }

    private void StageClear(object? sender, RoutedEventArgs e) => Stage("");
    private void StageDefault(object? sender, RoutedEventArgs e) => Stage(null);
    private void CancelKeys(object? sender, RoutedEventArgs e) => DiscardEdit();

    private void DiscardEdit()
    {
        if (finding) { FindInput.Content=Appearance.Translate("Press to find"); KeyStatus.Text=""; }
        finding = recording = staged = false;
        MouseZone.IsVisible = false;
        MonitorControllers();
        candidate = null;
        modifiers.Clear();
        EditButtons.IsVisible = ApplyKey.IsEnabled = false;
        PendingKey.Text = "";
        RefreshEnabled();
    }

    private void Stage(string? keys)
    {
        if (finding)
        {
            DiscardEdit();
            if (string.IsNullOrEmpty(keys)) return;
            exactInput=keys;
            Search.Text=keys;
            ListActions(null);
            KeyStatus.Text=Appearance.Translate("Input")+" · "+Slot+" · "+ActionRow.Format(keys);
            return;
        }
        if (Profile == null || Selected == null) return;
        recording = false;
        MouseZone.IsVisible = false;
        MonitorControllers();
        staged = true;
        candidate = keys;
        PendingKey.Text = keys switch { null => Appearance.Translate("Restore the game default"), "" => Appearance.Translate("Remove ") + Slot + Appearance.Translate(" binding"), _ => ActionRow.Format(keys) };
        if (keys?.Length > 0 && VisibleActions.FirstOrDefault(a => a.Id != Selected.Id && (!FullCatalog || a.Map == Selected.Map) && InputOf(a) == keys &&
            a.Mode == Selected.Mode) is { } conflict) PendingKey.Text += Appearance.Translate(" · Also bound to ") + conflict.Label;
        EditButtons.IsVisible = ApplyKey.IsEnabled = true;
        RefreshEnabled();
    }

    private async void CommitKeys(object? sender, RoutedEventArgs e)
    {
        if (!staged || writingKeys || Profile is not { CanEdit: true } profile || Selected is not { Map: not null } key) return;
        writingKeys = true;
        var changes = new[] { new { map = key.Map, action = key.Id, kind = Slot[..2], inst = Slot[2] - '0', onlySlot = true, input = candidate } };
        DiscardEdit();
        try
        {
            using var response = await client.PostAsJsonAsync("api/keybinds/set",
                new { build = profile.Build, saved = profile.Saved, changes }, lifetime.Token);
            if (response.IsSuccessStatusCode) await LoadKeysAsync("Binding saved. A backup was created.");
            else if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
                await LoadKeysAsync("The profile changed or is locked. Review the refreshed bindings.");
            else KeyStatus.Text = Appearance.Translate("Could not save this binding. Check game write permissions.");
        }
        catch (Exception ex) when (IsRequestError(ex)) { KeyStatus.Text = Appearance.Translate("Save could not be confirmed. Refresh the bindings."); }
        finally { writingKeys = false; RefreshEnabled(); }
    }
}
