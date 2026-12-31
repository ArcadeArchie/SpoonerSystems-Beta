using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SpoonerSystems.Server;

internal sealed class MemoryMonitor(ServerOptions options, GameFiles files)
{
    private readonly Lock gate = new();
    private double refresh, refreshPage;
    private object? cached;
    private (string Mode, long Room) page;

    private sealed record Entry(int Id, int Parent, string Name, string Path, long Mb);
    private sealed record Sample(long PhysMb, long PhysFreeMb, long LimitMb, long FreeMb,
        bool Running, Entry[] Processes, string[] PagingFiles);

    public object? Read()
    {
        lock (gate)
        {
            var now = Files.Now;
            if (now < refresh && cached != null) return cached;
            refresh = now + 15;
            try
            {
                if (options.Test)
                {
                    var path = Path.Combine(options.Data, "memory.json");
                    if (!File.Exists(path)) return cached = new { };
                    var sample = JsonSerializer.Deserialize<Sample>(File.ReadAllText(path))!;
                    page = PageFile(sample.PagingFiles, false);
                    return cached = Snapshot(sample, 1);
                }
                if (!OperatingSystem.IsWindows() || PcUsage.ReadMemory() is not { } m) return null;
                if (now >= refreshPage)
                {
                    page = ReadPageFile();
                    refreshPage = now + 60;
                }
                return cached = Snapshot(new((long)(m.Physical >> 20), (long)(m.Free >> 20),
                    (long)(m.Page >> 20), (long)(m.AvailablePage >> 20), files.GameRunning(),
                    Processes(), []), Environment.ProcessId);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception
                or InvalidOperationException or JsonException)
            {
                return cached = null;
            }
        }
    }

    private object Snapshot(Sample sample, int self)
    {
        var running = sample.Running;
        var pagefile = page.Mode;
        var threshold = (running, pagefile) switch
        {
            (true, "auto") => 3000,
            (false, "fixed") => 16000,
            _ => 6000
        };
        var low = sample.LimitMb > 0 && sample.FreeMb + page.Room < threshold;
        var root = Path.TrimEndingDirectorySeparator(options.Bundled) + Path.DirectorySeparatorChar;
        var mine = new HashSet<int> { self };
        foreach (var p in sample.Processes)
            if (p.Name.Equals("SpoonerSystems.exe", StringComparison.OrdinalIgnoreCase) &&
                p.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) mine.Add(p.Id);
        bool grew;
        do
        {
            grew = false;
            foreach (var p in sample.Processes)
                if (mine.Contains(p.Parent)) grew |= mine.Add(p.Id);
        } while (grew);
        var ourMb = sample.Processes.Where(p => mine.Contains(p.Id)).Sum(p => options.Test ? p.Mb : PrivateMb(p.Id));
        return new { sample.PhysMb, sample.PhysFreeMb, sample.LimitMb, sample.FreeMb, ourMb, running, pagefile, low };
    }

    [SupportedOSPlatform("windows")]
    private static (string, long) ReadPageFile()
    {
        try
        {
            const string key = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";
            return PageFile(Registry.GetValue(key, "PagingFiles", null) as string[] ?? [], true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ("fixed", 0);
        }
    }

    private static (string, long) PageFile(string[] entries, bool checkSize)
    {
        long room = 0;
        foreach (var entry in entries)
        {
            var parts = entry.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            if (parts.Length < 3 || parts[0].StartsWith('?') || parts[2] == "0") return ("auto", 0);
            if (!int.TryParse(parts[1], out var min) || !int.TryParse(parts[2], out var max)) return ("fixed", 0);
            long current = min;
            if (checkSize)
            {
                try { current = new FileInfo(parts[0]).Length >> 20; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
            room += Math.Max(0, max - current);
        }
        return ("fixed", room);
    }

    private static long PrivateMb(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.PrivateMemorySize64 >> 20;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or ArgumentException) { return 0; }
    }

    [SupportedOSPlatform("windows")]
    private static Entry[] Processes()
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        var entry = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry)) return [];
        var result = new List<Entry>();
        do
        {
            var path = "";
            if (entry.Name.Equals("SpoonerSystems.exe", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var launcher = Process.GetProcessById(entry.Id);
                    path = launcher.MainModule?.FileName ?? "";
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or ArgumentException) { }
            }
            result.Add(new(entry.Id, entry.Parent, entry.Name, path, 0));
        } while (Process32NextW(snapshot, ref entry));
        return result.ToArray();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public int Size, Usage, Id;
        public nuint Heap;
        public int Module, Threads, Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }

    [DllImport("kernel32.dll")] private static extern SafeFileHandle CreateToolhelp32Snapshot(int flags, int id);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32FirstW(SafeFileHandle h, ref ProcessEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32NextW(SafeFileHandle h, ref ProcessEntry entry);
}
