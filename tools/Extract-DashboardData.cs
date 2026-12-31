// Run from the repository root after changing the bundled web data.
// Read constant declarations only. Never execute dashboard code.
using System.Text.Json;
using System.Text.RegularExpressions;

var source = Path.Combine("app","app-js");
var tables = Directory.CreateDirectory("resources/tables").FullName;
var languages = Directory.CreateDirectory("resources/languages").FullName;
foreach (var name in new[] {"map_data","mining_data","break_data","hangar_data","salvage_data","wreck_data"})
{
    bool shipData = name is "hangar_data" or "salvage_data" or "wreck_data";
    var data = File.ReadAllText(Path.Combine(shipData ? "app/js" : source,name + ".js")).Trim();
    const string prefix = "export const ";
    if (!data.StartsWith(prefix,StringComparison.Ordinal)) throw new JsonException(name);
    // Drop the browser-only map extension that reads localStorage.
    int end = data.IndexOf(";try{",StringComparison.Ordinal);
    data = "{" + data[prefix.Length..(end < 0 ? data.Length : end)].TrimEnd(';') + "}";
    data = Regex.Replace(data, """ "(?:\\.|[^"\\])*" | '(?:\\.|[^'\\])*' | `[^`]*` | !(?<bool>[01]) | (?<key>\w+)[:=] | (?<!\d)(?<dot>\.)(?=\d) """,
        m => m.Groups["bool"].Success ? (m.Groups["bool"].Value == "0" ? "true" : "false") :
             m.Groups["key"].Success ? "\"" + m.Groups["key"].Value + "\":" :
             m.Groups["dot"].Success ? "0." : m.Value[0] == '"' ? m.Value :
             "\"" + JsonEncodedText.Encode(m.Value[1..^1].Replace("\\'", "'")) + "\"", RegexOptions.IgnorePatternWhitespace);
    using var document = JsonDocument.Parse(data);
    File.WriteAllText(Path.Combine(tables,name + ".json"),(shipData ? document.RootElement.EnumerateObject().First().Value : document.RootElement).GetRawText() + "\n");
}

foreach (var file in Directory.EnumerateFiles(source,"lang_*.js").Append(Path.Combine(source,"i18n_table.js")))
{
    var lines = File.ReadAllLines(file);
    if (!lines[0].StartsWith("export const ") || !lines[0].EndsWith('`')) throw new InvalidDataException(file);
    int end = Array.FindIndex(lines,1,line => line.Contains('`'));
    if (end < 2) throw new InvalidDataException(file);
    var words = string.Join('\n',lines[1..end]) + "\n";
    File.WriteAllText(Path.Combine(languages,Path.GetFileNameWithoutExtension(file) + ".txt"),words);
}
