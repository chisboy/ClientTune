#requires -Version 5.1
<#
.SYNOPSIS
  Publish a self-contained single-file win-x64 build of ClientTune.
.DESCRIPTION
  Output: artifacts\publish\win-x64\ClientTune.exe (GUI + CLI in one file).
  WPF is not trim-compatible, so PublishTrimmed is intentionally not enabled.
  The single-file bundle extracts native libraries to %TEMP%\.net\<app> on first launch;
  if TEMP is read-only set DOTNET_BUNDLE_EXTRACT_BASE_DIR to a writable folder.
.PARAMETER Runtime
  Runtime identifier. Default: win-x64.
.PARAMETER Output
  Output directory. Default: artifacts\publish\<Runtime>.
.PARAMETER ReadyToRun
  Optional AOT pre-compilation for faster startup (larger download, slower publish).
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\publish.ps1
  powershell -ExecutionPolicy Bypass -File .\publish.ps1 -ReadyToRun
#>
[CmdletBinding()]
param(
    [string]$Runtime = 'win-x64',
    [string]$Output = '',
    [switch]$ReadyToRun
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\ClientTune.App\ClientTune.App.csproj'
if ([string]::IsNullOrWhiteSpace($Output)) { $Output = Join-Path $root "artifacts\publish\$Runtime" }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet SDK was not found on PATH.' }

$argsList = @(
    'publish', $project, '-c', 'Release', '-r', $Runtime,
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:DebugType=None', '-p:DebugSymbols=false',
    '-o', $Output
)
if ($ReadyToRun) { $argsList += '-p:PublishReadyToRun=true' }
Write-Host "Publishing $Runtime -> $Output"
& dotnet @argsList
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
$exe = Join-Path $Output 'ClientTune.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Published executable not found: $exe" }
$sizeMb = [math]::Round((Get-Item -LiteralPath $exe).Length / 1MB, 1)
Write-Host "Published: $exe ($sizeMb MB self-contained single file)"
Write-Host 'Smoke check: & "' + $exe + '" --version'

