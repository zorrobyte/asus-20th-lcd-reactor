<#
.SYNOPSIS
    Builds everything and packs it into one installer: Rog20Setup-<version>-x64.msi.

.DESCRIPTION
    1. OpenRGB from openrgb\ (Build-OpenRGB.ps1): needs Visual Studio 2022 or newer with the C++ x64 tools (the free
       Build Tools are enough); Qt 6.8.3 and jom are fetched into the tools folder the first time.
    2. Both .NET apps, published self-contained for win-x64 (the target PC needs no .NET runtime), and the MSI with the
       WiX Toolset v6 (from NuGet, as an MSBuild SDK): needs the .NET 10 SDK.

    Step 2 alone is  dotnet build installer\Rog20.Installer.wixproj -c Release -p:ProductVersion=<version>
    once OpenRGB is staged in installer\obj\openrgb-dist.

.PARAMETER Version
    Product version, three or four numbers (default 0.1.0). Windows Installer compares the first three.

.PARAMETER Out
    Folder the MSI is copied to (default: artifacts\ at the repository root).

.PARAMETER ToolsDir
    Where Qt and jom live or are fetched to (default: .tools at the repository root; ROG20_TOOLS overrides it).

.PARAMETER SkipOpenRGB
    Reuse the OpenRGB already staged in installer\obj\openrgb-dist instead of building it (faster; for installer-only
    changes).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Version 1.2.0
#>
param(
    [string]$Version = '0.1.0',
    [string]$Out = (Join-Path $PSScriptRoot '..\artifacts'),
    [string]$ToolsDir = $(if ($env:ROG20_TOOLS) { $env:ROG20_TOOLS } else { Join-Path $PSScriptRoot '..\.tools' }),
    [switch]$SkipOpenRGB
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw "Version must look like 1.2.3 (got '$Version')" }

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'The .NET 10 SDK is needed: winget install Microsoft.DotNet.SDK.10' }

$staged = Join-Path $PSScriptRoot 'obj\openrgb-dist\OpenRGB.exe'
if ($SkipOpenRGB -and (Test-Path $staged)) {
    Write-Host "== OpenRGB: reusing $(Split-Path $staged)" -ForegroundColor Cyan
}
else {
    & (Join-Path $PSScriptRoot 'Build-OpenRGB.ps1') -ToolsDir $ToolsDir
    if (-not $?) { throw 'the OpenRGB build failed' }
}

Write-Host '== apps + MSI' -ForegroundColor Cyan
$project = Join-Path $PSScriptRoot 'Rog20.Installer.wixproj'
# --no-incremental: WiX's link step doesn't see a version change as a reason to relink, so a second version built
# after a first would otherwise find no MSI.
& dotnet build $project -c Release "-p:ProductVersion=$Version" -nologo --no-incremental
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$msi = Join-Path $PSScriptRoot "bin\x64\Release\Rog20Setup-$Version-x64.msi"
if (-not (Test-Path $msi)) { throw "expected $msi" }
New-Item -ItemType Directory -Force $Out | Out-Null
Copy-Item $msi $Out -Force
$copied = Join-Path (Resolve-Path $Out) (Split-Path $msi -Leaf)
'{0} ({1:N1} MB)' -f $copied, ((Get-Item $copied).Length / 1MB)
