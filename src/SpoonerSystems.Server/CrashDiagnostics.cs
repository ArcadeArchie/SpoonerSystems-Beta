using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace SpoonerSystems.Server;

internal static class CrashDiagnostics
{
    // Do not include process paths, command lines or event messages.
    [SupportedOSPlatform("windows")]
    internal static string Collect(IEnumerable<DateTime> crashes)
    {
        var report = new StringBuilder();
        void Section(Action read)
        {
            try { read(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EventLogException
                or System.Security.SecurityException or System.ComponentModel.Win32Exception or InvalidOperationException)
            { report.AppendLine("Unavailable"); }
        }
        Section(() =>
        {
            using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (adapters == null) return;
            foreach (var key in adapters.GetSubKeyNames().Where(s => s.Length == 4 && s.All(char.IsAsciiDigit)))
            {
                using var card = adapters.OpenSubKey(key);
                if (card?.GetValue("DriverDesc") is not string name) continue;
                report.AppendLine($"{name} · {card.GetValue("DriverVersion")} · {card.GetValue("DriverDate")}");
                if (card.GetValue("HardwareInformation.qwMemorySize") is long bytes)
                    report.AppendLine($"VRAM {bytes >> 20} MiB");
            }
        });
        Section(() =>
        {
            List<(string Name, long Memory)> programs = [];
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try { programs.Add((process.ProcessName, process.PrivateMemorySize64 >> 20)); }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
            report.AppendLine("Largest processes · private MiB at report time");
            foreach (var item in programs.OrderByDescending(x => x.Memory).Take(12))
                report.AppendLine($"{item.Name} · {item.Memory}");
        });
        foreach (var at in crashes.Take(2))
        {
            report.AppendLine($"Events within two minutes of {at:u}");
            var range = $"TimeCreated[@SystemTime >= '{at.AddMinutes(-2):O}' and @SystemTime <= '{at.AddMinutes(2):O}']";
            foreach (var channel in new[] { "System", "Application" })
            {
                Section(() =>
                {
                    var provider = channel == "System" ?
                        "Provider[@Name='Display' or @Name='nvlddmkm' or @Name='amdwddmg' or @Name='igfx']" :
                        "(EventID=1000 or EventID=1001 or EventID=1002)";
                    using var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, $"*[System[{provider} and {range}]]"));
                    for (int i = 0; i < 32; i++)
                    {
                        using var entry = reader.ReadEvent();
                        if (entry == null) break;
                        if (channel == "Application" && !entry.Properties.Any(p =>
                            string.Equals(p.Value as string, "StarCitizen.exe", StringComparison.OrdinalIgnoreCase))) continue;
                        report.AppendLine($"{entry.TimeCreated:u} · {(channel == "System" ? entry.ProviderName : "StarCitizen.exe")} · {entry.Id}");
                    }
                });
            }
        }
        return report.ToString();
    }
}
