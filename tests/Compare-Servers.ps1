param([ValidateSet("Debug", "Release")][string]$Configuration = "Release")

$ErrorActionPreference = 'Stop'
$previousHost = $env:SPOONER_ACCEPTANCE_HOST
$previousLegacy = $env:SPOONER_LEGACY_ROOT
$baseline = '89f1144c85f7047490285ed99a77eb872974d0de'
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$folder = 'SpoonerBaseline-' + [guid]::NewGuid().ToString('N')
$scratch = Join-Path $temp $folder
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    dotnet build SpoonerSystems.slnx -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }

    # Pin the checkpoint so a moved tag cannot substitute another executable.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $workspace = New-Item -ItemType Directory -Path $scratch
    $archive = Join-Path $scratch 'baseline.zip'
    git archive --format=zip -o $archive $baseline -- runtime/python server tests/SpoonerSystems.Acceptance/legacy_host.py tests/SpoonerSystems.Acceptance/performance_fixture.py
    if ($LASTEXITCODE) { throw 'The 0.2.11 checkpoint is unavailable. Restore the private repository history to run comparisons.' }
    $root = Join-Path $scratch 'original'
    [IO.Compression.ZipFile]::ExtractToDirectory($archive,$root)
    $env:SPOONER_ACCEPTANCE_HOST = $null
    $env:SPOONER_LEGACY_ROOT = $root
    Write-Host "Testing the archived 0.2.11 Python server"
    dotnet test tests/SpoonerSystems.Acceptance -c $Configuration --no-build
    $legacy = $LASTEXITCODE

    $env:SPOONER_LEGACY_ROOT = $null
    Write-Host "Testing the C# server"
    dotnet test tests/SpoonerSystems.Acceptance -c $Configuration --no-build
    if ($legacy -ne 0 -or $LASTEXITCODE -ne 0) { throw "One or both server suites failed" }
}
finally {
    $env:SPOONER_ACCEPTANCE_HOST = $previousHost
    $env:SPOONER_LEGACY_ROOT = $previousLegacy
    Pop-Location
    if ($workspace -and (Resolve-Path -LiteralPath $scratch).Path -eq [IO.Path]::Combine($temp,$folder) -and
        -not (Get-Item -LiteralPath $scratch).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
