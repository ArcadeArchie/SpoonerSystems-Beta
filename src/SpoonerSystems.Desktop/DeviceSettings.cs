using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using QRCoder;

namespace SpoonerSystems.Desktop;

internal sealed record DeviceRequest(string Id,string Action,int Hold = 60,bool? On = null);

internal sealed partial class DesktopSettings
{
    private readonly bool browserEnabled = Server.DashboardServer.BrowserEnabled;
    private readonly TextBlock deviceState = Label(Appearance.Translate("Waiting for the local server"));
    private readonly TextBlock pairCode = Label("", "section");
    private readonly StackPanel devices = Stack();
    private readonly Image image = new() { Width = 152, Height = 152, IsVisible = false };
    private Bitmap? qr;
    private string? lastUrl, lastClaim, deviceList;
    private bool requesting, sendingFrame, claiming;
    private double nextDevice, nextFrame, syncAt;
    private int changed;

    private static string[] PrivateAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
        .Where(ip => ip.GetAddressBytes() is [10,_,_,_] or [172, >=16 and <=31,_,_] or [192,168,_,_])
        .Select(ip => ip.ToString()).Distinct().ToArray();

    internal static void ConfigureListener()
    {
        try
        {
            var path = Path.ChangeExtension(WindowSettings.FilePath,"shell.json");
            if (!File.Exists(path) || JsonSerializer.Deserialize<ShellOptions>(File.ReadAllBytes(path))?.Bind is not string bind ||
                !IPEndPoint.TryParse(bind,out var ep) || ep.Port < 1024 || !PrivateAddresses().Contains(ep.Address.ToString())) return;
            Environment.SetEnvironmentVariable("SPOONER_SOCIAL_BIND",bind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NetworkInformationException) { }
    }

    private Control DevicePanel()
    {
        var mirror = Card("Local mirror",Check("Share the visible instrument board on this PC",main.Shell.Mirror,v =>
            { main.Shell.Mirror = v; main.SaveShell(); nextFrame = 0; }),
            Label(Appearance.Translate("The mirror can show location and contract information. Switching away from an instrument board pauses sharing.")),
            Command("Open mirror",() => { if (Client.BaseAddress != null) main.OpenLocal(new Uri(Client.BaseAddress,"desktop-mirror").AbsoluteUri); }));
        if (!browserEnabled)
            return Stack(Card("Native-only package", Label(Appearance.Translate("Pairing requires the standard package with browser clients."))),mirror);
        string[] addresses = [];
        try { addresses = PrivateAddresses(); }
        catch (NetworkInformationException) { }
        var endpoints = new[] { "Disabled" }.Concat(addresses.Select(a => a+":7822")).ToArray();
        var pick = Choice("Private listener",endpoints,Array.IndexOf(endpoints,main.Shell.Bind),_ => {});
        var plan = Label(Appearance.Translate("Choose a private address and restart the app. Pair only on a trusted network. Device traffic uses HTTP."));
        var external = Environment.GetEnvironmentVariable("SPOONER_SOCIAL_BIND");
        var save = Command("Save for next launch",() =>
        {
            main.Shell.Bind = pick.SelectedIndex > 0 ? endpoints[pick.SelectedIndex] : null;
            main.SaveShell();
            plan.Text = Appearance.Translate("Restart Spooner Systems to apply the listener change.");
        });
        if (external != null)
        {
            plan.Text = $"{Appearance.Translate("Listener set by")} SPOONER_SOCIAL_BIND · {external}";
            pick.IsEnabled = save.IsEnabled = false;
        }
        return Stack(Card("Private network",plan,Row(pick,save)),
            Card("Dashboard synchronization",
                Check("Sync with the open web dashboard instead of Avalonia",main.Shell.SyncWeb, value =>
                { main.Shell.SyncWeb=value; main.SaveShell(); ChoosePublisher(); }),
                Label("Paired devices see shared tabs, favorites, appearance, mining targets and cargo. Allow controls to edit them and rearrange desktop panels. Appearance changes apply after restart."),
                Command("Restore desktop layouts changed by a device (24 h)",main.RestoreDeviceLayouts)),
            Card("Pair a display",Label(Appearance.Translate("Scan the address and enter the one-time code on the other device. New devices start in view-only mode.")),
                Row(Command("Enable and show code",() => RefreshDevices(new {on=true,code=true},true),true),
                    Command("Turn off",() => RefreshDevices(new {on=false})),Command("Refresh",() => RefreshDevices())),
                deviceState,Row(image,pairCode),devices,activity),mirror);
    }

    private void RefreshDevices(object? body = null, bool wantsCode = false)
    {
        if (requesting && body == null) return;
        requesting = true;
        var generation = ++changed;
        Run(deviceState,async () =>
        {
            try
            {
                var state = await Request("remote",body);
                if (generation != changed || disposed) return;
                var host = state.Rows("addresses").FirstOrDefault().ToString();
                var url = host == "" ? "" : $"http://{host}:{state.Str("port")}/";
                var code = state.Str("code");
                deviceState.Text = url != "" ? Appearance.Translate("Listening · ")+url : wantsCode && code == "" ?
                    Appearance.Translate("Choose a listener above and restart first.") : Appearance.Translate("Pairing is off");
                if (url != lastUrl)
                {
                    image.Source = null;
                    qr?.Dispose();
                    qr = null;
                    lastUrl = url;
                    if (url != "")
                    {
                        using var data = QRCodeGenerator.GenerateQrCode(url,QRCodeGenerator.ECCLevel.M);
                        using var png = new PngByteQRCode(data);
                        using var stream = new MemoryStream(png.GetGraphic(6));
                        image.Source = qr = new Bitmap(stream);
                    }
                }
                image.IsVisible = code != "";
                pairCode.Text = code.Length == 8 ? $"{code[..4]}  {code[4..]}     ·     {state.Str("left")} s" : "";
                var list = state.Field("devices");
                var key = string.Join('|',list.Rows().Select(d=>d.Str("id")+d.Str("ctrl")+d.Str("swap")));
                if (key == deviceList) return;
                deviceList = key;
                devices.Children.Clear();
                foreach (var d in list.Rows())
                {
                    var id = d.Str("id");
                    var swap = d.Field("swap").ValueKind == JsonValueKind.True;
                    var allowed = d.Field("ctrl").ValueKind == JsonValueKind.True;
                    devices.Children.Add(Row(Label(d.Str("name")+Appearance.Translate(" · paired ")+OperationData.Stamp(d.Field("added").Num())),
                        Command(allowed ? "Revoke controls" : "Allow controls",() => RefreshDevices(new { device=id,ctrl=!allowed })),
                        Command(swap ? "Auto switch on" : "Auto switch off",() => RefreshDevices(new {device=id,swap=!swap})),
                        Command("Remove",() => RefreshDevices(new {remove=id}))));
                }
            }
            finally { if (generation == changed) requesting = false; }
        });
    }

    private void SyncVoice() => syncAt = Environment.TickCount64 / 1000d + .2;
    private void DeviceTick(Snapshot snapshot,double now,bool service)
    {
        if (browserEnabled && snapshot.Paired && !main.Shell.SyncWeb) SyncDashboard(snapshot,now);
        if (browserEnabled && selected == "Devices" && main.SystemsPage.IsSelected && now >= nextDevice)
        {
            nextDevice = now + 2;
            RefreshDevices();
        }
        if (browserEnabled && service) Run(activity,async () => await Request("remote",new {rrr=true}));
        if (browserEnabled && syncAt > 0 && now >= syncAt)
        {
            syncAt = 0;
            Run(activity,async () => await Request("desktop/preferences",new {
                voice = Voice.Enabled ? Voice.Pack : "off", voiceWas = Voice.Pack,
                voiceOff = Voice.Muted.ToDictionary(s=>s,_=>true),lowFly = Voice.LowFly,rrrCheck = main.ShowService.IsChecked == true
            }));
        }
        if (snapshot.Devkey is { } key && !claiming && lastClaim != key.Id)
        {
            claiming = true;
            Run(activity,async () =>
            {
                try
                {
                    if ((await Request("remote",new {claim=key.Id})).Field("mine").ValueKind != JsonValueKind.True) return;
                    lastClaim = key.Id;
                    string? why = null;
                    if (key.On is bool on)
                    {
                        var box = key.Action switch
                        {
                            "@voices" => audio, "@lowfly" => low, "@rrr" => main.ShowService,
                            _ => enabled.GetValueOrDefault(key.Action.TrimStart('@'))
                        };
                        if (box == null) why = "Unknown alert";
                        else { box.IsChecked = on; SyncVoice(); }
                    }
                    else if (key.Action is "#mark" or "#miss" or "#check")
                    {
                        why = await main.RequestLocation();
                    }
                    else if (snapshot.Live == null) why = "Live game required";
                    else
                    {
                        using var limit = CancellationTokenSource.CreateLinkedTokenSource(main.Stop);
                        limit.CancelAfter(1400);
                        try { why = await main.input.Forward(key.Action,key.Hold,limit.Token); }
                        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
                        { why = "Could not verify the current game binding."; }
                    }
                    activity.Text = why ?? Appearance.Translate("Last device action · ")+key.Action;
                    await Request("remote",new {did=key.Id,ok=why==null,why});
                }
                finally { claiming = false; }
            });
        }
        bool CanMirror() => main.Shell.Mirror && main.Workspace.IsEffectivelyVisible && main.IsVisible &&
            main.WindowState != WindowState.Minimized && (main.FlightPage.IsSelected || main.GroundPage.IsSelected ||
                main.FootPage.IsSelected || main.MfdPage.IsSelected || main.CustomPage.IsSelected);
        if (now >= nextFrame && !sendingFrame && CanMirror())
        {
            sendingFrame = true;
            nextFrame = now + .4;
            Run(activity,async () =>
            {
                try
                {
                    var watch = await Request("mirror/watching?ch=desktop");
                    if (watch.Field("watching").Num() <= 0 || !CanMirror()) return;
                    var board = main.BoardScroll;
                    var bounds = board.Bounds;
                    if (bounds.Width < 1 || bounds.Height < 1) return;
                    var scale = Math.Min(1,Math.Min(1000/bounds.Width,700/bounds.Height));
                    var size = new PixelSize((int)(bounds.Width*scale),(int)(bounds.Height*scale));
                    using var frame = new RenderTargetBitmap(size,new Vector(96*scale,96*scale));
                    frame.Render(board);
                    using var stream = new MemoryStream();
                    frame.Save(stream,Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    if (stream.Length > 720000) { activity.Text = Appearance.Translate("Mirror frame too large."); return; }
                    await Request("mirror/frame?ch=desktop",new { html="<canvas></canvas>", w=size.Width,h=size.Height,
                        canvases=new[] { "data:image/png;base64,"+Convert.ToBase64String(stream.ToArray()) } });
                }
                finally { sendingFrame = false; }
            });
        }
    }
}
