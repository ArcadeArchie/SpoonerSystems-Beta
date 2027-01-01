using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Input;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

// Star Citizen uses physical keys. The high bit in the second byte denotes an extended scan code.
internal static class GameKeyboard
{
    private static readonly Dictionary<string, int> Scans = BuildTable();
    private static readonly string[] Modifiers = ["lctrl", "rctrl", "lalt", "ralt", "lshift", "rshift"];

    private static Dictionary<string, int> BuildTable()
    {
        var table = new Dictionary<string, int>();
        void Row(int first, string names)
        {
            foreach (string name in names.Split(' ')) table.Add(name, first++);
        }
        Row(1, "escape 1 2 3 4 5 6 7 8 9 0 minus equals backspace tab");
        Row(0x10, "q w e r t y u i o p lbracket rbracket enter lctrl");
        Row(0x1e, "a s d f g h j k l semicolon apostrophe grave lshift backslash");
        Row(0x2c, "z x c v b n m comma period slash rshift np_multiply lalt space capslock");
        Row(0x3b, "f1 f2 f3 f4 f5 f6 f7 f8 f9 f10");
        Row(0x47, "np_7 np_8 np_9 np_subtract np_4 np_5 np_6 np_add np_1 np_2 np_3 np_0 np_period");
        Row(0x57, "f11 f12");
        Row(0x11c, "np_enter rctrl");
        Row(0x135, "np_divide");
        Row(0x138, "ralt");
        Row(0x147, "home up pgup");
        Row(0x14b, "left");
        Row(0x14d, "right");
        Row(0x14f, "end down pgdn insert delete");
        return table;
    }

    internal static string? KeyName(PhysicalKey key)
    {
        string raw = key.ToString().ToLowerInvariant();
        string name = raw switch
        {
            "controlleft" => "lctrl", "controlright" => "rctrl", "altleft" => "lalt", "altright" => "ralt",
            "shiftleft" => "lshift", "shiftright" => "rshift", "bracketleft" => "lbracket", "bracketright" => "rbracket",
            "backquote" => "grave", "quote" => "apostrophe", "equal" => "equals", "numpaddecimal" => "np_period",
            "pageup" => "pgup", "pagedown" => "pgdn",
            _ when raw.StartsWith("digit") || raw.StartsWith("arrow") => raw[5..],
            _ when raw.StartsWith("numpad") => "np_" + raw[6..],
            _ => raw
        };
        return Scans.ContainsKey(name) ? name : null;
    }

    internal static bool IsModifier(string key) => Modifiers.Contains(key);

    [DllImport("user32.dll")] private static extern int MapVirtualKey(int code,int mode);

    internal static bool Held(string chord)
    {
        foreach (var key in chord.Split('+'))
        {
            if (key is "mouse1" or "mouse2" or "mouse3" or "mouse4" or "mouse5")
            {
                if (GetAsyncKeyState(key switch { "mouse1"=>1, "mouse2"=>2, "mouse3"=>4, "mouse4"=>5, _=>6 }) >= 0) return false;
                continue;
            }
            if (!Scans.TryGetValue(key,out var scan)) return false;
            int vk = MapVirtualKey(scan < 256 ? scan : 0xe000 | (scan & 255),3);
            if (vk == 0 || GetAsyncKeyState(vk) >= 0) return false;
        }
        return true;
    }

    internal static int[]? Parse(string? keys)
    {
        var parts = keys?.Split('+');
        if (parts is not { Length: >= 1 and <= 3 } || parts.Distinct().Count() != parts.Length ||
            parts.Any(k => !Scans.ContainsKey(k)) || IsModifier(parts[^1]) || !parts.SkipLast(1).All(IsModifier))
            return null;
        return parts.Select(k => Scans[k]).ToArray();
    }

    internal static bool MatchesBuild(Process process, string exe) =>
        string.Equals(Path.GetFileName(exe), "StarCitizen.exe", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(GameProcess.ExecutablePath(process), exe, StringComparison.OrdinalIgnoreCase);

    internal static string? Send(string exe, int[] codes, int hold)
        => Send(exe,codes,hold,true);

    internal static bool Foreground(string exe)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var process = Process.GetProcessById(Owner(GetForegroundWindow()));
            return MatchesBuild(process,exe);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException) { return false; }
    }

    internal static string? Send(string exe, int[] codes, int hold, bool focus)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("SPOONER_TEST_ROOT") != null)
            return Appearance.Translate("Keyboard output is unavailable.");
        const string blocked = "Focus the matching Star Citizen build and try again.";
        var games = Process.GetProcessesByName("StarCitizen");
        try
        {
            var game = games.FirstOrDefault(g => MatchesBuild(g, exe));
            if (game == null || game.MainWindowHandle == 0) return blocked;
            var target = game.MainWindowHandle;
            bool IsTarget() => GetForegroundWindow() == target && Owner(target) == game.Id && !game.HasExited;
            if (!IsTarget())
            {
                if (!focus || Owner(GetForegroundWindow()) != Environment.ProcessId || !SetForegroundWindow(target)) return blocked;
                Thread.Sleep(80);
            }
            if (!IsTarget()) return blocked;
            // Do not turn a chord into a different shortcut if the user is already holding a modifier.
            foreach (int vk in new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c })
                if (GetAsyncKeyState(vk) < 0) return Appearance.Translate("Release the modifier keys first.");

            int pressed = 0;
            bool released = true;
            try
            {
                foreach (var code in codes)
                {
                    if (!IsTarget()) return blocked;
                    if (!SendKey(code, false)) return Appearance.Translate("Windows declined keyboard input.");
                    pressed++;
                }
                Thread.Sleep(Math.Clamp(hold, 30, 600));
            }
            finally
            {
                while (pressed > 0) released &= SendKey(codes[--pressed], true);
            }
            return released ? null : "Windows declined a key release.";
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
        { return blocked; }
        finally { foreach (var process in games) process.Dispose(); }
    }

    private static int Owner(nint window)
    {
        GetWindowThreadProcessId(window, out int id);
        return id;
    }

    private static bool SendKey(int code, bool up)
    {
        var key = new Input
        {
            Type = 1,
            Data = new InputData { Scan = (ushort)(code & 255), Flags = 8u | (up ? 2u : 0u) | (code > 255 ? 1u : 0u) }
        };
        return SendInput(1, ref key, Marshal.SizeOf<Input>()) == 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(2)] public ushort Scan;
        [FieldOffset(4)] public uint Flags;
        // The native INPUT union is sized and aligned by MOUSEINPUT.
        [FieldOffset(0)] private MouseInput size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y, Data, Flags, Time; public nint Extra; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, ref Input input, int size);
}
