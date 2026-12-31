using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal sealed class NavigationFix(ServerOptions options, GameFiles files) : BackgroundService
{
    private const uint UnicodeText = 13;
    private const int MaxBytes = 400;
    private const string Number = @"(-?[0-9]{1,14}(?:\.[0-9]+)?)";
    private static readonly Regex Coordinates = new(
        $@"\A\s*Coordinates: x:{Number} y:{Number} z:{Number}\s*\z", RegexOptions.CultureInvariant);
    private volatile object? last;
    public object? Last => last;
    public event Action? Published;

    private void Read(byte[] raw)
    {
        if (raw.Length is 0 or > MaxBytes) return;
        var match = Coordinates.Match(Encoding.Unicode.GetString(raw).Split('\0', 2)[0]);
        if (!match.Success) return;
        double Axis(int i) => double.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture);
        last = new { x = Axis(1), y = Axis(2), z = Axis(3), t = Files.Now };
        Published?.Invoke();
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (options.Test)
        {
            var fixture = Path.Combine(options.Root, "clipboard.txt");
            if (files.GameRunning() && new FileInfo(fixture) is { Exists: true, Length: > 0 and <= MaxBytes })
                Read(await File.ReadAllBytesAsync(fixture, token));
            return;
        }
        if (!OperatingSystem.IsWindows()) return;

        // Ignore anything copied before startup, and changes while the game is closed.
        var seen = GetClipboardSequenceNumber();
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(100, token);
            try
            {
                var current = GetClipboardSequenceNumber();
                if (current == seen) continue;
                if (GameActive() && IsClipboardFormatAvailable(UnicodeText))
                {
                    if (!OpenClipboard(0)) continue; // Busy, retry this sequence.
                    byte[]? bytes;
                    try { bytes = CopyText(); }
                    finally { CloseClipboard(); }
                    if (bytes != null) Read(bytes);
                }
                seen = current;
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                await Task.Delay(5000, token);
            }
        }
    }

    // The dashboard caches process status for several seconds. Check again on
    // each change so we don't read new text after the player quits.
    private static bool GameActive()
    {
        var processes = Process.GetProcessesByName("StarCitizen");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    private static byte[]? CopyText()
    {
        var handle = GetClipboardData(UnicodeText);
        if (handle == 0) return null;
        var size = GlobalSize(handle);
        if (size is 0 or > MaxBytes) return null;
        var ptr = GlobalLock(handle);
        if (ptr == 0) return null;
        try
        {
            var bytes = new byte[(int)size];
            Marshal.Copy(ptr, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
}
