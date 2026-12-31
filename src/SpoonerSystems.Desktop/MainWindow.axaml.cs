using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace SpoonerSystems.Desktop;

public sealed partial class MainWindow : Window
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly HttpClient client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(4) };
    private Snapshot latest = new();
    private bool preview, editing, loaded;
    internal bool IsPreview => preview;
    private WindowState previous;
    private WindowSettings? settings;
    private string? contractsKey;
    private static readonly JsonSerializerOptions MissionFields = new() { IgnoreReadOnlyProperties = true };
    private readonly string? settingsPath;
    internal string? DataFile(string name) => settingsPath == null ? null : Path.Combine(Path.GetDirectoryName(settingsPath)!,name);
    internal DesktopSettings Preferences { get; }

    public MainWindow() : this(WindowSettings.FilePath) { }

    internal MainWindow(string? path)
    {
        InitializeComponent();
        foreach (var tab in Pages.Items.OfType<TabItem>())
            if (tab.Header is string header) tab.Header = Appearance.Translate(header);
        Appearance.Apply(this);
        settingsPath = path;
        InitializeOperations();
        InitializeLayout();
        InitializeKeys();
        InitializeShell();
        InitializePanels();
        InitializeOverlays();
        Preferences = new(this);
        if (path != null && WindowSettings.Load(path) is { } saved)
        {
            settings = saved;
            saved.Apply(this);
            Pin.IsChecked = Topmost;
            Follow.IsChecked = saved.AutoPage;
        }
        PositionChanged += (_, _) => RememberBounds();
        SizeChanged += (_, e) =>
        {
            Classes.Set("narrow", e.NewSize.Width < 1080);
            RememberBounds();
        };
        Pages.SelectionChanged += (_, e) =>
        {
            if (e.Source != Pages) return;
            Preferences.PageChanged();
            if (HangarPage.IsSelected) { if (HangarPage.Content == null) HangarPage.Content = BuildHangar(); else refreshHangar?.Invoke(); }
            if (SalvagePage.IsSelected) { if (SalvagePage.Content == null) SalvagePage.Content = BuildSalvage(); else refreshSalvage?.Invoke(); }
            if (DeckPage.IsSelected) RefreshDeck();
            if (!CustomPage.IsSelected) ClosePageTools(this, e);
            if (FlightPage.IsSelected || CustomPage.IsSelected || FootPage.IsSelected || GroundPage.IsSelected || MfdPage.IsSelected)
            {
                LoadBoard();
                ShowSnapshot(latest);
            }
            else if (preview) SetPreview(false);
            if (!KeysPage.IsSelected) DiscardEdit();
            if (BlueprintPage.IsSelected || MiningPage.IsSelected) Recipes.Sync(latest.BpT, true);
            if (MiningPage.IsSelected) Mining.Activate(latest);
            else Mining.CheckScanner();
            if (MapPage.IsSelected) Navigation.Update(latest, true);
            MonitorControllers();
        };
        ShowSnapshot(latest);
        EnableSettings();
    }

    private void MinimizeDashboard(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void RememberBounds()
    {
        if (IsVisible && WindowState == WindowState.Normal && Bounds.Width >= MinWidth && Bounds.Height >= MinHeight)
            settings = new(Bounds.Width, Bounds.Height, Position.X, Position.Y, Topmost, false);
    }

    protected override void OnClosed(EventArgs e)
    {
        tray?.Dispose();
        Preferences.Dispose();
        ClosePanels();
        StopOverlays();
        lifetime.Cancel();
        Feeds.Dispose();
        client.Dispose();
        if (settingsPath != null && settings != null)
        {
            try
            {
                var state = WindowState == WindowState.FullScreen ? previous : WindowState;
                (settings with { Pinned = Topmost, Maximized = state == WindowState.Maximized, AutoPage = Follow.IsChecked == true }).Save(settingsPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.WriteLine(ex.Message); }
        }
        base.OnClosed(e);
    }

    internal async Task ConnectAsync(Task<Uri> startup)
    {
        var token = lifetime.Token;
        try
        {
            client.BaseAddress = await startup;
            token.ThrowIfCancellationRequested();
            Feeds.BaseAddress = client.BaseAddress;
            Preferences.Connected();
            SocialWeb.IsVisible = Web.IsVisible = SocialWeb.IsEnabled = Web.IsEnabled =
                Server.DashboardServer.BrowserEnabled;
            await RefreshLinkAsync();
            while (!token.IsCancellationRequested)
            {
                int interval = 1000;
                try
                {
                    var snapshot = await client.GetFromJsonAsync<Snapshot>("api/state", token) ?? throw new JsonException();
                    ShowSnapshot(snapshot);
                    if (snapshot.Live != null && (overlay.Route != null || WindowState != WindowState.Minimized ||
                        Floating.Any(w => w.WindowState != WindowState.Minimized))) interval = 200;
                    if (!loaded && !editing) await RefreshLinkAsync();
                }
                catch (Exception e) when (IsRequestError(e) && !token.IsCancellationRequested)
                {
                    ShowSnapshot(new());
                    Status.Text = Appearance.Translate("Local dashboard unavailable. Retrying…");
                }
                await Task.Delay(interval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            SignalText.Foreground = DashboardTheme.Red;
            SignalText.Text = Appearance.Translate("OFFLINE");
            Status.Text = Appearance.Translate("Could not start the dashboard. ") + e.GetBaseException().Message;
        }
    }

    private static bool IsRequestError(Exception e) => e is HttpRequestException or JsonException or OperationCanceledException;

    internal void ShowSnapshot(Snapshot snapshot)
    {
        latest = snapshot;
        if (snapshot.Live != null) preview = false;
        UpdateKeys(snapshot);
        var readings = new Readings(preview ? PreviewFor(ActiveDashboard) : snapshot);
        if (FollowActivity(readings)) return;
        DataContext = readings;
        foreach (var panel in Floating) panel.DataContext = readings;
        bool live = snapshot.Live != null;
        SignalText.Foreground = live ? DashboardTheme.Green : preview ? DashboardTheme.Cyan : DashboardTheme.Amber;
        SignalText.Text = preview ? Appearance.Translate("PREVIEW") : live ? "LIVE" : Appearance.Translate("STANDBY");
        Demo.IsVisible = !live;
        UpdateInstrumentHeader(readings, live);
        if (client.BaseAddress != null && Environment.TickCount64 >= feedbackUntil)
            Status.Text = $"{Appearance.Translate("Local server")}   /   {client.BaseAddress.Authority}     ·     " +
                (live ? $"{readings.Fps} FPS     ·     {readings.Ping} ms" : Appearance.Translate("Waiting for game telemetry"));

        Trade.CheckReminder();
        if (BlueprintPage.IsSelected || MiningPage.IsSelected) Recipes.Sync(snapshot.BpT);
        Mining.Tick(snapshot);
        if (SalvagePage.IsSelected) checkWreck?.Invoke();
        Navigation.Track(snapshot);
        if (MapPage.IsSelected) Navigation.Update(snapshot);
        UpdateOverlays(snapshot);
        var jobs = snapshot.Helper?.Missions ?? [];
        var tracked = snapshot.Live?.Actor?.Contract;
        UpdateProgress(tracked);
        Current.IsVisible = !string.IsNullOrEmpty(tracked?.Title);
        TrackedTitle.Text = tracked?.Title;
        Objective.Text = tracked?.Objective;
        Restore.IsVisible = snapshot.Helper?.Removed?.N > 0;
        var key = JsonSerializer.Serialize(jobs, MissionFields);
        if (contractsKey == key) return;
        contractsKey = key;
        UpdateContracts(jobs);
    }

    private void SetPreview(bool enabled)
    {
        preview = enabled;
        ShowSnapshot(latest);
    }

    private void TogglePreview(object? sender, RoutedEventArgs e) => SetPreview(!preview);
    private void OpenConnection(object? sender, RoutedEventArgs e) => Preferences.Select("Connection");
    private void TogglePin(object? sender, RoutedEventArgs e) => Topmost = Pin.IsChecked == true;

    private void ToggleFullscreen(object? sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.FullScreen) WindowState = previous;
        else
        {
            previous = WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && PageTools.IsVisible)
        {
            ClosePageTools(this, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && LayoutTools.IsVisible)
        {
            CancelPanels(this, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11 || e.Key == Key.Escape && WindowState == WindowState.FullScreen)
        {
            ToggleFullscreen(this, e);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    private void OpenWeb(object? sender, RoutedEventArgs e)
    {
        if (client.BaseAddress is not { IsLoopback: true } url) return;
        if (sender == SocialWeb) url = new Uri(url,"?relay");
        try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { Status.Text = $"{Appearance.Translate("Open")} {url} {Appearance.Translate("in a browser.")}"; }
    }

    private void EnableSettings()
    {
        Host.IsEnabled = Code.IsEnabled = Save.IsEnabled = loaded && !editing;
        Clear.IsEnabled = loaded && !editing && hasSavedCode;
    }

    private bool hasSavedCode;
    private async Task RefreshLinkAsync()
    {
        try
        {
            var link = await client.GetFromJsonAsync<Link>("api/telemetry/link", lifetime.Token) ?? throw new JsonException();
            Host.Text = link.Host;
            hasSavedCode = link.Typed;
            Credential.Text = link.Using switch
            {
                "game" => Appearance.Translate("Using the passphrase from game settings."),
                "typed" => Appearance.Translate("Using the saved passphrase. Leave blank to keep it for this host."),
                _ => Appearance.Translate("For a local game, the server checks your game settings first.")
            };
            loaded = true;
            Notice.Text = "";
        }
        catch (Exception e) when (IsRequestError(e)) { Notice.Text = Appearance.Translate("Could not read the telemetry settings."); }
        EnableSettings();
    }

    private async Task SaveAsync(bool clear)
    {
        if (!loaded || editing) return;
        editing = true;
        EnableSettings();
        try
        {
            object body = clear ? new { clear = true } : new { host = Host.Text ?? "", code = Code.Text ?? "" };
            Code.Text = "";
            using var response = await client.PostAsJsonAsync("api/telemetry/link", body, lifetime.Token);
            response.EnsureSuccessStatusCode();
            var link = await response.Content.ReadFromJsonAsync<Link>(lifetime.Token) ?? throw new JsonException();
            if (link.Error != null) { Notice.Text = link.Error; return; }
            await RefreshLinkAsync();
            if (string.IsNullOrEmpty(Notice.Text)) Notice.Text = clear ? Appearance.Translate("Saved code removed.") : Appearance.Translate("Settings saved. Reconnecting…");
        }
        catch (Exception e) when (IsRequestError(e)) { Notice.Text = Appearance.Translate("Unable to update telemetry settings."); }
        finally { editing = false; EnableSettings(); }
    }

    private async void SaveLink(object? sender, RoutedEventArgs e) => await SaveAsync(false);
    private async void ClearCode(object? sender, RoutedEventArgs e) => await SaveAsync(true);

    private async Task ChangeContractsAsync(object body)
    {
        try
        {
            using var response = await client.PostAsJsonAsync("api/contracts/remove", body, lifetime.Token);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception e) when (IsRequestError(e)) { Status.Text = Appearance.Translate("Could not change contract visibility."); }
    }

    private async void HideContract(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mid }) await ChangeContractsAsync(new { mid });
    }

    private async void RestoreContracts(object? sender, RoutedEventArgs e) => await ChangeContractsAsync(new { back = true });
}
