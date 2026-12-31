using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticFiles;

namespace SpoonerSystems.Server;

internal sealed partial class SocialRelay
{
    private static readonly FileExtensionContentTypeProvider Mime = new();
    private const string Head = """
        <meta name="apple-mobile-web-app-capable" content="yes"><meta name="mobile-web-app-capable" content="yes">
        <meta name="apple-mobile-web-app-title" content="Spooner"><meta name="apple-mobile-web-app-status-bar-style" content="black">
        <meta name="theme-color" content="#04080d"><link rel="apple-touch-icon" href="/app-icon-180.png"><link rel="manifest" href="/app.webmanifest">
        """;
    private const string PairPage = """
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        """ + Head + """
        <title>Spooner Systems</title><style>
        body{margin:0;min-height:100vh;display:grid;place-items:center;background:#04080d;color:#dceaf2;font:18px/1.5 system-ui}
        main{width:min(420px,86vw)}h1{font-size:24px;letter-spacing:.14em}p{color:#9fb6c4}
        button,#c{display:block;width:100%;padding:14px;box-sizing:border-box;font:inherit;border:1px solid #5fd8f5;border-radius:6px}
        button{background:#5fd8f5;color:#04080d;cursor:pointer}#c{background:#081620;color:white;letter-spacing:.15em;text-transform:uppercase}
        label{display:block;margin:16px 0}
        </style></head><body><main><h1>SPOONER SYSTEMS</h1>
        <p>On your PC, open Settings and choose SHOW A CODE. Enter the code here to pair this device.</p>
        <form id="f"><input id="c" aria-label="Pairing code" required autocomplete="one-time-code" maxlength="16">
        <label><input id="l" type="checkbox"> Use the lite dashboard</label><button id="b">PAIR DEVICE</button></form>
        <p id="e" role="alert"></p></main><script>
        const c=document.querySelector('#c'),b=document.querySelector('#b'),e=document.querySelector('#e');
        if(location.hash){c.value=location.hash.slice(1).replace(/[^A-Za-z0-9]/g,'');history.replaceState(null,'','/pair')}
        document.querySelector('#f').onsubmit=async ev=>{
          ev.preventDefault();b.disabled=true;e.textContent='';
          try{
            const r=await fetch('/pair',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({code:c.value})});
            const j=await r.json();
            if(j.ok){location.replace('/remote'+(document.querySelector('#l').checked?'?lite':''));return}
            e.textContent=j.why;
          }catch{e.textContent="Your PC didn't answer. Is it on the same Wi-Fi?"}
          b.disabled=false;
        };
        </script></body></html>
        """;

    private sealed class DevicePage(string html) : IResult
    {
        public Task ExecuteAsync(HttpContext context)
        {
            context.Response.Headers.ContentSecurityPolicy += DashboardAssets.ScriptRule(html);
            return Results.Content(html, "text/html; charset=utf-8").ExecuteAsync(context);
        }
    }

    private IResult? PublicAsset(string path, bool paired)
    {
        if (path == "/pair" || !paired && path is "/" or "/remote") return new DevicePage(PairPage);
        if (path is "/app-icon-180.png" or "/app-icon-192.png" or "/app-icon-512.png") return Asset("app/css" + path);
        if (path == "/app.webmanifest") return Results.Ok(new
        {
            name = "Spooner Systems", short_name = "Spooner", id = "/remote", start_url = "/remote", scope = "/",
            display = "standalone", background_color = "#04080d", theme_color = "#04080d",
            icons = new[] { 192, 512 }.Select(n => new { src = $"/app-icon-{n}.png", sizes = $"{n}x{n}", type = "image/png" })
        });
        return null;
    }

    private IResult PrivateAsset(string path)
    {
        if (path == "/remote") return Asset("app/index.html");
        if (Regex.IsMatch(path, @"^/models/(?:holo/)?[A-Za-z0-9_-]+\.glb\z")) return NavigationAssets.Model(options, Path.GetFileName(path));
        if (path == "/style.css" || Regex.IsMatch(path,
            @"^/(?:js|lib|fonts|pilot|bp|css|app-js|app-css|app-fonts|map-js|map|dev-css)/(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)*\.[a-z0-9]+\z",
            RegexOptions.NonBacktracking)) return Asset("app" + path);
        return Results.NotFound();
    }

    private string? Resolve(string relative)
    {
        var path = options.Distribution;
        foreach (var segment in relative.Split('/'))
        {
            path = Path.Combine(path, segment);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        }
        return path;
    }

    private IResult Asset(string relative)
    {
        try
        {
            if (Resolve(relative) is not string path || !File.Exists(path)) return Results.NotFound();
            if (relative == "app/index.html")
                return new DevicePage(File.ReadAllText(path).Replace("<title>", Head + "<title>"));
            return Results.File(path, Mime.TryGetContentType(path, out var type) ? type : "application/octet-stream");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Results.NotFound(); }
    }
}
