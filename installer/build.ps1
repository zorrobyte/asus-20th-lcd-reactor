<#
.SYNOPSIS
    Builds the Rog20 installer: Rog20Setup-<version>-x64.msi.

.DESCRIPTION
    Needs only the .NET 10 SDK; the WiX Toolset comes from NuGet as an MSBuild SDK. Both apps are published
    self-contained for win-x64, so the target PC needs no .NET runtime.

    Equivalent to:  dotnet build installer\Rog20.Installer.wixproj -c Release -p:ProductVersion=<version>

.PARAMETER Version
    Product version, three or four numbers (default 0.1.0). Windows Installer compares the first three.

.PARAMETER Out
    Folder the MSI is copied to (default: artifacts\ at the repository root).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Version 1.2.0
#>
param(
    [string]$Version = '0.1.0',
    [string]$Out = (Join-Path $PSScriptRoot '..\artifacts')
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw "Version must look like 1.2.3 (got '$Version')" }

$project = Join-Path $PSScriptRoot 'Rog20.Installer.wixproj'
& dotnet build $project -c Release "-p:ProductVersion=$Version" -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$msi = Join-Path $PSScriptRoot "bin\x64\Release\Rog20Setup-$Version-x64.msi"
if (-not (Test-Path $msi)) { throw "expected $msi" }
New-Item -ItemType Directory -Force $Out | Out-Null
Copy-Item $msi $Out -Force
$copied = Join-Path (Resolve-Path $Out) (Split-Path $msi -Leaf)
'{0} ({1:N1} MB)' -f $copied, ((Get-Item $copied).Length / 1MB)
