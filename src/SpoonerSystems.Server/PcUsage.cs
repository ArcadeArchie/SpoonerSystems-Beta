using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SpoonerSystems.Server;

// Sample only while /state or the event stream is being read.
internal sealed class PcUsage(ServerOptions options) : BackgroundService
{
    private long asked = -60000;
    private volatile object? latest;

    public object? Read()
    {
        if (options.Test) return new { cpu = 25.0, gpu = 50.0, ram = new[] { 4096, 16384 } };
        Interlocked.Exchange(ref asked, Environment.TickCount64);
        return latest;
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (options.Test || !OperatingSystem.IsWindows()) return;
        while (!token.IsCancellationRequested)
        {
            if (Environment.TickCount64 - Interlocked.Read(ref asked) < 15000)
            {
                using var counters = new Counters();
                do
                {
                    latest = new { cpu = counters.Cpu(), gpu = counters.Gpu(), ram = Counters.Ram() };
                    await Task.Delay(2000, token);
                } while (Environment.TickCount64 - Interlocked.Read(ref asked) < 15000);
                latest = null;
            }
            await Task.Delay(500, token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Memory
    {
        public uint Length, Load;
        public ulong Physical, Free, Page, AvailablePage, Virtual, AvailableVirtual, Extended;
    }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref Memory memory);

    [SupportedOSPlatform("windows")]
    internal static Memory? ReadMemory()
    {
        var m = new Memory { Length = (uint)Marshal.SizeOf<Memory>() };
        return GlobalMemoryStatusEx(ref m) ? m : null;
    }

    [SupportedOSPlatform("windows")]
    private sealed class Counters : IDisposable
    {
        private long total, idle;
        private IntPtr query, counter;

        [StructLayout(LayoutKind.Sequential)]
        private struct Item
        {
            public IntPtr Name;
            public uint Status;
            public double Value;
        }

        [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("pdh.dll")] private static extern uint PdhOpenQueryW(IntPtr source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
        [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format,
            ref uint bytes, out uint count, IntPtr items);

        public Counters()
        {
            try
            {
                if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out query) == 0 &&
                    PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out counter) == 0)
                    PdhCollectQueryData(query);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { counter = IntPtr.Zero; }
        }

        public double? Cpu()
        {
            if (!GetSystemTimes(out var current, out var kernel, out var user)) return null;
            var elapsed = kernel + user - total;
            var waiting = current - idle;
            var first = total == 0;
            (total, idle) = (kernel + user, current);
            return first || elapsed <= 0 ? null : Math.Round(Math.Clamp(100d * (elapsed - waiting) / elapsed, 0, 100), 1);
        }

        public static ulong[]? Ram()
        {
            return ReadMemory() is { } m ? [(m.Physical - m.Free) >> 20, m.Physical >> 20] : null;
        }

        public double? Gpu()
        {
            if (counter == IntPtr.Zero || PdhCollectQueryData(query) != 0) return null;
            uint size = 0;
            const uint asDouble = 0x200, moreData = 0x800007d2;
            if (PdhGetFormattedCounterArrayW(counter, asDouble, ref size, out _, IntPtr.Zero) != moreData ||
                size is 0 or > 16000000) return null;
            size += 4096;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, asDouble, ref size, out var count, buffer) != 0) return null;
                var engines = new Dictionary<string, double>();
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<Item>(buffer + i * Marshal.SizeOf<Item>());
                    if (item.Status > 1 || !double.IsFinite(item.Value) || Marshal.PtrToStringUni(item.Name) is not string name) continue;
                    // Each engine has a separate instance per process. Report the busiest engine.
                    int start = name.IndexOf("_luid_", StringComparison.Ordinal);
                    var key = start < 0 ? name : name[start..];
                    engines[key] = engines.GetValueOrDefault(key) + item.Value;
                }
                return Math.Round(Math.Clamp(engines.Values.DefaultIfEmpty().Max(), 0, 100), 1);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public void Dispose()
        {
            if (query != IntPtr.Zero) PdhCloseQuery(query);
        }
    }
}
