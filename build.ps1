<#
.SYNOPSIS
  Builds, tests and publishes Dv3 FileChanger.
.DESCRIPTION
  Produces self-contained, single-file executables in .\dist. For Windows:
    Dv3FileChanger.exe  - desktop application
    dv3fc.exe           - command-line tool
  For Linux and macOS runtimes only the command-line tool is built (dist/dv3fc), because the
  desktop application uses WPF, which is Windows-only. Nothing needs the .NET runtime installed.
  Works from Windows PowerShell or PowerShell 7 (pwsh) on Linux and macOS.
.PARAMETER SkipTests
  Do not run the unit tests first.
.PARAMETER Runtime
  Target runtime identifier (default win-x64). Also: win-arm64, linux-x64, linux-arm64,
  linux-musl-x64 (Alpine), osx-arm64, osx-x64.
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

if ($Runtime -like 'win-*') {
    Write-Host '== Publishing desktop application' -ForegroundColor Cyan
    dotnet publish src/Dv3.FileChanger.App @common
    if ($LASTEXITCODE -ne 0) { throw 'Publishing the application failed.' }
} else {
    Write-Host "== Skipping the desktop application (Windows-only) for $Runtime" -ForegroundColor DarkGray
}

Write-Host '== Publishing command-line tool' -ForegroundColor Cyan
dotnet publish src/Dv3.FileChanger.Cli @common
if ($LASTEXITCODE -ne 0) { throw 'Publishing the CLI failed.' }

Copy-Item LICENSE.md, README.md $dist
Copy-Item samples (Join-Path $dist 'samples') -Recurse

Write-Host ''
Write-Host "Done. Output in $dist" -ForegroundColor Green
Get-ChildItem $dist -File | Where-Object { $_.Name -in 'Dv3FileChanger.exe', 'dv3fc.exe', 'dv3fc' } |
    Format-Table Name, @{n='Size (MB)'; e={[math]::Round($_.Length / 1MB, 1)}}
