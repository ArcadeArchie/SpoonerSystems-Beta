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

// Buildings are declared as model-to-site lists. A space before an underscore
// belongs to the site id. The station table maps in the other direction.
var buildingSource = File.ReadAllText(Path.Combine(source,"map_bld.js"));
var blocks = buildingSource.Split("export const BLD=");
if (blocks.Length != 2) throw new InvalidDataException("Missing building index");
var models = new Dictionary<string,string>();
const string pair = """(\w+):("(?:\\.|[^"\\])*")""";
foreach (Match item in Regex.Matches(blocks[0],pair))
    foreach (var id in Regex.Split(ReadString(item), " (?!_)"))
        models[id] = "b/" + item.Groups[1].Value;
foreach (Match item in Regex.Matches(blocks[1].Split(",SEAT=")[0],pair))
    models[item.Groups[1].Value] = ReadString(item);
models["Stanton2_Orison"] = "orison";
using var atlas = JsonDocument.Parse(File.ReadAllText(Path.Combine(tables,"map_data.json")));
foreach (var place in atlas.RootElement.GetProperty("MAP").GetProperty("places").EnumerateArray())
{
    var id = place.GetProperty("id").GetString()!;
    if (place.TryGetProperty("comm",out var comm) && comm.GetInt32()>0) models[id] = "commarray";
    else if (id.Contains("_OLP_")) models[id] = "olp";
    else if (place.TryGetProperty("m",out var model)) models.TryAdd(id,model.GetString()!);
}
foreach(var path in models.Values.Append("terraformer").Distinct())
    if (!Regex.IsMatch(path,@"^(b/)?[\w-]+$") || !File.Exists(Path.Combine("resources/map",path+".glb")))
        throw new InvalidDataException($"Missing map model {path}");
var life = File.ReadAllText(Path.Combine(source,"map_life.js"));
var axes = Regex.Match(life,@"export const GENESIS=(\[\[.*?\]\]);",RegexOptions.Singleline);
using var genesis = JsonDocument.Parse(axes.Groups[1].Value);
if (genesis.RootElement.GetArrayLength() == 0 || genesis.RootElement.EnumerateArray().Any(axis => axis.GetArrayLength() != 3))
    throw new InvalidDataException("Invalid Nyx axes");
using var output = File.Create(Path.Combine(tables,"map_models.json"));
using var writer = new Utf8JsonWriter(output);
writer.WriteStartObject();
writer.WriteStartObject("models");
foreach (var entry in models) writer.WriteString(entry.Key,entry.Value);
writer.WriteEndObject();
writer.WritePropertyName("genesis");
genesis.RootElement.WriteTo(writer);
writer.WriteEndObject();
writer.Flush();
output.WriteByte(10);

static string ReadString(Match item)
{
    using var value = JsonDocument.Parse(item.Groups[2].Value);
    return value.RootElement.GetString()!;
}
