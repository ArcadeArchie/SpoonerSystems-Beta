using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace SpoonerSystems.Acceptance;

public sealed class DashboardAssetTests : DashboardTest
{
    private const string Inline = "\r\nwindow.ready = true;\r\n";
    private const string Page = "<html><script>" + Inline + "</script><script src=\"js/shell.js\"></script></html>";

    protected override void SeedData()
    {
        var app = Path.Combine(Data, "..", "app");
        Directory.CreateDirectory(Path.Combine(app, "js"));
        File.WriteAllText(Path.Combine(app, "index.html"), Page);
        File.WriteAllText(Path.Combine(app, "js", "shell.js"), "export const test = true;");
        File.SetLastWriteTimeUtc(Path.Combine(app, "index.html"), DateTime.UnixEpoch.AddSeconds(1700000000));
        File.SetLastWriteTimeUtc(Path.Combine(app, "js", "shell.js"), DateTime.UnixEpoch.AddSeconds(1700000002));
    }

    [Fact]
    public async Task Dashboard_reports_its_assets_and_allows_its_inline_script()
    {
        Assert.True((await Get("who")).GetProperty("page").GetBoolean());
        Assert.Equal(1700000002d, (await Get("appver")).GetProperty("v").GetDouble());
        using var response = await Client.GetAsync("/");
        Assert.Equal(Page, await response.Content.ReadAsStringAsync());
        var csp = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Inline.ReplaceLineEndings("\n"))));
        Assert.Contains($"'sha256-{hash}'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
        using var script = await Client.GetAsync("/js/shell.js");
        Assert.Equal("text/javascript", script.Content.Headers.ContentType?.MediaType);
        Assert.Equal("export const test = true;", await script.Content.ReadAsStringAsync());
        Assert.Contains("THE STREAM VIEW HAS BEEN REMOVED", await Client.GetStringAsync("/stream"));
    }

    [Fact]
    public async Task Static_routes_do_not_expose_state_files()
    {
        File.WriteAllText(Path.Combine(Data,"private.json"),"{}");
        using var response = await Client.GetAsync("/data/private.json");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
