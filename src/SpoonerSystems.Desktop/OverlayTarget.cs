using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SpoonerSystems.Desktop.Scanning;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal sealed class OverlayTarget
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    private int lastPid;
    private long checkedAt, fovAt;
    internal string? Executable { get; private set; }
    internal double Fov { get; private set; } = 90;
    internal bool Exclusive { get; private set; }

    internal Rectangle Find(long now, bool pin)
    {
        Exclusive = false;
        var hwnd = GetForegroundWindow();
        if (hwnd == 0 || GetWindowThreadProcessId(hwnd,out var pid) == 0 || pid <= 0) return default;
        if (pid != lastPid || now >= checkedAt)
        {
            checkedAt = now + 1000;
            lastPid = pid;
            string? path = null;
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.ProcessName.Equals("StarCitizen",StringComparison.OrdinalIgnoreCase))
                    path = GameProcess.ExecutablePath(process);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (Executable != path) { fovAt = 0; Fov = 90; }
            Executable = path;
        }
        if (Executable == null || !MiningScanner.ClientArea(hwnd,out var area)) return default;
        Exclusive = SHQueryUserNotificationState(out int state) == 0 && state == 3;
        if (Exclusive) return default;
        if (pin && now >= fovAt)
        {
            fovAt = now+15000;
            var build = Path.GetDirectoryName(Path.GetDirectoryName(Executable));
            if (build != null) Fov = ReadFov(Path.Combine(build,@"user\client\0\Profiles\default\attributes.xml"));
        }
        return GetForegroundWindow() == hwnd ? area : default;
    }

    internal static double ReadFov(string file)
    {
        try
        {
            if (new FileInfo(file) is { Exists:true, Length:< 4_000_000 })
            {
                var match = Regex.Match(File.ReadAllText(file), "name=\"FOV\"\\s+value=\"([0-9.]+)\"");
                if (double.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var value)
                    && value is >=40 and <=140) return value;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return 90;
    }
}
