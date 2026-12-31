using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

namespace SpoonerSystems.Desktop;

internal sealed record ControllerSample(string Device, bool XInput, Dictionary<string, double> Axes, HashSet<string> Buttons,
    string? ProductId = null);

// Generic desktop HID devices cover sticks, throttles, pedals and non-XInput pads.
// Raw reports arrive on the UI thread. Decode only the latest per report ID at display rate.
internal sealed class ControllerReader : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Registration { public ushort Page, Usage; public int Flags; public nint Window; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PadState
    {
        public uint Packet;
        public ushort Buttons;
        public byte Left, Right;
        public short LX, LY, RX, RY;
    }
    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(Registration[] list, int count, int size);
    [DllImport("user32.dll")] private static extern int GetRawInputData(nint handle, int command, nint data, ref int length, int header);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] private static extern int GetInfo(nint device, int command, nint data, ref int length);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(nint data, [Out] byte[] caps);
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int type, [Out] byte[] values, ref ushort count, nint data);
    [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage,
        out int value, nint data, byte[] report, int size);
    [DllImport("hid.dll")] private static extern int HidP_GetUsages(int type, ushort page, ushort link,
        [Out] ushort[] list, ref int count, nint data, byte[] report, int size);
    [DllImport("xinput1_4.dll")] private static extern uint XInputGetState(int index, out PadState state);
    private const int Success = 0x110000;
    private readonly Window window;
    private readonly Dictionary<nint, HidDevice?> devices = [];
    private readonly bool registered;
    private nint buffer;
    private int capacity;
    private bool xinput;
    private readonly long[] probeAfter = new long[4];
    internal bool Listening => registered;

    internal ControllerReader(Window window)
    {
        this.window = window;
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } platform) return;
        xinput = true;
        registered = Register(platform.Handle);
        if (registered) Win32Properties.AddWndProcHookCallback(window, HandleMessage);
    }

    private static bool Register(nint hwnd)
    {
        var list = new ushort[] { 4, 5, 8 }.Select(kind => new Registration
        {
            Page = 1, Usage = kind, Flags = hwnd == 0 ? 1 : 0x2100, Window = hwnd
        }).ToArray();
        return RegisterRawInputDevices(list, list.Length, Marshal.SizeOf<Registration>());
    }

    private nint HandleMessage(nint hwnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0xFE && devices.Remove(lParam, out var old)) old?.Dispose();
        if (msg == 0xFF) Receive(lParam);
        return 0;
    }

    private void Receive(nint handle)
    {
        int header = IntPtr.Size * 2 + 8, size = 0;
        GetRawInputData(handle, 0x10000003, 0, ref size, header);
        if (size < header + 8 || size > 1_048_576) return;
        if (size > capacity)
        {
            buffer = buffer == 0 ? Marshal.AllocHGlobal(size) : Marshal.ReAllocHGlobal(buffer, size);
            capacity = size;
        }
        if (GetRawInputData(handle, 0x10000003, buffer, ref size, header) != size || Marshal.ReadInt32(buffer) != 2) return;
        int length = Marshal.ReadInt32(buffer, header), count = Marshal.ReadInt32(buffer, header + 4);
        if (length is < 1 or > 4096 || count < 1 || count > (size - header - 8) / length) return;
        var id = Marshal.ReadIntPtr(buffer, 8);
        if (!devices.TryGetValue(id, out var device)) devices[id] = device = HidDevice.Open(id);
        if (device == null) return;
        for (int i = 0; i < count; i++) device.Store(buffer + header + 8 + i * length, length);
    }

    private sealed record Axis(ushort Usage, ushort Link, int Bits, int Low, int High, string Name);
    private sealed class HidDevice(nint data, string name, string productId) : IDisposable
    {
        private readonly List<Axis> axes = [];
        private readonly Dictionary<byte, byte[]> reports = [];
        private readonly ushort[] buttons = new ushort[512];

        internal static HidDevice? Open(nint id)
        {
            int length = 32;
            var info = Marshal.AllocHGlobal(length);
            string label, product;
            bool pad;
            try
            {
                Marshal.WriteInt32(info, length);
                if (GetInfo(id, 0x2000000b, info, ref length) < 0) return null;
                pad = Marshal.ReadInt16(info, 22) == 5;
                product = Marshal.ReadInt32(info, 12).ToString("X4");
                label = $"{(pad ? "Gamepad" : "HID")}  {Marshal.ReadInt32(info, 8):X4}:{product}  ·  {id:X}";
            }
            finally { Marshal.FreeHGlobal(info); }
            length = 0;
            GetInfo(id, 0x20000005, 0, ref length);
            if (length is < 1 or > 1_048_576) return null;
            var data = Marshal.AllocHGlobal(length);
            var device = new HidDevice(data, label,product);
            var caps = new byte[64];
            if (GetInfo(id, 0x20000005, data, ref length) < 0 || HidP_GetCaps(data, caps) != Success)
            {
                device.Dispose();
                return null;
            }
            ushort count = BitConverter.ToUInt16(caps, 48);
            if (count == 0) return device;
            var values = new byte[count * 72];
            if (HidP_GetValueCaps(0, values, ref count, data) != Success) return device;
            for (int i = 0; i < count; i++)
            {
                int offset = i * 72;
                ushort Word(int n) => BitConverter.ToUInt16(values, offset + n);
                if (Word(0) != 1) continue;
                int first = Word(56), last = values[offset + 12] != 0 ? Word(58) : first;
                int min = BitConverter.ToInt32(values, offset + 40), max = BitConverter.ToInt32(values, offset + 44);
                if (max < min && Word(18) is > 0 and < 32) max &= (1 << Word(18)) - 1;
                for (int u = Math.Max(first, 0x30); u <= Math.Min(last, 0x39); u++)
                {
                    int number = device.axes.Count(a => a.Usage == u) + 1;
                    string axis = u switch
                    {
                        0x30 => "x", 0x31 => "y", 0x32 => "z", 0x33 => "rotx", 0x34 => "roty", 0x35 => "rotz",
                        0x36 => "slider" + number, 0x37 => "dial", 0x38 => "wheel", _ => "hat" + number
                    };
                    device.axes.Add(new((ushort)u, Word(6), Word(18), min, max, axis));
                }
            }
            return device;
        }

        public void Store(nint source, int length)
        {
            byte key = Marshal.ReadByte(source);
            if (!reports.TryGetValue(key, out var bytes) || bytes.Length != length) reports[key] = bytes = new byte[length];
            Marshal.Copy(source, bytes, 0, length);
        }

        public ControllerSample Read()
        {
            var sample = new ControllerSample(name, false, [], [],productId);
            foreach (var report in reports.Values)
            {
                foreach (var axis in axes)
                {
                    if (HidP_GetUsageValue(0, 1, axis.Link, axis.Usage, out int raw, data, report, report.Length) != Success) continue;
                    if (axis.Usage == 0x39)
                    {
                        if (raw < axis.Low || raw > axis.High) continue;
                        string[] directions = ["up", "right", "down", "left"];
                        int sector = (raw - axis.Low) * 8 / Math.Max(1, axis.High - axis.Low + 1);
                        sample.Buttons.Add(axis.Name + "_" + directions[sector / 2 % 4]);
                        if (sector % 2 == 1) sample.Buttons.Add(axis.Name + "_" + directions[(sector / 2 + 1) % 4]);
                    }
                    else sample.Axes[axis.Name] = Normalize(raw, axis.Bits, axis.Low, axis.High);
                }
                int count = buttons.Length;
                if (HidP_GetUsages(0, 9, 0, buttons, ref count, data, report, report.Length) == Success)
                    for (int i = 0; i < count; i++) sample.Buttons.Add("button" + buttons[i]);
            }
            return sample;
        }
        public void Dispose() => Marshal.FreeHGlobal(data);
    }

    internal static double Normalize(int raw, int bits, int low, int high)
    {
        if (low < 0 && bits is > 0 and < 32) raw = raw << (32 - bits) >> (32 - bits);
        return high <= low ? 0 : Math.Clamp((raw - (double)low) * 2 / (high - (double)low) - 1, -1, 1);
    }

    internal static readonly string[] PadButtons = ["dpad_up", "dpad_down", "dpad_left", "dpad_right", "start",
        "back", "thumbl", "thumbr", "shoulderl", "shoulderr", "", "", "a", "b", "x", "y"];

    internal List<ControllerSample> Read()
    {
        List<ControllerSample> samples = [];
        if (xinput)
        {
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    if (Environment.TickCount64 < probeAfter[i]) continue;
                    if (XInputGetState(i, out var p) != 0)
                    {
                        probeAfter[i] = Environment.TickCount64 + 1500;
                        continue;
                    }
                    var pad = new ControllerSample($"XInput {i + 1}", true, new()
                    {
                        ["thumblx"] = p.LX / 32768d, ["thumbly"] = p.LY / 32768d,
                        ["thumbrx"] = p.RX / 32768d, ["thumbry"] = p.RY / 32768d,
                        ["triggerl"] = p.Left / 255d, ["triggerr"] = p.Right / 255d
                    }, []);
                    for (int bit = 0; bit < PadButtons.Length; bit++)
                        if ((p.Buttons & (1 << bit)) != 0 && PadButtons[bit] != "") pad.Buttons.Add(PadButtons[bit]);
                    if (p.Left > 80) pad.Buttons.Add("triggerl_btn");
                    if (p.Right > 80) pad.Buttons.Add("triggerr_btn");
                    samples.Add(pad);
                }
            }
            catch (DllNotFoundException) { xinput = false; }
        }
        samples.AddRange(devices.Values.OfType<HidDevice>().Select(d => d.Read()));
        return samples;
    }

    public void Dispose()
    {
        if (registered)
        {
            Win32Properties.RemoveWndProcHookCallback(window, HandleMessage);
            Register(0);
        }
        foreach (var d in devices.Values) d?.Dispose();
        Marshal.FreeHGlobal(buffer);
    }
}
