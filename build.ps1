#requires -Version 5.1
<#
.SYNOPSIS
  Restore, build and test ClientTune.
.DESCRIPTION
  Runs on Windows PowerShell 5.1+ or PowerShell 7 with the .NET SDK installed.
  Tests use a repository-local TMP/TEMP folder so they also work on machines where the
  default user temp directory is not writable for the test host.
.PARAMETER Configuration
  Build configuration. Default: Release.
.PARAMETER SkipTests
  Only restore/build, skip the xUnit test run.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\build.ps1
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$solution = Join-Path $root 'ClientTune.slnx'
$testProject = Join-Path $root 'tests\ClientTune.Tests\ClientTune.Tests.csproj'
$tempDir = Join-Path $root '.tmptest'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet SDK was not found on PATH. Install the .NET 8 SDK (or a newer SDK with net8.0 targeting packs).' }
Write-Host '== dotnet --info (summary) =='
& dotnet --version
if ($LASTEXITCODE -ne 0) { throw 'dotnet --version failed.' }

Write-Host '== build =='
& dotnet build $solution -c $Configuration -v minimal
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }

if (-not $SkipTests) {
    Write-Host '== test =='
    New-Item -ItemType Directory -Force -Path $tempDir | Out-Null
    $oldTmp = $env:TMP; $oldTemp = $env:TEMP
    try {
        $env:TMP = $tempDir; $env:TEMP = $tempDir
        & dotnet test $testProject -c $Configuration --no-build --logger 'console;verbosity=minimal'
        $testExit = $LASTEXITCODE
    } finally {
        $env:TMP = $oldTmp; $env:TEMP = $oldTemp
    }
    if ($testExit -ne 0) { throw "dotnet test failed with exit code $testExit." }
}
Write-Host ''
Write-Host "Build complete ($Configuration). GUI/CLI executable: src\ClientTune.App\bin\$Configuration\net8.0-windows\ClientTune.exe"

