using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;

namespace SpoonerSystems.Desktop;

internal sealed class ShellOptions
{
    public bool Automatic { get; set; }
    public bool Lite { get; set; }
    public bool Exclude { get; set; }
    public bool ToTray { get; set; }
    public bool AutoLanding { get; set; } = true;
    public HashSet<string> LandingPages { get; set; } = ["FlightPage"];
    public bool SyncWeb { get; set; }
    public bool Mirror { get; set; }
    public bool Completed { get; set; }
    public string? Bind { get; set; }
    public HashSet<string> Hidden { get; set; } = [];
}

internal static class DesktopWindows
{
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint hwnd, uint mode);
    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW")] private static extern nint GetStyle(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint="SetWindowLongPtrW", SetLastError=true)] private static extern nint SetStyle(nint hwnd, int index, nint style);
    private const int MouseFlags = 0x80000 | 0x20 | 0x08000000; // layered, transparent, no activate
    private static nint Handle(Window w) => OperatingSystem.IsWindows() && w.TryGetPlatformHandle() is { HandleDescriptor:"HWND" } h ? h.Handle : 0;
    internal static bool Exclude(Window w, bool on) => Handle(w) is var hwnd && hwnd != 0 && SetWindowDisplayAffinity(hwnd,on ? 0x11u : 0u);
    internal static bool Pass(Window w, bool on, ref int? original)
    {
        var hwnd = Handle(w);
        if (hwnd == 0 || !on && original == null) return false;
        int style = (int)GetStyle(hwnd,-20);
        int next = (style & ~MouseFlags) | (on ? MouseFlags : original!.Value);
        if (SetStyle(hwnd, -20, next) == 0 && Marshal.GetLastWin32Error() != 0) return false;
        original = on ? original ?? (style & MouseFlags) : null;
        return true;
    }

    internal static int Preferred(IReadOnlyList<PixelRect> screens)
    {
        // Prefer a cockpit strip, then an ultrawide. Otherwise retain the saved position.
        return screens.Select((area,i) => (area,i)).Where(x => x.area.Height > 0 && x.area.Width >= 3 * x.area.Height)
            .OrderByDescending(x => (double)x.area.Width / x.area.Height).Select(x => x.i).DefaultIfEmpty(-1).First();
    }
}

public sealed partial class MainWindow
{
    private TrayIcon? tray;
    private int? unlockedStyle;
    private bool panelsHidden;
    internal ShellOptions Shell = new();
    internal bool TrayReady => tray != null;
    internal bool Locked => unlockedStyle != null;

    internal void SaveShell() => Keep("shell",Shell);

    private void InitializeShell()
    {
        Shell = ReadDesk<ShellOptions>("shell");
        Shell.Hidden ??= [];
        foreach (var tab in Pages.Items.OfType<TabItem>())
            if (tab != SystemsPage && tab != FlightPage) tab.IsVisible = !Shell.Hidden.Contains(tab.Name!);
        Opened += (_,_) =>
        {
            if (tray != null || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime) return;
            var menu = new NativeMenu();
            void Command(string title, Action run)
            {
                var item = new NativeMenuItem(title);
                item.Click += (_,_) => run();
                menu.Items.Add(item);
            }
            Command("Show and unlock dashboard", RestoreDesktop);
            Command("Lock cockpit", () => Cockpit(true));
            Command("Toggle always on top", () => Pin.IsChecked = Topmost = !Topmost);
            Command("Toggle full screen", () => ToggleFullscreen(null,new()));
            Command("Move to cockpit display", AutoScreen);
            Command("Reset window", () => { RestoreDesktop(); WindowState = WindowState.Normal;
                if (Screens.Primary is { } primary) MoveTo(primary, new Size(1140,744)); });
            menu.Items.Add(new NativeMenuItemSeparator());
            Command("Hide or show instrument windows", () => SetPanelsHidden(!panelsHidden));
            Command("Unlock all instrument windows", UnlockPanels);
            Command("Toggle notifications", () => ShowNotices.IsChecked = ShowNotices.IsChecked != true);
            Command("Toggle voice alerts", () => Preferences.ToggleVoice());
            Command("Toggle capture exclusion", () => Preferences.ToggleCapture());
            Command("Settings", () => { RestoreDesktop(); SystemsPage.IsSelected = true; });
            Command("Save diagnostic ZIP", () => { RestoreDesktop(); Preferences.ExportReport(); });
            Command("Open data folder", () => OpenLocal(Path.GetDirectoryName(settingsPath!)!));
            menu.Items.Add(new NativeMenuItemSeparator());
            Command("Quit Spooner Systems", Close);
            tray = new TrayIcon { ToolTipText = "Spooner Systems", Icon = Icon, Menu = menu, IsVisible = true };
            tray.Clicked += (_,_) => RestoreDesktop();
            if (Shell.Automatic) AutoScreen();
            if (Shell.Exclude) CapturePolicy(true);
            Preferences.TrayAvailable();
            if (!Shell.Completed) Preferences.StartWizard();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized && Shell.ToTray && tray != null) Hide();
        };
    }

    internal void OpenLocal(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Feedback(e.Message); }
    }

    private void MoveTo(Screen screen, Size size)
    {
        var state = WindowState;
        WindowState = WindowState.Normal;
        var placement = WindowSettings.CenterOn(screen.WorkingArea,screen.Scaling,size);
        Width = placement.Width;
        Height = placement.Height;
        Position = new(placement.X,placement.Y);
        WindowState = state;
    }

    internal void AutoScreen()
    {
        var all = Screens.All;
        int selected = DesktopWindows.Preferred(all.Select(s => s.Bounds).ToArray());
        if (selected >= 0) MoveTo(all[selected],Bounds.Size);
        else Feedback("No cockpit display detected. Keeping the current position.");
    }

    internal void Cockpit(bool on)
    {
        if (tray == null || on == Locked) return;
        if (!DesktopWindows.Pass(this,on,ref unlockedStyle)) Feedback("Could not change window input mode.");
        else Feedback(on ? "Locked · use the tray icon to unlock" : "Cockpit unlocked");
    }

    internal void RestoreDesktop()
    {
        Cockpit(false);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        if (Screens.ScreenFromWindow(this) == null && Screens.Primary is { } primary) MoveTo(primary,Bounds.Size);
        Activate();
    }

    internal void SetPanelsHidden(bool hide)
    {
        panelsHidden = hide;
        foreach (var w in Floating) { if (hide) w.Hide(); else w.Show(); }
    }

    internal void UnlockPanels()
    {
        SetPanelsHidden(false);
        foreach (var w in Floating) w.ClickThrough(false);
    }

    internal void CapturePolicy(bool on)
    {
        Shell.Exclude = on;
        SaveShell();
        var ok = DesktopWindows.Exclude(this,on);
        foreach (var w in Floating) ok &= DesktopWindows.Exclude(w,on);
        if (!ok) Feedback("Windows could not apply capture preferences to every window.");
    }
}
