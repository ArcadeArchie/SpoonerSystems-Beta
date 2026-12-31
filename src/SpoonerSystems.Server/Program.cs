using SpoonerSystems.Server;

var options = ServerOptions.Load();
await using var app = DashboardServer.Create(args, options);
await app.StartAsync();
Console.WriteLine($"READY {DashboardServer.LocalAddress(app).Port}");
if (options.Test)
{
    await Task.Run(() => Console.OpenStandardInput().ReadByte());
    await app.StopAsync();
}
else await app.WaitForShutdownAsync();
