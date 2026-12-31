using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    private readonly TextBlock setupState = Label(Appearance.Translate("Waiting for game discovery"));
    private readonly StackPanel paths = Stack();
    private readonly TextBox folder = new() { PlaceholderText = Appearance.Translate("StarCitizen folder containing LIVE or PTU"), Width = 480 };
    private readonly StackPanel confirm = Stack();
    private StackPanel wizard = null!;
    private readonly TextBlock step = Label("");
    private Button advance = null!;
    private int stage;
    private int generation;

    internal void StartWizard()
    {
        stage = 0;
        wizard.IsVisible = true;
        Select("Setup");
        ShowStage();
    }

    private void ShowStage()
    {
        step.Text = stage switch
        {
            0 => Appearance.Translate("1 / 3    Find your game folders below. You can also use the dashboard without a local installation."),
            1 => Appearance.Translate("2 / 3    Enter a host or passphrase in Connection if needed. The local game is the default."),
            _ => Appearance.Translate("3 / 3    Choose sound and display preferences. Voice alerts and device access start off.")
        };
        advance.Content = stage == 2 ? Appearance.Translate("Finish") : Appearance.Translate("Next");
    }

    private void Finish()
    {
        main.Shell.Completed = true;
        main.SaveShell();
        wizard.IsVisible = false;
        main.FlightPage.IsSelected = true;
    }

    private Control SetupPanel()
    {
        advance = Command("Next",() => { if (stage == 2) Finish(); else { stage++; ShowStage(); } },true);
        wizard = Stack(Card("Welcome to Spooner Systems",step,Row(advance,Command("Connection",() => Select("Connection")),
            Command("Voice",() => Select("Voice")),Command("Display",() => Select("Display")),Command("Skip setup",Finish))));
        wizard.IsVisible = false;
        return Stack(wizard,Card("Game installations",Row(Command("Refresh",() => RefreshPaths()),Command("Find installations",() => RefreshPaths(true)),
            Command("Show setup guide",StartWizard)),paths,
            Row(folder, Command("Browse",() => Run(setupState,async () =>
            {
                var picks = await main.StorageProvider.OpenFolderPickerAsync(new() { Title = Appearance.Translate("Choose StarCitizen or a build folder") });
                if (picks.FirstOrDefault()?.TryGetLocalPath() is string path) folder.Text = path;
            })),Command("Check and add",() => ChangeRoot(folder.Text,true),true)),setupState),
            Card("Telemetry configuration",
                Label(Appearance.Translate("For 5.0 or later, enable telemetry in the game settings. Legacy builds use USER.cfg. File edits require SPOONER_ALLOW_GAME_WRITES=1.")),
                Row(Command("Enable legacy telemetry",() => AskEdit(false)),Command("Clean obsolete 5.0 lines",() => AskEdit(true))),confirm),
            ImportPanel());
    }

    private void RefreshPaths(bool find = false)
    {
        var serial = ++generation;
        setupState.Text = find ? Appearance.Translate("Searching common installation folders…") : Appearance.Translate("Checking folders…");
        Run(setupState,async () =>
        {
            var data = await Request(find ? "paths?find=1" : "paths");
            if (serial != generation) return;
            paths.Children.Clear();
            foreach (var item in data.Rows(find ? "found" : "roots"))
            {
                var path = item.Str("path");
                paths.Children.Add(Row(Command(find ? "Add" : "Forget",() => ChangeRoot(path,find)),Label(path)));
                if (item.Field("builds").ValueKind == JsonValueKind.Object)
                    foreach (var entry in item.Field("builds").EnumerateObject())
                    {
                        var b = entry.Value;
                        paths.Children.Add(Label($"  {entry.Name}   ·   {b.Str("version")}   {b.Str("says")}"));
                    }
                if (item.Field("ok").ValueKind != JsonValueKind.True) paths.Children.Add(Label(Appearance.Translate("Game executable not found.")));
            }
            setupState.Text = paths.Children.Count == 0 ? Appearance.Translate("No builds found. Browse to your game folder.") :
                find ? Appearance.Translate("Select Add to save a discovered folder.") : Appearance.Translate("Default and running builds are detected automatically. Forget removes saved paths only.");
        });
    }

    private void ChangeRoot(string? path,bool add)
    {
        if (string.IsNullOrWhiteSpace(path)) { setupState.Text = Appearance.Translate("Choose a folder first."); return; }
        Run(setupState,async () =>
        {
            if (add)
            {
                var result = await Request("paths?check="+Uri.EscapeDataString(path.Trim()));
                if (result.Field("ok").ValueKind != JsonValueKind.True) { setupState.Text = Appearance.Translate("No Star Citizen executable found."); return; }
                path = result.Str("path");
            }
            var config = await Request("config");
            var roots = config.Rows("gameRoots").Select(r => r.ToString()).ToList();
            if (roots.Count == 0 && config.Str("gameRoot") != "") roots.Add(config.Str("gameRoot"));
            roots.RemoveAll(p => string.Equals(p,path,StringComparison.OrdinalIgnoreCase));
            if (add) roots.Insert(0,path);
            await Request("desktop/preferences",new {gameRoots=roots,gameRoot=""});
            folder.Text = "";
            RefreshPaths();
        });
    }

    private void AskEdit(bool clean)
    {
        confirm.Children.Clear();
        var message = Label(clean ? Appearance.Translate("Remove legacy gRPC settings from all detected 5.0 builds?") :
            Appearance.Translate("Write telemetry settings to all detected legacy builds? The server creates backups of existing files."));
        confirm.Children.Add(message);
        confirm.Children.Add(Row(Command("Confirm",() => Run(message,async () =>
        {
            confirm.Children.RemoveAt(1);
            var result = await Request("telemetry/"+(clean ? "old-lines" : "enable"),new {});
            var done = string.Join(", ",result.Rows("done"));
            message.Text = (done == "" ? Appearance.Translate("No changes.") : $"{Appearance.Translate("Changed")} {done}. {Appearance.Translate("Restart the game to apply.")}") +
                " "+string.Join(", ",result.Rows("failed"));
            RefreshPaths();
        }),true),Command("Cancel",confirm.Children.Clear)));
    }
}
