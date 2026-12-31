using System.IO.Compression;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SpoonerSystems.Acceptance;

internal sealed class LoopbackFixture(WebApplication app) : IAsyncDisposable
{
    internal string Url => app.Urls.Single();
    internal int Port => new Uri(Url).Port;

    private static WebApplicationBuilder Create(HttpProtocols protocol)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.Protocols = protocol));
        return builder;
    }

    internal static async Task<LoopbackFixture> GameAsync(string root)
    {
        var builder = Create(HttpProtocols.Http2);
        builder.Services.AddGrpc();
        builder.Services.AddSingleton(new FakeGame(root));
        var app = builder.Build();
        app.MapGrpcService<FakeGame>();
        await app.StartAsync();
        return new(app);
    }

    internal static async Task<LoopbackFixture> RelayAsync(string root)
    {
        var app = Create(HttpProtocols.Http1).Build();
        var relay = new LoopbackFixture(app);
        var archive = Path.Combine(root, "release.zip");
        var version = File.Exists(archive) ? File.ReadAllText(Path.Combine(root,"release-version")).Trim() : "0.2.12";
        app.MapGet("/{owner}/{repo}/releases/latest", Latest);
        app.MapGet("/repos/{owner}/{repo}/releases/latest", Latest);
        app.MapGet("/releases/latest", Latest);
        IResult Latest() => Results.Json(new
        {
            tag_name = "v" + version, body = "New map\n<!-- size: 345678 -->\n<!-- map -->",
            zipball_url = relay.Url + "/release.zip"
        });
        app.MapGet("/release.zip", () => File.Exists(archive) ? Results.File(archive) : FakePackage(false));
        app.MapGet("/beta.zip", async (CancellationToken stop) =>
        {
            for (int i = 0; i < 100 && !File.Exists(Path.Combine(root,"resume")); i++)
                await Task.Delay(50, stop);
            return FakePackage(true);
        });
        app.MapPost("/crash", async (HttpRequest request, CancellationToken stop) =>
        {
            await using (var file = File.Create(Path.Combine(root, "uploaded.json")))
                await request.Body.CopyToAsync(file, stop);
            return File.Exists(Path.Combine(root,"reject"))
                ? Results.BadRequest(new {error = "rejected"}) : Results.Ok(new {issue = 42});
        });
        foreach (var path in new[]{"/beta/me","/beta/get"})
            app.MapPost(path, () => new { on = true, path });
        await app.StartAsync();
        return relay;
    }

    private static IResult FakePackage(bool beta)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen:true))
        {
            void Write(string name, string body)
            {
                using var output = new StreamWriter(zip.CreateEntry("build/" + name).Open());
                output.Write(body);
            }
            Write("VERSION", beta ? "0.2.12.1" : "0.2.12");
            Write("bin/SpoonerSystems.exe", "fake");
            Write("app/index.html", "fake");
            Write("MANIFEST.txt", "spooner-systems-manifest 1\nversion 0.2.12\n");
            Write("MANIFEST.sig", new string('0',128));
        }
        return Results.Bytes(buffer.ToArray(), "application/zip");
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
