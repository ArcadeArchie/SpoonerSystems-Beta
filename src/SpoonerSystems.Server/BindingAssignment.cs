using System.Xml;
using System.Xml.Linq;

namespace SpoonerSystems.Server;

internal sealed partial class GameFiles
{
    private readonly string pending = Path.Combine(options.Data, "keybinds-pending");
    public bool Pending => CanEdit && File.Exists(pending);
    private bool Unlocked => CanEdit && File.Exists(Path.Combine(keep, "edit-while-running.on"));

    private object Effective()
    {
        lock (gate)
        {
            var result = new Dictionary<string, object>();
            foreach (var (build, dir) in Builds())
            {
                if (ListPath(build) is not string list)
                {
                    result[build] = new { error = "no keybind list for " + build };
                    continue;
                }
                var path = Bindings(dir);
                XElement? root = null;
                try { if (File.Exists(path)) root = Profiles.Parse(File.ReadAllBytes(path)); }
                catch (Exception e) when (e is IOException or XmlException or InvalidDataException or UnauthorizedAccessException) { }
                result[build] = new BindingPlan(new BindingCatalog(list), root).Describe(path);
            }
            return result;
        }
    }

    public IResult Assign(bool apply, bool queued = false)
    {
        if (apply && !CanEdit) return Results.StatusCode(403);
        lock (gate)
        {
            if (queued && !Pending) return Results.NoContent();
            var gameRunning = GameRunning();
            var builds = new Dictionary<string, object>();
            foreach (var (build, dir) in Builds())
            {
                var path = Bindings(dir);
                var result = new Dictionary<string, object?> { ["add"] = new Dictionary<string, string?>() };
                builds[build] = result;
                try
                {
                    if (ListPath(build) is not string list)
                    {
                        result["why"] = "no keybind list for " + build;
                        continue;
                    }
                    var stamp = Files.Timestamp(path);
                    var root = File.Exists(path) ? Profiles.Parse(File.ReadAllBytes(path)) : null;
                    var plan = new BindingPlan(new BindingCatalog(list), root);
                    result["why"] = plan.Plan();
                    result["add"] = plan.Add;
                    if (!apply || gameRunning || plan.Add.Count == 0) continue;
                    result["written"] = false;
                    if (root == null) result["why"] = $"no keybind file yet for {build} (start the game once and leave it)";
                    else if (Profiles.Default(root) is not { } profile) result["why"] = "unexpected keybind file layout";
                    else if (GameRunning()) gameRunning = true;
                    else if (stamp != Files.Timestamp(path)) result["why"] = "changed";
                    else
                    {
                        plan.Apply(profile);
                        var backup = Path.Combine(Path.GetDirectoryName(path)!, $"actionmaps.before-spooner-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}.xml");
                        File.Copy(path, backup);
                        var original = Path.Combine(keep, build, "as-found.xml");
                        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                        if (!File.Exists(original)) File.Copy(path, original);
                        Files.Replace(path, Profiles.Serialize(root));
                        result["written"] = true;
                    }
                }
                catch (Exception e) when (e is IOException or XmlException or InvalidDataException or UnauthorizedAccessException)
                {
                    result["why"] = "could not process keybind files";
                }
            }
            if (apply)
            {
                if (gameRunning) Files.Replace(pending, "1"u8.ToArray());
                else File.Delete(pending);
            }
            return Results.Ok(new { builds, gameRunning, pending = Pending });
        }
    }
}

internal sealed class BindingAssignment(GameFiles files, ILogger<BindingAssignment> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        int closed = 0;
        while (await timer.WaitForNextTickAsync(token))
        {
            if (!files.Pending || files.GameRunning()) { closed = 0; continue; }
            if (++closed < 3) continue;
            closed = 0;
            try { files.Assign(true, queued: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Unable to update queued keybind assignment");
            }
        }
    }
}
