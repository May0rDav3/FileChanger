<#
.SYNOPSIS
  Builds, tests and publishes Dv3 FileChanger.
.DESCRIPTION
  Produces self-contained, single-file Windows x64 executables in .\dist:
    Dv3FileChanger.exe  - desktop application
    dv3fc.exe           - command-line tool
  Neither needs the .NET runtime on the target machine.
.PARAMETER SkipTests
  Do not run the unit tests first.
.PARAMETER Runtime
  Target runtime identifier (default win-x64; win-arm64 also works).
#>
param(
    [switch]$SkipTests,
    [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not $SkipTests) {
    Write-Host '== Running tests' -ForegroundColor Cyan
    dotnet test tests/Dv3.FileChanger.Tests -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}

$dist = Join-Path $PSScriptRoot 'dist'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }

$common = @('-c', $Configuration, '-r', $Runtime, '--self-contained', 'true',
            '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:EnableCompressionInSingleFile=true', '-p:DebugType=none', '-o', $dist)

Write-Host '== Publishing desktop application' -ForegroundColor Cyan
dotnet publish src/Dv3.FileChanger.App @common
if ($LASTEXITCODE -ne 0) { throw 'Publishing the application failed.' }

Write-Host '== Publishing command-line tool' -ForegroundColor Cyan
dotnet publish src/Dv3.FileChanger.Cli @common
if ($LASTEXITCODE -ne 0) { throw 'Publishing the CLI failed.' }

Copy-Item LICENSE.md, README.md $dist
Copy-Item samples (Join-Path $dist 'samples') -Recurse

Write-Host ''
Write-Host "Done. Output in $dist" -ForegroundColor Green
Get-ChildItem $dist -Filter *.exe | Format-Table Name, @{n='Size (MB)'; e={[math]::Round($_.Length / 1MB, 1)}}
