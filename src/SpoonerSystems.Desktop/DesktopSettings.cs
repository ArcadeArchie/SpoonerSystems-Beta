using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings : IDisposable
{
    private readonly MainWindow main;
    private readonly Dictionary<string,(Button Button,ScrollViewer View)> pages = [];
    private readonly VoiceAlerts alerts = new();
    private readonly VoicePlayer player = new();
    internal readonly VoiceOptions Voice;
    private readonly Dictionary<string,CheckBox> enabled = [];
    private CheckBox audio = null!, capture = null!, low = null!, minimize = null!;
    private ComboBox packChoice = null!;
    private Button cockpit = null!;
    private string selected = "Connection";
    private bool connected, disposed;
    private readonly TextBlock audioState = Label("");
    private readonly TextBlock activity = Label("");
    private HttpClient Client => main.Feeds;

    internal DesktopSettings(MainWindow window)
    {
        main = window;
        Voice = main.ReadDesk<VoiceOptions>("voice");
        Voice.Custom ??= [];
        Voice.Muted ??= [];
        Add("Connection", null);
        Add("Voice", VoicePanel());
        Add("Display", DisplayPanel());
        Add("Setup", SetupPanel());
        Add("Devices", DevicePanel());
        Add("Social", SocialPanel());
        Add("Orgs", OrgPanel());
        Add("Performance", PerformancePanel());
        Add("Support", SupportPanel());
        pages[selected].Button.Classes.Add("primary");
        main.FindSetting.TextChanged+=(_,_)=>FindSettings();
    }

    private static TextBlock Label(string text, string style = "muted") => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Classes = { style }, VerticalAlignment = VerticalAlignment.Center
    };
    private static Button Command(string name, Action run, bool primary = false)
    {
        var b = new Button { Content = Appearance.Translate(name) };
        if (primary) b.Classes.Add("primary");
        b.Click += (_,_) => run();
        return b;
    }
    private static WrapPanel Row(params Control[] controls)
    {
        var row = new WrapPanel();
        foreach (var c in controls) { c.Margin = new Thickness(0,0,10,5); row.Children.Add(c); }
        return row;
    }
    private static StackPanel Stack(params Control[] controls)
    {
        var stack = new StackPanel { Spacing = 10 };
        foreach (var c in controls) stack.Children.Add(c);
        return stack;
    }
    private static Border Card(string title, params Control[] content) => new()
        { Classes = { "panel" }, Child = Stack([Label(Appearance.Translate(title),"section"), ..content]) };
    private static CheckBox Check(string title, bool value, Action<bool> set)
    {
        var box = new CheckBox { Content = Appearance.Translate(title), IsChecked = value };
        box.IsCheckedChanged += (_,_) => set(box.IsChecked == true);
        return box;
    }
    private static ComboBox Choice(string title, string[] items, int index, Action<int> set)
    {
        var combo = new ComboBox { ItemsSource = items, SelectedIndex = Math.Clamp(index,0,Math.Max(0,items.Length-1)), MinWidth = 115 };
        Avalonia.Automation.AutomationProperties.SetName(combo,title);
        combo.SelectionChanged += (_,_) => { if (combo.SelectedIndex >= 0) set(combo.SelectedIndex); };
        return combo;
    }
    private void Add(string name, Control? content)
    {
        var b = Command(name,() => Select(name));
        b.Classes.Add("tool");
        b.Margin = new Thickness(0,0,6,2);
        main.SettingsMenu.Children.Add(b);
        pages[name] = (b, new ScrollViewer { Content = content });
    }

    internal void Select(string name)
    {
        pages[selected].Button.Classes.Remove("primary");
        selected = name;
        pages[name].Button.Classes.Add("primary");
        main.ConnectionSettings.IsVisible = name == "Connection";
        main.SettingsBody.IsVisible = name != "Connection";
        main.SettingsBody.Content = name == "Connection" ? null : pages[name].View;
        if (!main.SystemsPage.IsSelected) main.SystemsPage.IsSelected = true;
        else PageChanged();
    }

    internal void PageChanged()
    {
        if (!main.SystemsPage.IsSelected || !connected) return;
        if (selected == "Devices" && browserEnabled) RefreshDevices();
        if (selected == "Setup") RefreshPaths();
        if (selected == "Support") RefreshSupport();
    }

    internal void Connected()
    {
        connected = true;
        main.ShowService.IsCheckedChanged += (_,_) => SyncVoice();
        if (browserEnabled && Environment.GetEnvironmentVariable("SPOONER_SOCIAL_BIND") != null) { SyncVoice(); ChoosePublisher(); }
        PageChanged();
        CheckPending();
    }

    private async Task<JsonElement> Request(string path, object? body = null)
    {
        if (!connected) throw new HttpRequestException(Appearance.Translate("Waiting for the local server."));
        using var response = body == null ? await Client.GetAsync("api/"+path,main.Stop) :
            await Client.PostAsJsonAsync("api/"+path,body,main.Stop);
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            throw new HttpRequestException(Appearance.Translate("Permission denied. Game file changes require SPOONER_ALLOW_GAME_WRITES=1."));
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(main.Stop);
    }

    private async void Run(TextBlock state, Func<Task> work)
    {
        if (disposed) return;
        try { await work(); }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException or IOException
            or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception
            or InvalidDataException or System.Security.Cryptography.CryptographicException or FormatException)
        { if (!disposed) state.Text = e.GetBaseException().Message; }
    }

    internal void Tick(Snapshot snapshot, bool service)
    {
        if (disposed) return;
        var now = Environment.TickCount64 / 1000d;
        if (alerts.Tick(snapshot.Live, Voice,now,service,player.Playing) is { } sound)
            Play(sound);
        if (connected)
        {
            if (relay.PartyCode!=null)
                relay.SharedState = shareFleet.IsChecked==true && snapshot.Live is {} live ? new
                { ship=live.Vehicle?.Name,model=live.Vehicle?.ClassName?.ToLowerInvariant(),loc=live.Actor?.Location,
                  shard=live.Game?.Shard,sys=StarAtlas.Locate(snapshot,DateTimeOffset.UtcNow.ToUnixTimeSeconds())?.SystemId,foot=live.Vehicle==null } : new {};
            DeviceTick(snapshot,now,service);
            PerformanceTick(snapshot,now);
            SupportTick(now);
        }
    }

    private void SaveVoice()
    {
        if (!Voice.Enabled) player.Dispose();
        main.Keep("voice",Voice);
        if (connected) SyncVoice();
    }
    private void Play(string id) => audioState.Text = player.Play(Voice,id,alerts.DangerClip) ??
        $"{Appearance.Translate("Playing")} · {VoiceAlerts.Warnings.First(x => x.Id == id).Title}";
    internal void ToggleVoice() => audio.IsChecked = !Voice.Enabled;
    internal void ToggleCapture() => capture.IsChecked = !main.Shell.Exclude;
    internal void TrayAvailable() => minimize.IsEnabled = cockpit.IsEnabled = true;

    private Control VoicePanel()
    {
        audio = Check("Enable voice alerts", Voice.Enabled, v => { Voice.Enabled = v; SaveVoice(); });
        low = Check("Low flying · mute terrain and pull up", Voice.LowFly, v => { Voice.LowFly = v; SaveVoice(); });
        var packs = VoicePlayer.Packs;
        var devices = new[] { "System default" }.Concat(VoicePlayer.Devices()).ToArray();
        var volume = new Slider { Width = 165, Minimum = 0, Maximum = 100, Value = Math.Clamp(Voice.Volume,0,100) };
        var percent = Label($"{volume.Value:0}%");
        volume.ValueChanged += (_,_) => { Voice.Volume = (int)volume.Value; percent.Text = Voice.Volume+"%"; SaveVoice(); };
        var upper = Card("Voice alerts",
            Row(audio,low),
            Row(Label(Appearance.Translate("Voice")), packChoice = Choice("Voice pack",packs,Array.IndexOf(packs,Voice.Pack),i => { Voice.Pack = packs[i]; SaveVoice(); }),
                Label(Appearance.Translate("Output")), Choice("Playback device",devices,Array.IndexOf(devices,Voice.Device),i => { Voice.Device = i==0 ? "" : devices[i]; SaveVoice(); })),
            Row(Label(Appearance.Translate("Volume")), volume,percent,Label(Appearance.Translate("Pace")), Choice("Pace",["Calm","Normal","Urgent"],Voice.Pace,i => { Voice.Pace = i; SaveVoice(); }),
                Label(Appearance.Translate("Repeat")),Choice("Repeat",["Less often","Steady","More often","Once"],Voice.Repeat,i => { Voice.Repeat = i; SaveVoice(); }),
                Command("Stop",player.Dispose)),audioState);
        var list = Stack();
        foreach (var w in VoiceAlerts.Warnings)
        {
            var box = Check(w.Title,!Voice.Muted.Contains(w.Id),v =>
            {
                if (v) Voice.Muted.Remove(w.Id); else Voice.Muted.Add(w.Id);
                SaveVoice();
            });
            enabled[w.Id] = box;
            box.Width = 195;
            var clip = Label(Path.GetFileName(Voice.Custom.GetValueOrDefault(w.Id)) ?? Appearance.Translate("Voice pack"));
            var custom = Command("Choose file",() => Run(audioState,async () =>
            {
                var files = await main.StorageProvider.OpenFilePickerAsync(new() { Title = Appearance.Translate("Choose a local sound"),
                    FileTypeFilter = [new FilePickerFileType("MP3 or WAV") { Patterns = ["*.mp3","*.wav"] }] });
                if (files.FirstOrDefault()?.TryGetLocalPath() is not string path || path.StartsWith(@"\\") ||
                    Path.GetExtension(path).ToLowerInvariant() is not (".wav" or ".mp3")) return;
                Voice.Custom[w.Id] = path;
                clip.Text = Path.GetFileName(path);
                SaveVoice();
            }));
            list.Children.Add(Row(box,Command("Test",() => Play(w.Id)),custom,
                Command("Reset",() => { Voice.Custom.Remove(w.Id); clip.Text = Appearance.Translate("Voice pack"); SaveVoice(); }),clip));
        }
        return Stack(upper, Card("Warning sounds", Label(Appearance.Translate("Alerts use live telemetry. Enable the service reminder under Connection to hear it. Test plays even when alerts are off.")),list));
    }

    private Control DisplayPanel()
    {
        capture = Check("Exclude dashboard and instruments from capture",main.Shell.Exclude,main.CapturePolicy);
        minimize = Check("Minimize to tray",main.Shell.ToTray,v => { main.Shell.ToTray = v; main.SaveShell(); });
        cockpit = Command("Lock cockpit",() => main.Cockpit(true));
        cockpit.IsEnabled = minimize.IsEnabled = false;
        var tabs = Row();
        foreach (var tab in main.Pages.Items.OfType<TabItem>().Where(t => t != main.SystemsPage && t != main.FlightPage))
        {
            var box = Check(tab.Header?.ToString() ?? tab.Name!,tab.IsVisible,v =>
            {
                tab.IsVisible = v;
                if (v) main.Shell.Hidden.Remove(tab.Name!); else main.Shell.Hidden.Add(tab.Name!);
                main.SaveShell();
            });
            box.Margin = new(0,0,18,4);
            tabs.Children.Add(box);
        }
        return Stack(Card("Window and capture",Row(minimize,capture),
            Check("Lite mode · replace 3D panels with ship and equipment readings",main.Shell.Lite,main.SetLite),
            Check("Select the widest cockpit display on startup",main.Shell.Automatic,v =>
            { main.Shell.Automatic = v; main.SaveShell(); if (v) main.AutoScreen(); }),
            main.DisplayPicker(),
            Row(Command("Identify screens",main.IdentifyScreens),Command("Move to display",() => MainWindow.DisplayMenu(main,pages["Display"].Button)),
                cockpit,Command("Unlock instruments",main.UnlockPanels),Command("Hide instruments",() => main.SetPanelsHidden(true))),
            Label(Appearance.Translate("Cockpit lock lets clicks pass through. Click the tray icon to unlock. Capture exclusion depends on the recorder. Flight inputs stay visible in recordings."))),
            Card("Landing camera", Check("Open with landing gear and close after touchdown",main.Shell.AutoLanding,
                v=>{ main.Shell.AutoLanding=v; main.SaveShell(); }),
                Row(main.Pages.Items.OfType<TabItem>().Where(tab=>tab!=main.SystemsPage && tab!=main.KeysPage)
                    .Select(tab=>(Control)Check(tab.Header?.ToString()??tab.Name!,main.Shell.LandingPages.Contains(tab.Name!),v=>
                    {
                        if(v) main.Shell.LandingPages.Add(tab.Name!); else main.Shell.LandingPages.Remove(tab.Name!);
                        main.SaveShell();
                    })).ToArray())),
            Card("Visible tabs",tabs,Label(Appearance.Translate("Flight and Systems are always available."))), AppearancePanel());
    }

    public void Dispose()
    {
        disposed = true;
        signing?.Cancel();
        relay.Dispose();
        player.Dispose();
        qr?.Dispose();
    }
}
