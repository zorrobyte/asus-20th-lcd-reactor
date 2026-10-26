<#
.SYNOPSIS
    Copies this machine's live OpenRGB profiles and Rog20 settings back into rig\, so the next installer build
    restores exactly what is set up now. Commit and push afterwards.

.DESCRIPTION
    OpenRGB profiles  from the OpenRGB service's service_config\profiles: the installed one
                      (Program Files\Rog20\OpenRGB), else an older standalone install (Program Files\OpenRGB).
    Rog20 settings    settings.json and pins.json from %AppData%\Rog20Monitor.

    The MSI ships rig\profiles\*.json as OpenRGB profiles (rig-green becomes the startup and resume profile) and, with
    "Use this rig's settings" ticked, rig\config\rog20\*.json as the first settings of a user who has none.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File rig\sync-from-system.ps1
#>
$ErrorActionPreference = 'Stop'
$rig = $PSScriptRoot

$installDir = (Get-ItemProperty HKLM:\SOFTWARE\Rog20 -Name InstallDir -ErrorAction SilentlyContinue).InstallDir
$candidates = @()
if ($installDir) { $candidates += Join-Path $installDir 'OpenRGB\service_config\profiles' }
$candidates += "$env:ProgramFiles\Rog20\OpenRGB\service_config\profiles", "$env:ProgramFiles\OpenRGB\service_config\profiles"
$profiles = $candidates | Where-Object { Test-Path (Join-Path $_ '*.json') } | Select-Object -First 1

New-Item -ItemType Directory -Force "$rig\profiles", "$rig\config\rog20" | Out-Null
if ($profiles) {
    Copy-Item (Join-Path $profiles '*.json') "$rig\profiles\" -Force
    "OpenRGB profiles from $profiles"
}
else { Write-Warning "no OpenRGB service profiles found (looked in: $($candidates -join '; '))" }

foreach ($f in 'settings.json', 'pins.json') {
    $src = Join-Path $env:APPDATA "Rog20Monitor\$f"
    if (Test-Path $src) { Copy-Item $src "$rig\config\rog20\" -Force; "Rog20 $f from $src" }
}
git -C $rig status --short -- .
