using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal sealed record Appearance(string Accent = "#5FD8F5", string Background = "#04080D",
    string Font = "Barlow", int Opacity = 100, string Language = "en")
{
    public Appearance() : this("#5FD8F5") { }
    internal static readonly string[] Fonts = ["Barlow","Segoe UI","Arial","Verdana","Consolas"];
    internal static readonly string[] Languages = ["en","de","fr","es","pt","it","nl","pl","cs","tr","ru","uk","ja","ko","zh-Hans","zh-Hant"];
    internal static readonly string[] Names = ["English","Deutsch","Français","Español","Português","Italiano",
        "Nederlands","Polski","Čeština","Türkçe","Русский","Українська","日本語","한국어","简体中文","繁體中文"];
    internal static Appearance Active { get; private set; } = new();
    private static Dictionary<string,string> translations = new();
    internal static string Translate(string text) => translations.GetValueOrDefault(text,text);
    // Translate the display template only. SelectedItem remains the original command or filter value.
    internal static readonly Avalonia.Controls.Templates.FuncDataTemplate<string> LocalizedChoice =
        new((key, _) => new TextBlock { Text = Translate(key ?? "") });

    internal static bool Valid(string? color) => color?.Length == 7 && Regex.IsMatch(color,"^#[0-9a-fA-F]{6}$");
    internal Appearance Normalize() => new(Valid(Accent) ? Accent : "#5FD8F5", Valid(Background) ? Background : "#04080D",
        Fonts.Contains(Font) ? Font : Fonts[0], Math.Clamp(Opacity,45,100), Languages.Contains(Language) ? Language : "en");

    internal static void Load()
    {
        var path = Path.ChangeExtension(WindowSettings.FilePath,"appearance.json");
        try
        {
            if (File.Exists(path)) Active = JsonSerializer.Deserialize<Appearance>(File.ReadAllBytes(path))?.Normalize() ?? new();
            if (Active.Language != "en") translations = Words(DashboardServer.DistributionDirectory,Active.Language);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal static Dictionary<string,string> Words(string root,string language)
    {
        var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        int index = Array.IndexOf(Languages,language);
        if (index <= 0) return result;
        string file = index < 6 ? "i18n_table" : $"lang_{language}";
        var vocabulary = Path.Combine(root,"resources","languages",file+".txt");
        // Signed upstream bundles have only the literal vocabulary block.
        var lines = File.Exists(vocabulary) ? File.ReadLines(vocabulary) :
            File.ReadLines(Path.Combine(root,"app","app-js",file+".js")).Skip(1).TakeWhile(l => !l.Contains((char)96));
        foreach (var line in lines)
        {
            if (line.StartsWith('#')) continue;
            var cells = line.Split('|',StringSplitOptions.TrimEntries);
            if (cells[0].Length > 0 && cells.ElementAtOrDefault(index < 6 ? index : 1) is {Length:>0} value)
                result.TryAdd(cells[0],value);
        }
        using var native=typeof(Appearance).Assembly.GetManifestResourceStream("native.txt")!;
        using var reader=new StreamReader(native);
        var column=Array.IndexOf(reader.ReadLine()!.Split('|'),language);
        while(reader.ReadLine() is {} row)
        {
            var fields=row.Split('|');
            if(column>0 && fields.Length>column) result.TryAdd(fields[0],fields[column]);
        }
        // Keep native captions and action IDs stable while reusing the signed vocabulary.
        foreach (var (caption, key) in new (string,string)[] {
            ("Edit reporting structure","Change the chart"), ("Reporting structure","Org chart"),
            ("Remove empty branch","Remove this branch"), ("Discord notifications","Discord feed"),
            ("Team goals","Org goals"), ("Post team goal","Post this goal"), ("Team goal","New org goal"),
            ("Discord webhook URL","Paste the webhook link from Discord"),
            ("Set start","Start here"), ("Import code","Use this code"), ("Friend","Friends"),
            ("Send marker to friend","Send marker"), ("SPOON- marker code","Marker code"),
            ("Factory","Stock"), ("Rest","Resting"), ("Locations","Places"), ("Course","Route"),
            ("Saved markers","My markers"), ("Mission pins","Missions"), ("Report missing location","Missing location"),
            ("Submit location report","Send report"), ("Save / edit","Edit marker"), ("Follow","Follow my ship"),
            ("Make code","Show a code"), ("Save marker","Add marker"),
            ("All locations","Places"), ("Save changes","Save the changes"), ("Stock fit","Stock"),
            ("Fetch reports","Open reports"), ("Plot run","Plot course")
        })
            if (result.TryGetValue(key,out var value)) result.TryAdd(caption,value);
        foreach (var seat in new[] {"Pilot","Co-pilot","Drone","Front","Left","Right"})
        {
            var action = seat is "Front" or "Left" or "Right" ? "scrape" : "fracture";
            result[$"{seat} · {action}"] = $"{result[seat]} · {result[action]}";
        }
        if (result.TryGetValue("Loadout",out var fit))
            for (int n=1;n<=4;n++) result.TryAdd($"Fit {n}",$"{fit} {n}");
        // Add desktop-only messages last so shared translations and aliases take priority.
        using var messages = typeof(Appearance).Assembly.GetManifestResourceStream("desktop.json")!;
        using var catalog = JsonDocument.Parse(messages);
        var locale = catalog.RootElement.GetProperty(language);
        foreach (var entry in locale.EnumerateObject())
            result.TryAdd(entry.Name, entry.Value.GetString()!);
        return result;
    }

    internal static void Apply(Window window)
    {
        if (Active.Opacity < 100) window.Opacity = Active.Opacity / 100d;
        if (translations.Count == 0) return;
        // Only localize static chrome, never telemetry, commands or user data.
        foreach (var item in window.GetLogicalDescendants().ToArray())
        {
            if (item is Expander {Header:string header} expander && translations.TryGetValue(header,out var heading))
                expander.SetCurrentValue(Expander.HeaderProperty,heading);
            if (item is ComboBox {PlaceholderText:string prompt} picker && translations.TryGetValue(prompt,out var choice))
                picker.SetCurrentValue(ComboBox.PlaceholderTextProperty,choice);
            if (item is TextBox {PlaceholderText:string hint} box && translations.TryGetValue(hint,out var placeholder))
                box.SetCurrentValue(TextBox.PlaceholderTextProperty,placeholder);
            if (item is Button {Content:string caption} button && translations.TryGetValue(caption,out var title))
                button.SetCurrentValue(ContentControl.ContentProperty,title);
            if (item is Control control && ToolTip.GetTip(control) is string tip && translations.TryGetValue(tip, out var help))
                ToolTip.SetTip(control, help);
            if (item is TextBlock {Text:string text} label && (window is MainWindow || label.Classes.Contains("label") || label.Classes.Contains("section"))
                && translations.TryGetValue(text,out var translated))
                label.SetCurrentValue(TextBlock.TextProperty,translated);
        }
    }
}

internal sealed partial class DesktopSettings
{
    private static bool Readable(Appearance pair)
    {
        static double Brightness(Color c) => .21*c.R + .72*c.G + .07*c.B;
        return Brightness(Color.Parse(pair.Background)) <= 100 &&
            Brightness(Color.Parse(pair.Accent)) - Brightness(Color.Parse(pair.Background)) >= 75;
    }

    private Control AppearancePanel()
    {
        var prefs = sharedColors = main.ReadDesk<Appearance>("appearance").Normalize();
        var accent = new TextBox { Text = prefs.Accent, Width=110, MaxLength=7 };
        var bg = new TextBox { Text = prefs.Background, Width=110, MaxLength=7 };
        var opacity = new NumericUpDown { Minimum=45, Maximum=100, Value=prefs.Opacity, Width=100 };
        var status = Label(Appearance.Translate("Restart to apply."));
        var sample = Label("Spooner Systems","section");
        var swatch = new Border {Child=sample, Padding=new(12)};
        void Preview()
        {
            if (Appearance.Valid(accent.Text)) sample.Foreground = Brush.Parse(accent.Text!);
            if (Appearance.Valid(bg.Text)) swatch.Background = Brush.Parse(bg.Text!);
        }
        accent.TextChanged += (_,_) => Preview();
        bg.TextChanged += (_,_) => Preview();
        Preview();
        Button Preset(string name, string color, string surface) =>
            Command(name,() => { accent.Text=color; bg.Text=surface; });
        var font = Choice("Font",Appearance.Fonts,Array.IndexOf(Appearance.Fonts,prefs.Font),_=>{});
        var lang = Choice("Language",Appearance.Names,Array.IndexOf(Appearance.Languages,prefs.Language),_=>{});
        syncAppearance = colors => { accent.Text=colors.Accent; bg.Text=colors.Background; lang.SelectedIndex=Array.IndexOf(Appearance.Languages,colors.Language); };
        return Card("Appearance",Row(Preset("Ice","#5FD8F5","#04080D"),Preset("Amber","#F7B853","#110D06"),
            Preset("Jade","#5FE5BC","#03130F"),Preset("Violet","#BFA6FF","#100B1A")),
            Row(Label(Appearance.Translate("Accent")),accent,Label(Appearance.Translate("Background")),bg,swatch),
            Row(Label(Appearance.Translate("Font")),font,Label(Appearance.Translate("Opacity %")),opacity,Label(Appearance.Translate("Language")),lang),
            Row(Command("Save appearance",() =>
            {
                if (!Appearance.Valid(accent.Text) || !Appearance.Valid(bg.Text))
                { status.Text=Appearance.Translate("Use six hexadecimal digits after #."); return; }
                var colors = new Appearance(accent.Text!,bg.Text!,Appearance.Fonts[font.SelectedIndex],
                    (int)(opacity.Value ?? 100),Appearance.Languages[lang.SelectedIndex]).Normalize();
                if (!Readable(colors))
                { status.Text=Appearance.Translate("Choose more contrast between accent and background."); return; }
                if (main.Keep("appearance",colors)) sharedColors = colors;
                status.Text = sharedColors == colors ? Appearance.Translate("Saved. Restart to apply.") : Appearance.Translate("Could not save appearance.");
            },true),status));
    }
}
