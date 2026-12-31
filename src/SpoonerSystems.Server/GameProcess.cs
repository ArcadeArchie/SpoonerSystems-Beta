using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SpoonerSystems.Server;

public static class GameProcess
{
    // Star Citizen can allow a path query while denying MainModule access.
    // Discovery and keyboard targeting must identify the same executable.
    public static string? ExecutablePath(Process process)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return process.MainModule?.FileName;
            const uint queryLimitedInformation = 0x1000;
            using var handle = OpenProcess(queryLimitedInformation, false, process.Id);
            if (handle.IsInvalid) return null;
            var path = new StringBuilder(32768);
            int length = path.Capacity;
            return QueryFullProcessImageNameW(handle, 0, path, ref length) ? path.ToString() : null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags,
        StringBuilder path, ref int length);
}
