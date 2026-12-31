param([string]$Destination = (Join-Path $PSScriptRoot 'src\SpoonerSystems.Desktop\bin\standalone'))

$ErrorActionPreference = 'Stop'
$version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'VERSION') -Raw).Trim()
if ($version -notmatch '^[0-9]+(\.[0-9]+){2}$') { throw 'Unexpected VERSION' }
$target = Join-Path $Destination ("Spooner-{0}-win-x64-{1}" -f $version,(Get-Date -Format 'yyyyMMdd-HHmmss'))
if (Test-Path -LiteralPath $target) { throw "Output folder already exists at $target" }
$output = (New-Item -ItemType Directory -Path $target).FullName
$project = Join-Path $PSScriptRoot 'src\SpoonerSystems.Desktop\SpoonerSystems.Desktop.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $output
if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed' }

# Browser clients and native resources have separate roots.
foreach ($name in @('app','resources','models','VERSION','LICENSE','THIRD-PARTY.txt')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $output -Recurse
}
$server = (New-Item -ItemType Directory -Path (Join-Path $output 'server')).FullName
foreach ($name in @('telemetry_schema.bin','contract_rewards.json','game_actions_extra.json','game_words.json',
                   'kit_map.json','pressable.json','ship_names.json','weapon_names.json')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "server\$name") -Destination $server
}
foreach ($file in @('SpoonerSystems.Desktop.exe','coreclr.dll','app\index.html','resources\voice\daniel\oxygen.mp3',
                    'resources\pilot\pilot.glb','resources\languages\i18n_table.txt','resources\tables\map_data.json',
                    'models\holo','keybinds\LIVE.json','server\telemetry_schema.bin','LogData\blueprints.json')) {
    if (-not (Test-Path -LiteralPath (Join-Path $output $file))) { throw "Missing $file" }
}
if ((Test-Path -LiteralPath (Join-Path $output 'data')) -or
    (Get-ChildItem -LiteralPath $output -File -Recurse | Where-Object { $_.Name -match '\.py[co]?$|^python.*\.(exe|dll)$' })) {
    throw 'Unexpected private data or Python runtime in output'
}
Write-Output "Standalone dashboard ready in $output"
