using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace SpoonerSystems.Acceptance;

public sealed class SignedReleaseTests : DashboardTest
{
    private sealed class SignedReleaseFactAttribute : FactAttribute
    {
        public SignedReleaseFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SPOONER_VERIFY_RELEASE")) || LegacyRoot != null)
                Skip = "Set SPOONER_VERIFY_RELEASE to a signed upstream revision for the large archive test.";
        }
    }

    protected override bool Maintenance => true;
    private string Root => Path.GetDirectoryName(Data)!;
    private string Archive => Path.Combine(Root, "release.zip");
    private string version = "";
    private long indexOffset;

    protected override async Task PrepareFixtureAsync()
    {
        var revision = Environment.GetEnvironmentVariable("SPOONER_VERIFY_RELEASE")!;
        var command = new ProcessStartInfo("git") { WorkingDirectory=Repository, UseShellExecute=false, CreateNoWindow=true };
        foreach (var arg in new[] {"archive","--format=zip","-0","--prefix=release/","-o",Archive,"--",revision})
            command.ArgumentList.Add(arg);
        using var git = Process.Start(command)!;
        await git.WaitForExitAsync();
        Assert.Equal(0,git.ExitCode);
        using var zip = ZipFile.OpenRead(Archive);
        using var reader = new StreamReader(zip.GetEntry("release/VERSION")!.Open());
        version = reader.ReadToEnd().Trim();
        File.WriteAllText(Path.Combine(Root,"release-version"),version);
        File.WriteAllText(Path.Combine(Root,"VERSION"),"9.0.0.1");
        indexOffset = FindIndex(zip);
    }

    // Walk the stored local headers without expanding the multi-GB release.
    private long FindIndex(ZipArchive zip)
    {
        using var file = File.OpenRead(Archive);
        using var input = new BinaryReader(file);
        foreach (var entry in zip.Entries)
        {
            Assert.Equal(0x04034b50, input.ReadInt32());
            file.Position += 22;
            int name = input.ReadUInt16(), extra = input.ReadUInt16();
            Assert.Equal(entry.FullName, Encoding.UTF8.GetString(input.ReadBytes(name)));
            file.Position += extra;
            if (entry.FullName == "release/app/index.html")
            {
                Assert.Equal(entry.Length,entry.CompressedLength);
                return file.Position;
            }
            file.Position += entry.CompressedLength;
        }
        throw new InvalidDataException("Missing dashboard");
    }

    private void FlipByte()
    {
        using var file = File.Open(Archive,FileMode.Open,FileAccess.ReadWrite);
        file.Position = indexOffset;
        int original = file.ReadByte();
        Assert.NotEqual(-1,original);
        file.Position = indexOffset;
        file.WriteByte((byte)(original ^ 1));
    }

    private async Task<JsonElement> Install()
    {
        var state = await Send(new HttpRequestMessage(HttpMethod.Post,"update/stable"));
        Assert.True(state.GetProperty("back").GetBoolean(),state.ToString());
        Assert.Equal(version,state.GetProperty("latest").GetString());
        for (int i=0; i<600; i++)
        {
            state = await Get("update");
            if (state.GetProperty("status").GetString() is "ready" or "idle") return state;
            await Task.Delay(250);
        }
        throw new TimeoutException(state.ToString());
    }

    [SignedReleaseFact]
    public async Task Only_intact_signed_assets_activate_after_restart()
    {
        var marker = Path.Combine(Data,"update","active");
        FlipByte();
        var failed = await Install();
        Assert.True(failed.GetProperty("refused").GetBoolean(),failed.ToString());
        Assert.False(File.Exists(marker));
        FlipByte();
        var success = await Install();
        Assert.True(success.GetProperty("status").GetString()=="ready",success.ToString());
        Assert.Equal("9.0.0.1",(await Get("update")).GetProperty("current").GetString());
        var stage = Path.Combine(Data,"update",File.ReadAllText(marker));
        foreach (var item in new[]{"app/index.html","models/holo","server/kit_map.json","keybinds/LIVE.json"})
            Assert.True(Path.Exists(Path.Combine(stage,item)),item);
        foreach (var item in new[]{"bin","runtime","src","server/dash_server.pyc","data"})
            Assert.False(Path.Exists(Path.Combine(stage,item)),item);
        await RestartAsync();
        Assert.Equal(version,(await Get("update")).GetProperty("current").GetString());
    }
}
