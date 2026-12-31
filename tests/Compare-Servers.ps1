param([ValidateSet("Debug", "Release")][string]$Configuration = "Release")

$ErrorActionPreference = 'Stop'
$previousHost = $env:SPOONER_ACCEPTANCE_HOST
$previousLegacy = $env:SPOONER_LEGACY_ROOT
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    dotnet build SpoonerSystems.slnx -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }

    $env:SPOONER_ACCEPTANCE_HOST = $null
    $env:SPOONER_LEGACY_ROOT = (Get-Location).Path
    Write-Host "Testing the bundled Python server"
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
}
