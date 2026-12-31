# Install a trusted package or build from a local checkout.
[CmdletBinding(DefaultParameterSetName="Build")]
param(
    [string]$Destination = (Join-Path $PSScriptRoot 'src\SpoonerSystems.Desktop\bin\standalone'),
    [switch]$NativeOnly,
    [Parameter(ParameterSetName="Install",Mandatory)][ValidateNotNullOrEmpty()][string]$Package,
    [Parameter(ParameterSetName="Install",Mandatory)][ValidatePattern("^[0-9a-fA-F]{64}$")][string]$Sha256,
    [Parameter(ParameterSetName="Rollback")][switch]$Rollback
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
function Test-Build([string]$root) {
    foreach ($file in 'SpoonerSystems.Desktop.exe','SpoonerSystems.Desktop.dll','SpoonerSystems.Server.dll','coreclr.dll','VERSION','resources/tables/hangar_data.json') {
        if (!(Test-Path -LiteralPath (Join-Path $root $file) -PathType Leaf)) { throw "Incomplete package: $file" }
    }
    if ((Test-Path -LiteralPath (Join-Path $root 'app/index.html')) -eq [bool]$NativeOnly) { throw 'Incorrect package edition' }
}
function Install-Archive {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Directory]::CreateDirectory($Destination) | Out-Null
    $stage = Join-Path $Destination ([IO.Path]::GetRandomFileName())
    New-Item -ItemType Directory -Path $stage | Out-Null
    try {
        $zip = Join-Path $stage 'package.zip'
        if ($Package -match '^https://') {
            Invoke-WebRequest -UseBasicParsing -Uri $Package -OutFile $zip -MaximumRedirection 0
        } else {
            Copy-Item -LiteralPath $Package -Destination $zip
        }
        if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $Sha256) {
            throw 'Package checksum mismatch'
        }
        $payload = Join-Path $stage 'build'
        [IO.Compression.ZipFile]::ExtractToDirectory($zip,$payload)
        Test-Build $payload
        $version = [IO.File]::ReadAllText((Join-Path $payload 'VERSION')).Trim()
        if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Unexpected VERSION' }
        $name = "{0}-{1}-win-x64-{2}" -f $edition,$version,(Get-Date -Format 'yyyyMMdd-HHmmss')
        [IO.Directory]::Move($payload,(Join-Path $Destination $name))
        return $name
    } finally {
        Remove-Item -LiteralPath $stage -Force -Recurse
    }
}
$current = $null
if (Test-Path -LiteralPath $launcher) { $current = Read-Edition $launcher }
if ($Rollback) {
    if (!$current -or !(Test-Path -LiteralPath $previous)) { throw "No previous $edition build available" }
    $folder = Read-Edition $previous
} elseif ($PSCmdlet.ParameterSetName -eq "Install") {
    $folder = Install-Archive
} else {
    $messages = & (Join-Path $PSScriptRoot 'Publish-Spooner.ps1') -Destination $Destination -NativeOnly:$NativeOnly
    $messages | Write-Output
    $result = @($messages)[-1]
    if ($result -notlike 'Standalone dashboard ready in *') { throw 'Publish did not complete' }
    $folder = Split-Path -Leaf $result.Substring('Standalone dashboard ready in '.Length)
}
Test-Build (Join-Path $Destination $folder)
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
