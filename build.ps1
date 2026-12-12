<#
.SYNOPSIS
    Builds Show All Batteries, runs the full End-to-End Performance Test Suite,
    and optionally publishes the single-file ReadyToRun executable.
#>
param(
    [string]$Configuration = "Release",
    [switch]$SkipPerfTests,
    [switch]$Publish
)

$ErrorActionPreference = "Stop"

# Locate .NET 10 SDK (supports both user-local and machine-wide installs)
$dotnetCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"),
    (Join-Path $env:ProgramFiles "dotnet\dotnet.exe"),
    "dotnet"
)

$dotnet = $null
foreach ($cand in $dotnetCandidates) {
    if ($cand -eq "dotnet" -or (Test-Path $cand)) {
        $sdks = & $cand --list-sdks 2>$null
        if ($sdks -match "^10\.") {
            $dotnet = $cand
            break
        }
    }
}

if (-not $dotnet) {
    throw "Could not find a .NET 10 SDK installation."
}

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$csproj = Join-Path $repoRoot "ShowAllBatteries.csproj"
$runPerfArg = if ($SkipPerfTests) { "false" } else { "true" }

Write-Host "Using .NET SDK: $dotnet" -ForegroundColor Cyan
Write-Host "Building ShowAllBatteries ($Configuration) with RunPerfTests=$runPerfArg ..." -ForegroundColor Cyan

& $dotnet build $csproj -c $Configuration -p:RunPerfTests=$runPerfArg
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

if ($Publish) {
    $publishDir = Join-Path $repoRoot "publish"
    Write-Host "Publishing self-contained ReadyToRun executable to $publishDir ..." -ForegroundColor Cyan
    & $dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:RunPerfTests=false -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
    Write-Host "Publish succeeded: $(Join-Path $publishDir 'ShowAllBatteries.exe')" -ForegroundColor Green
}
