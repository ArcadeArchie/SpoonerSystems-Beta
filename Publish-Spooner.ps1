param(
    [string]$Destination = (Join-Path $PSScriptRoot 'src\SpoonerSystems.Desktop\bin\standalone'),
    [switch]$NativeOnly,
    [switch]$Archive
)

$ErrorActionPreference = 'Stop'
$version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'VERSION') -Raw).Trim()
if ($version -notmatch '^[0-9]+(\.[0-9]+){2}$') { throw 'Unexpected VERSION' }
$edition = if ($NativeOnly) { 'Spooner-Native' } else { 'Spooner' }
$target = Join-Path $Destination ("{0}-{1}-win-x64-{2}" -f $edition,$version,(Get-Date -Format 'yyyyMMdd-HHmmss'))
if (Test-Path -LiteralPath $target) { throw "Output folder already exists at $target" }
$output = (New-Item -ItemType Directory -Path $target).FullName
$project = Join-Path $PSScriptRoot 'src\SpoonerSystems.Desktop\SpoonerSystems.Desktop.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true -p:EnableWindowsTargeting=true -p:DebugType=None -p:DebugSymbols=false -o $output
if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed' }

# Browser clients and native resources have separate roots.
if (-not $NativeOnly) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'app') -Destination $output -Recurse
    if (-not (Test-Path -LiteralPath (Join-Path $output 'app\index.html'))) { throw 'Browser dashboard missing' }
}
foreach ($name in @('resources','models','VERSION','LICENSE','THIRD-PARTY.txt')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $output -Recurse
}
$server = (New-Item -ItemType Directory -Path (Join-Path $output 'server')).FullName
foreach ($name in @('telemetry_schema.bin','contract_rewards.json','game_actions_extra.json','game_words.json',
                   'kit_map.json','pressable.json','ship_names.json','weapon_names.json')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "server\$name") -Destination $server
}
foreach ($file in @('SpoonerSystems.Desktop.exe','coreclr.dll','resources\voice\daniel\oxygen.mp3',
                    'resources\pilot\pilot.glb','resources\languages\i18n_table.txt','resources\tables\map_data.json',
                    'resources\languages\native.txt','SpoonerSystems.Desktop.dll','SpoonerSystems.Server.dll',
                    'resources\tables\hangar_data.json','resources\tables\salvage_data.json','resources\tables\wreck_data.json',
                    'resources\voice\daniel\boost.mp3','resources\voice\daniel\boostout.mp3',
                    'models\holo','keybinds\LIVE.json','server\telemetry_schema.bin','LogData\blueprints.json')) {
    if (-not (Test-Path -LiteralPath (Join-Path $output $file))) { throw "Missing $file" }
}
$files = Get-ChildItem -LiteralPath $output -File -Recurse
if ((Test-Path -LiteralPath (Join-Path $output 'data')) -or
    ($files | Where-Object { $_.Name -match '\.py[co]?$|^python.*\.(exe|dll)$|WebView2|^SpoonerSystems\.exe$' })) {
    throw 'Unexpected private data or legacy runtime in output'
}
if ($NativeOnly -and ($files | Where-Object { $_.Extension -in @('.js','.html') })) {
    throw 'Unexpected browser assets in native-only package'
}
Write-Output "Standalone dashboard ready in $output"
if ($Archive) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Update-Spooner.ps1') -Destination $output
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = "$output.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($output,$zip,[IO.Compression.CompressionLevel]::Fastest,$false)
    Write-Output "Package: $zip"
    Write-Output "SHA256: $((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash)"
}
