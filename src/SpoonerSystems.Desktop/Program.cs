using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.AspNetCore.Builder;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        using var instance = new Mutex(true, "SpoonerSystems.Avalonia", out var first);
        if (!first) return 0;
        Appearance.Load();
        try
        {
            return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
                // Nyx 1's 32 MiB height map exceeds the default GPU cache by itself.
                // Keep it resident alongside the surface, terrain detail and window layers.
                .With(new SkiaOptions { MaxGpuResourceSizeBytes = 128 * 1024 * 1024 })
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            // The UI loop has stopped. Finish the service shutdown on the thread pool.
            Task.Run(App.Backend.DisposeAsync).GetAwaiter().GetResult();
        }
    }
}

public sealed partial class App : Application
{
    internal static readonly DesktopHost Backend = new();

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            Backend.Notification += window.ReceiveNotification;
            window.Closed += (_, _) => Backend.Notification -= window.ReceiveNotification;
            async void Start(object? sender, EventArgs args)
            {
                window.Opened -= Start;
                await window.ConnectAsync(Backend.StartAsync());
            }
            window.Opened += Start;
        }
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class DesktopHost
{
    internal event Action<System.Text.Json.JsonElement>? Notification;
    private WebApplication? server;
    private Task<Uri>? startup;
    private readonly CancellationTokenSource stop = new();

    public Task<Uri> StartAsync() => startup ??= Task.Run(async () =>
    {
        if (DashboardServer.BrowserEnabled && Environment.GetEnvironmentVariable("SPOONER_TEST_ROOT") == null &&
            Environment.GetEnvironmentVariable("SPOONER_SOCIAL_BIND") == null)
            DesktopSettings.ConfigureListener();
        server = DashboardServer.CreateForDesktop(message => Notification?.Invoke(message));
        await server.StartAsync(stop.Token);
        return DashboardServer.LocalAddress(server);
    });

    public async Task DisposeAsync()
    {
        stop.Cancel();
        if (startup != null)
        {
            try { await startup; }
            catch (Exception) when (!startup.IsCompletedSuccessfully) { /* Reported by the window. */ }
        }
        stop.Dispose();
        if (server == null) return;
        try { await server.StopAsync(); }
        finally { await server.DisposeAsync(); }
    }
}
