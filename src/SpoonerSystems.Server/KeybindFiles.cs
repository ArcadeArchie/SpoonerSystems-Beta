using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace SpoonerSystems.Server;

internal sealed partial class GameFiles
{
    private static IResult Refuse(string why) => Results.Conflict(new { ok = false, why });

    private IResult EditKeys(string operation, JsonObject request)
    {
        if (!CanEdit && operation != "profile") return Results.StatusCode(403);
        var build = request["build"].Text() ?? "";
        lock (gate)
        {
            if (!Builds().TryGetValue(build, out var dir)) return Results.NotFound(new { error = "no game build called " + build });
            try
            {
                if (operation == "folder") return OpenFolder(dir, request["file"].Text());
                var path = Bindings(dir);
                var catalog = new BindingCatalog(ListPath(build));
                Profiles Source() => Profiles.Source(dir, request["file"].Text(), request["xml"].Text());
                if (operation == "profile") return Results.Ok(Source().Summary(catalog));
                if (operation == "install")
                {
                    if (request["file"] != null) return Refuse("already in your profiles");
                    return SaveProfile(build, dir, Source(), request, true);
                }
                if (!File.Exists(path)) return Refuse("nofile");
                if (operation == "export")
                {
                    var current = Profiles.Default(Profiles.Parse(File.ReadAllBytes(path)));
                    if (current == null) return Refuse("unexpected keybind file layout");
                    return SaveProfile(build, dir, new Profiles("", current), request, false);
                }

                if (!Unlocked && GameRunning()) return Refuse("game");
                var stamp = Files.Timestamp(path);
                if (request["saved"] is not JsonValue ts || !ts.TryGetValue<double>(out var saved)
                    || Math.Abs(stamp - saved) > 0.01) return Refuse("changed");
                var original = Path.Combine(keep, build, "as-found.xml");
                byte[] contents;
                int took = 0, skipped = 0;
                if (operation == "restore")
                {
                    if (!File.Exists(original)) return Refuse("nothing kept");
                    contents = File.ReadAllBytes(original);
                }
                else
                {
                    var root = Profiles.Parse(File.ReadAllBytes(path));
                    var profile = Profiles.Default(root);
                    if (profile == null) return Refuse("unexpected keybind file layout");
                    if (operation == "set") BindingEditor.Set(profile, catalog, request["changes"]);
                    else
                    {
                        var mode = request["mode"].Text();
                        if (mode is not ("add" or "replace")) return Refuse("bad request");
                        var source = Source();
                        if (request["file"].Text() is string file && request["sourceSaved"] is JsonValue expected &&
                            (!expected.TryGetValue<double>(out var value) || Files.Timestamp(Path.Combine(Profiles.Folder(dir), file)) != value))
                            return Refuse("changed");
                        (took, skipped) = BindingEditor.Import(source.Content, profile, catalog, mode, request["swap"],
                            requireBindings: request["requireBindings"]?.ToString() == "true");
                    }
                    contents = Profiles.Serialize(root);
                }

                if (Files.Timestamp(path) != stamp) return Refuse("changed");
                if (!Unlocked && GameRunning()) return Refuse("game");
                var backups = Directory.CreateDirectory(Path.Combine(keep, build, "backups"));
                var backup = $"actionmaps-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}.xml";
                File.Copy(path, Path.Combine(backups.FullName, backup));
                if (!File.Exists(original)) File.Copy(path, original);
                Files.Replace(path, contents);
                var user = User(build, path);
                return operation == "import" ? Results.Ok(new { ok = true, backup, took, skipped, user })
                    : Results.Ok(new { ok = true, backup, user });
            }
            catch (InvalidDataException e) { return Refuse(e.Message); }
            catch (XmlException) { return Refuse("not a keybind file"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return Refuse("could not access keybind files");
            }
        }
    }

    private IResult SaveProfile(string build, string dir, Profiles source, JsonObject request, bool install)
    {
        var name = request["name"].Text()?.Trim() ?? "";
        int took = 0;
        if (install)
        {
            name = string.IsNullOrEmpty(source.Name) ? Regex.Replace(name, @"(?i)^layout_|_exported\.xml$|\.xml$", "") : source.Name;
            name = Regex.Replace(name, @"[^A-Za-z0-9_-]+", "_").Trim('_');
            if (name.Length > 36) name = name[..36];
            if (name == "") name = "FRIENDS_BINDS";
            var clean = new XElement("ActionMaps");
            (took, _) = BindingEditor.Import(source.Content, clean, null, "install", null);
            if (took == 0) return Refuse("no binds in it");
            source = new Profiles(name, clean);
        }
        else if (!Regex.IsMatch(name, @"^[A-Za-z0-9_-]{1,40}\z")) return Refuse("bad name");

        var folder = Directory.CreateDirectory(Profiles.Folder(dir)).FullName;
        var file = $"layout_{name}_exported.xml";
        for (int n = 2; install && n < 100 && File.Exists(Path.Combine(folder, file)); n++)
            file = $"layout_{name}_{n}_exported.xml";
        var path = Path.Combine(folder, file);
        bool overwrite = !install && request["overwrite"] is JsonValue flag && flag.TryGetValue<bool>(out var replace) && replace;
        if (!overwrite && File.Exists(path)) return Results.Conflict(new { ok = false, why = "exists", file });
        Files.Replace(path, source.Export(name), overwrite);
        var profiles = Profiles.Read(dir, build, ListPath(build));
        return install ? Results.Ok(new { ok = true, file, name, took, profiles }) : Results.Ok(new { ok = true, file, profiles });
    }

    private IResult OpenFolder(string dir, string? file)
    {
        var folder = Directory.CreateDirectory(Profiles.Folder(dir)).FullName;
        if (!options.Test && OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            if (file != null && Regex.IsMatch(file, @"^[\w .()-]+\.xml\z", RegexOptions.IgnoreCase) && File.Exists(Path.Combine(folder, file)))
            {
                start.ArgumentList.Add("/select,");
                start.ArgumentList.Add(Path.Combine(folder, file));
            }
            else start.ArgumentList.Add(folder);
            Process.Start(start)?.Dispose();
        }
        return Results.Ok(new { ok = true });
    }
}
