using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Server;

internal static class DashboardAssets
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8", [".json"] = "application/json", [".glb"] = "model/gltf-binary",
        [".png"] = "image/png", [".svg"] = "image/svg+xml", [".ico"] = "image/x-icon",
        [".woff2"] = "font/woff2", [".mp3"] = "audio/mpeg", [".webp"] = "image/webp", [".txt"] = "text/plain"
    };

    private static readonly Regex Inline = new(@"<script(?![^>]*\bsrc\s*=)[^>]*>(.*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));

    internal static string ScriptRule(string html)
    {
        var hashes = Inline.Matches(html.ReplaceLineEndings("\n")).Select(m =>
            "'sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(m.Groups[1].Value))) + "'");
        return $"; script-src 'self' 'wasm-unsafe-eval' {string.Join(' ', hashes)}; worker-src 'self' blob:";
    }

    public static double Version(ServerOptions options) =>
        Math.Max(LastChange(Path.Combine(options.Distribution, "app")), LastChange(Path.Combine(options.Distribution, "resources")));

    private static double LastChange(string root)
    {
        try
        {
            if (!Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return 0;
            var files = new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true
            });
            return files.Select(f => (f.LastWriteTimeUtc - DateTime.UnixEpoch).TotalSeconds).DefaultIfEmpty().Max();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    // Both listeners must preserve the browser's original URLs. Never expose
    // private tables or language exports through this mapping.
    internal static string? Resolve(ServerOptions options, string relative)
    {
        var root = "app";
        if (Directory.Exists(Path.Combine(options.Distribution,"resources")))
        {
            if (relative.StartsWith("map-js/",StringComparison.Ordinal)) relative = "app-js/" + relative[7..];
            if (relative.StartsWith("app-fonts/",StringComparison.Ordinal)) relative = "fonts/" + relative[10..];
            if (relative.Split('/',2)[0] is "fonts" or "map" or "bp" or "pilot" or "voice" ||
                relative is "css/app-icon-180.png" or "css/app-icon-192.png" or "css/app-icon-512.png")
                root = "resources";
        }
        var path = Path.Combine(options.Distribution,root);
        foreach (var segment in relative.Split('/'))
        {
            if (segment.Length == 0 || segment.StartsWith('.') || segment.EndsWith('.') || segment.EndsWith(' ') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            path = Path.Combine(path,segment);
        }
        return File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ? path : null;
    }

    public static void Map(WebApplication app, RouteGroupBuilder api, ServerOptions options, bool desktop)
    {
        api.MapGet("/appver", () => new { v = Version(options) });
        app.MapGet("/desktop-mirror", (HttpContext context) =>
        {
            const string page = """
                <!doctype html><meta charset="utf-8"><title>Spooner Systems · Instruments</title>
                <style>body{margin:0;background:#071219;color:#82deed;display:grid;place-items:center;height:100vh;font:15px system-ui}img{width:100%;height:100vh;object-fit:contain}</style>
                <div>Waiting for the desktop instrument board</div><img hidden alt="Dashboard">
                <script>
                const image=document.querySelector('img'), note=document.querySelector('div');
                let timer;
                function clear(){image.hidden=true;image.removeAttribute('src');note.hidden=false}
                const stream=new EventSource('/api/mirror/live?ch=desktop');
                stream.onmessage=e=>{
                  const src=JSON.parse(e.data).canvases?.[0];
                  if(!src?.startsWith('data:image/png;base64,')){clear();return}
                  note.hidden=true;image.hidden=false;image.src=src;clearTimeout(timer);timer=setTimeout(clear,3000)
                };
                stream.onerror=clear;
                </script>
                """;
            context.Response.Headers.ContentSecurityPolicy += ScriptRule(page);
            return Results.Content(page,"text/html; charset=utf-8");
        });
        api.MapGet("/who", () => new { app = "spooner", root = options.Root, pid = Environment.ProcessId,
            page = options.BrowserEnabled && File.Exists(Path.Combine(options.Distribution, "app", "index.html")) });
        if (!options.BrowserEnabled) return;
        app.MapGet("/stream", () => Results.Content(
            "<!doctype html><meta charset=utf-8><title>Spooner Systems</title><body>SPOONER // SYSTEMS &nbsp; THE STREAM VIEW HAS BEEN REMOVED</body>",
            "text/html; charset=utf-8"));
        app.MapGet("/{**asset}", (HttpContext context, string? asset) =>
        {
            if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/models"))
                return Results.NotFound();
            var relative = string.IsNullOrEmpty(asset) ? "index.html" : asset;
            if (!Types.TryGetValue(Path.GetExtension(relative), out var type)) return Results.NotFound();
            try
            {
                if (relative is "pilot/guns/gun_check.json" or "pilot/guns/gun_holds.json")
                {
                    var saved = Path.Combine(options.Data, Path.GetFileName(relative));
                    if (File.Exists(saved) && !File.GetAttributes(saved).HasFlag(FileAttributes.ReparsePoint))
                        return Results.File(saved, type);
                }
                if (Resolve(options,relative) is not string path) return Results.NotFound();
                context.Response.Headers.CacheControl = "no-cache";
                // Forward the bundled friends module's show/dismiss events only.
                // Don't emulate WebView2 or enable its other host commands.
                if (desktop && relative == "app-js/friends.js")
                {
                    var script = File.ReadAllText(path);
                    return Results.Content(script.Replace("W({type:\"overlay\"", "spoonerNotice({type:\"overlay\"")
                        .Replace("W({type:\"overlay-done\"", "spoonerNotice({type:\"overlay-done\"")
                        .Replace("$({type:\"overlay\"", "spoonerNotice({type:\"overlay\"")
                        .Replace("$({type:\"overlay-done\"", "spoonerNotice({type:\"overlay-done\"") + """

                        function spoonerNotice(e) {
                          fetch('/api/desktop/overlay',{method:'POST',headers:{'Content-Type':'application/json'},
                            body:JSON.stringify(e)}).catch(()=>{});
                        }
                        """, type);
                }
                if (!type.StartsWith("text/html")) return Results.File(path, type, enableRangeProcessing: true);

                // Hash only inline scripts, using the same newline normalization as the browser.
                var bytes = File.ReadAllBytes(path);
                context.Response.Headers.ContentSecurityPolicy += ScriptRule(Encoding.UTF8.GetString(bytes));
                return Results.Bytes(bytes, type);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Results.NotFound(); }
        });
    }
}
