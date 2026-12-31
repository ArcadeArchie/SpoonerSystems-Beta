using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    internal static VoiceOptions? LegacyVoice(JsonElement config, string[] packs)
    {
        if (config.Field("voice").ValueKind != JsonValueKind.String &&
            config.Field("voiceWas").ValueKind != JsonValueKind.String &&
            config.Field("voiceOff").ValueKind != JsonValueKind.Object &&
            config.Field("lowFly").ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
        var pack = new[] {config.Str("voice"),config.Str("voiceWas")}.FirstOrDefault(packs.Contains);
        var options = new VoiceOptions { Pack=pack ?? "daniel", LowFly=config.Field("lowFly").ValueKind == JsonValueKind.True };
        foreach (var warning in VoiceAlerts.Warnings)
            if (config.Field("voiceOff").Field(warning.Id).ValueKind == JsonValueKind.True)
                options.Muted.Add(warning.Id);
        return options;
    }

    private Control ImportPanel()
    {
        var status = Label("");
        var actions = Stack();
        var pick = Command("Choose old data folder",() => Run(status,async () =>
        {
            var folders = await main.StorageProvider.OpenFolderPickerAsync(new() {Title=Appearance.Translate("Choose the original Spooner data folder")});
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not string root) return;
            actions.Children.Clear();
            status.Text = root;
            foreach (var name in new[] {"markers","blueprints-kept","wheel-used","config"})
            {
                var file = new FileInfo(Path.Combine(root,name+".json"));
                if (!file.Exists || file.Length is <= 0 or > 3_900_000 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                bool voice = name == "config";
                string target = voice ? "desktop.voice.json" : file.Name;
                if (File.Exists(main.DataFile(target))) continue;
                var button = new Button { Content = voice ? Appearance.Translate("Import voice preferences") : Appearance.Translate("Import ")+file.Name };
                button.Click += (_,_) => Run(status,async () =>
                {
                    if (!button.IsEnabled) return;
                    button.IsEnabled = false;
                    try
                    {
                        using var stream = file.OpenRead();
                        if (stream.Length > 3_900_000) throw new InvalidDataException(Appearance.Translate("File too large."));
                        var data = await JsonSerializer.DeserializeAsync<JsonElement>(stream,cancellationToken:main.Stop);
                        if (voice)
                        {
                            var options = LegacyVoice(data,VoicePlayer.Packs);
                            if (options == null) { status.Text=Appearance.Translate("No compatible voice settings."); return; }
                            if (File.Exists(main.DataFile(target))) { status.Text=Appearance.Translate("Existing preferences kept."); return; }
                            int index = Array.IndexOf(packChoice.Items.Cast<string>().ToArray(),options.Pack);
                            if (index >= 0) packChoice.SelectedIndex = index;
                            low.IsChecked = options.LowFly;
                            foreach (var (id,box) in enabled) box.IsChecked = !options.Muted.Contains(id);
                            if (!main.Keep("voice",Voice)) { button.IsEnabled=true; return; }
                        }
                        else if ((await Request("desktop/import",new {name,data})).Field("imported").ValueKind != JsonValueKind.True)
                        { status.Text=Appearance.Translate("Existing data kept."); return; }
                        status.Text = Appearance.Translate("Imported ")+target+Appearance.Translate(". Restart for all views to refresh.");
                    }
                    catch { button.IsEnabled=true; throw; }
                });
                actions.Children.Add(button);
            }
            if (actions.Children.Count == 0) status.Text=Appearance.Translate("No new compatible files in that folder.");
        }));
        return Card("Import from an earlier installation",
            Label(Appearance.Translate("Choose what to copy. Existing files are skipped. Accounts, connections, custom paths and credentials stay behind. Voice alerts remain off.")),
            pick,actions,status);
    }
}
