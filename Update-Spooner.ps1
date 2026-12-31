# Build only from this local checkout. Never source executables from the asset updater.
param(
    [string]$Destination = (Join-Path $PSScriptRoot 'src\SpoonerSystems.Desktop\bin\standalone'),
    [switch]$NativeOnly,
    [switch]$Rollback
)
$ErrorActionPreference = 'Stop'
$edition = if ($NativeOnly) { 'Spooner-Native' } else { 'Spooner' }
$Destination = [IO.Path]::GetFullPath($Destination)
$launcher = Join-Path $Destination "Start $edition.cmd"
$previous = Join-Path $Destination "$edition.previous"
function Read-Edition([string]$Path) {
    $text = [IO.File]::ReadAllText($Path)
    if ($text -cnotmatch ('\A@start "" "%~dp0(' + $edition + '-[0-9]+\.[0-9]+\.[0-9]+-win-x64-[0-9]{8}-[0-9]{6})\\SpoonerSystems\.Desktop\.exe"\s*\z')) {
        throw "Unrecognized launcher, leaving it untouched: $Path"
    }
    return $Matches[1]
}
$current = $null
if (Test-Path -LiteralPath $launcher) { $current = Read-Edition $launcher }
if ($Rollback) {
    if (!$current -or !(Test-Path -LiteralPath $previous)) { throw "No previous $edition build available" }
    $folder = Read-Edition $previous
} else {
    $messages = & (Join-Path $PSScriptRoot 'Publish-Spooner.ps1') -Destination $Destination -NativeOnly:$NativeOnly
    $messages | Write-Output
    $result = @($messages)[-1]
    if ($result -notlike 'Standalone dashboard ready in *') { throw 'Publish did not complete' }
    $folder = Split-Path -Leaf $result.Substring('Standalone dashboard ready in '.Length)
}
$root = Join-Path $Destination $folder
foreach ($file in 'SpoonerSystems.Desktop.exe','SpoonerSystems.Desktop.dll','SpoonerSystems.Server.dll','coreclr.dll','VERSION','resources/tables/hangar_data.json') {
    if (!(Test-Path -LiteralPath (Join-Path $root $file) -PathType Leaf)) { throw "Incomplete package: $file" }
}
if ((Test-Path -LiteralPath (Join-Path $root 'app/index.html')) -eq [bool]$NativeOnly) { throw 'Incorrect package edition' }
$tmp = Join-Path $Destination ([IO.Path]::GetRandomFileName())
try {
    [IO.File]::WriteAllText($tmp,('@start "" "%~dp0' + $folder + '\SpoonerSystems.Desktop.exe"' + "`r`n"),[Text.Encoding]::ASCII)
    if ((Read-Edition $tmp) -cne $folder) { throw 'Invalid build name' }
    if ($current) {
        [IO.File]::Replace($tmp,$launcher,$previous)
    } else {
        [IO.File]::Move($tmp,$launcher)
    }
} finally {
    if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) }
}
Write-Output "Active build: $folder. Use $launcher after closing the running dashboard."
