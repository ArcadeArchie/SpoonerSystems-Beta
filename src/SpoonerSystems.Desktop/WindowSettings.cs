using Avalonia;
using Avalonia.Controls;
using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal sealed record WindowSettings(double Width, double Height, int X, int Y, bool Pinned, bool Maximized, bool AutoPage = false)
{
    internal static string FilePath
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("SPOONER_TEST_ROOT") ??
                Environment.GetEnvironmentVariable("SPOONER_ROOT") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpoonerSystems.Port");
            return Path.Combine(root, "data", "desktop.json");
        }
    }

    public static WindowSettings? Load(string path)
    {
        try { return JsonSerializer.Deserialize<WindowSettings>(File.ReadAllBytes(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public void Save(string path) => SaveJson(path, this);

    internal static WindowSettings CenterOn(PixelRect area, double scaling, Size size)
    {
        double width = Math.Min(size.Width, area.Width / scaling);
        double height = Math.Min(size.Height, area.Height / scaling);
        return new(width, height,
            area.X + Math.Max(0, (int)((area.Width - width * scaling) / 2)),
            area.Y + Math.Max(0, (int)((area.Height - height * scaling) / 2)), false, false);
    }

    internal static void SaveJson<T>(string path, T data)
    {
        var temp = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(data));
        File.Move(temp, path, true);
    }

    public void Apply(Window window)
    {
        window.Topmost = Pinned;
        var point = new PixelPoint(X, Y);
        if (window.Screens.ScreenFromPoint(point) is { } screen && Width >= window.MinWidth && Height >= window.MinHeight)
        {
            var area = screen.WorkingArea;
            window.Width = Math.Min(Width, area.Width / screen.Scaling);
            window.Height = Math.Min(Height, area.Height / screen.Scaling);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(Math.Clamp(X, area.X, Math.Max(area.X, area.Right - (int)(window.Width * screen.Scaling))),
                Math.Clamp(Y, area.Y, Math.Max(area.Y, area.Bottom - (int)(window.Height * screen.Scaling))));
        }
        if (Maximized) window.WindowState = WindowState.Maximized;
    }
}
