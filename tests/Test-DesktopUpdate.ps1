# Exercise package installation without running any desktop binaries.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
$updater = Join-Path (Split-Path $PSScriptRoot) 'Update-Spooner.ps1'
$dest = Join-Path $root 'install'
$build = Join-Path $root 'build'
$launcher = Join-Path $dest 'Start Spooner-Native.cmd'
function Install-TestPackage([string]$version) {
    $zip = Join-Path $root "$version.zip"
    Set-Content -LiteralPath (Join-Path $build 'VERSION') -Value $version -Encoding ASCII
    [IO.Compression.ZipFile]::CreateFromDirectory($build,$zip)
    & $updater -Package $zip -Sha256 (Get-FileHash $zip).Hash -Destination $dest -NativeOnly
}
function Expect-Failure([scriptblock]$Action, [string]$Expected) {
    try { & $Action } catch { if ($_.Exception.Message -like $Expected) { return }; throw }
    throw "Expected $Expected"
}
try {
    New-Item -ItemType Directory -Path (Join-Path $build 'resources/tables') -Force | Out-Null
    foreach ($file in 'SpoonerSystems.Desktop.exe','SpoonerSystems.Desktop.dll','SpoonerSystems.Server.dll','coreclr.dll','resources/tables/hangar_data.json') {
        New-Item -ItemType File -Path (Join-Path $build $file) | Out-Null
    }
    Install-TestPackage '1.0.0'
    $initial = [IO.File]::ReadAllText($launcher)
    $zip = Join-Path $root '1.0.0.zip'
    Expect-Failure { & $updater -Package $zip -Sha256 ('0'*64) -Destination $dest -NativeOnly } 'Package checksum mismatch'
    Expect-Failure { & $updater -Package $zip -Sha256 (Get-FileHash $zip).Hash -Destination $dest } 'Incorrect package edition'
    if ($initial -ne [IO.File]::ReadAllText($launcher)) { throw 'Failed update changed the launcher' }
    Install-TestPackage '1.0.1'
    if ([IO.File]::ReadAllText($launcher) -notlike '*1.0.1-win*') { throw 'Update failed' }
    & $updater -Destination $dest -NativeOnly -Rollback
    if ($initial -ne [IO.File]::ReadAllText($launcher)) { throw 'Rollback failed' }
    # Test the HTTPS selection without making a network request.
    function Invoke-WebRequest {
        param([switch]$UseBasicParsing, [string]$Uri, [string]$OutFile, [int]$MaximumRedirection)
        if ($Uri -ne 'https://updates.invalid/release.zip' -or $MaximumRedirection -ne 0) { throw 'Unexpected download request' }
        Copy-Item -LiteralPath (Join-Path $root '1.0.0.zip') -Destination $OutFile
    }
    $remote = Join-Path $root 'download'
    & $updater -Package 'https://updates.invalid/release.zip' -Sha256 (Get-FileHash $zip).Hash -Destination $remote -NativeOnly
    if (!(Test-Path -LiteralPath (Join-Path $remote 'Start Spooner-Native.cmd'))) { throw 'Missing download launcher' }
    Remove-Item -LiteralPath (Join-Path $build 'coreclr.dll')
    Expect-Failure { Install-TestPackage '1.0.2' } 'Incomplete package: coreclr.dll'
    if ($initial -ne [IO.File]::ReadAllText($launcher)) { throw 'Incomplete package changed the launcher' }
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Force -Recurse }
}
