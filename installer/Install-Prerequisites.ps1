<#
.SYNOPSIS
    Checks for and installs what Rog20 needs besides itself, using winget.

.DESCRIPTION
    PawnIO        required. The signed kernel driver LibreHardwareMonitor uses for sensors and fan control
                  (and the engine for the Memory Q-Fan on the board's EC). Without it the screens still work,
                  but most readings are empty and fan control can't run.
    PresentMon    optional. Intel's frame-time capture; game mode (FPS, 1% low, frame pacing) needs it.
    OpenRGB is not a prerequisite any more: the Rog20 installer brings its own build (with ROG Astral RTX 5090 Edition 20
    support) as the service OpenRGB. This script only shows whether that service is there. After PawnIO is installed
    the service is restarted (one UAC prompt), so it finds the RAM and motherboard lights on the SMBus.

    The Rog20 installer runs this after Finish with the boxes you ticked. Run it from the Start menu
    ("Rog20 prerequisites") without arguments to be asked about each missing one.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File Install-Prerequisites.ps1 -PawnIO -PresentMon -StartEngine
#>
param(
    [switch]$PawnIO,
    [switch]$PresentMon,
    [switch]$StartEngine,  # afterwards, start the engine's scheduled task (the installer passes this)
    [switch]$OpenControl   # afterwards, open Rog20 Control
)
$ErrorActionPreference = 'Continue'
$Host.UI.RawUI.WindowTitle = 'Rog20 prerequisites'
$interactive = -not ($PawnIO -or $PresentMon -or $StartEngine -or $OpenControl)

function Test-PawnIO { Test-Path "$env:ProgramFiles\PawnIO\PawnIOLib.dll" }
function Test-PresentMon {
    # Where the engine looks (FrameStats.cs): winget's per-user links, then PATH.
    if (Test-Path "$env:LOCALAPPDATA\Microsoft\WinGet\Links\presentmon.exe") { return $true }
    return [bool](Get-Command presentmon.exe -ErrorAction SilentlyContinue)
}
function Get-OpenRgbService { Get-Service OpenRGB -ErrorAction SilentlyContinue }

$items = @(
    [pscustomobject]@{ Name = 'PawnIO';     Id = 'namazso.PawnIO';           Want = [bool]$PawnIO;     Found = (Test-PawnIO);
                       What = 'required: sensors and fan control' },
    [pscustomobject]@{ Name = 'PresentMon'; Id = 'Intel.PresentMon.Console'; Want = [bool]$PresentMon; Found = (Test-PresentMon);
                       What = 'optional: game mode' }
)

Write-Host ''
Write-Host 'Rog20 prerequisites' -ForegroundColor Yellow
foreach ($i in $items) {
    $state = if ($i.Found) { 'installed' } else { 'not found' }
    Write-Host ('  {0,-11} {1,-18} {2}' -f $i.Name, $state, $i.What)
}
$orgb = Get-OpenRgbService
$orgbState = if ($orgb) { "service $($orgb.Status.ToString().ToLower())" } else { 'no service' }
Write-Host ('  {0,-11} {1,-18} {2}' -f 'OpenRGB', $orgbState, 'built in: RGB (installed and repaired by the Rog20 installer)')
Write-Host ''

if ($interactive) {
    foreach ($i in $items | Where-Object { -not $_.Found }) {
        $answer = Read-Host "Install $($i.Name) ($($i.What)) with winget? [y/N]"
        $i.Want = $answer -match '^(y|yes)$'
    }
}

$todo = @($items | Where-Object { $_.Want -and -not $_.Found })
$installed = @()
if ($todo.Count -gt 0) {
    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
    if (-not $winget) {
        Write-Host 'winget was not found. Install "App Installer" from the Microsoft Store, or get these by hand:' -ForegroundColor Red
        Write-Host '  PawnIO      https://pawnio.eu'
        Write-Host '  PresentMon  https://github.com/GameTechDev/PresentMon/releases (the console build)'
    }
    else {
        foreach ($i in $todo) {
            Write-Host "Installing $($i.Name) ($($i.Id))..." -ForegroundColor Cyan
            # Each installer that needs admin asks through UAC itself.
            & $winget.Source install --id $i.Id --exact --source winget --accept-package-agreements --accept-source-agreements
            $ok = switch ($i.Name) { 'PawnIO' { Test-PawnIO } 'PresentMon' { Test-PresentMon } }
            if ($ok) { Write-Host "$($i.Name): installed" -ForegroundColor Green; $installed += $i.Name }
            else { Write-Host "$($i.Name): winget finished (exit code $LASTEXITCODE) but it isn't where Rog20 looks for it" -ForegroundColor Red }
        }
    }
}

if ($installed -contains 'PawnIO' -and (Get-OpenRgbService)) {
    # The service detected devices without the driver; restarting it finds the SMBus ones (RAM, motherboard).
    Write-Host 'Restarting the OpenRGB service so it uses PawnIO (UAC prompt)...'
    try {
        $p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -Wait -PassThru `
            -ArgumentList '-NoProfile -Command "Restart-Service OpenRGB -Force"'
        if ($p.ExitCode -eq 0) { Write-Host 'OpenRGB: restarted' -ForegroundColor Green }
        else { Write-Host "OpenRGB: restart failed ($($p.ExitCode)); restart the PC or the service later" -ForegroundColor Yellow }
    }
    catch { Write-Host 'OpenRGB: not restarted (UAC declined); it picks PawnIO up at the next boot' -ForegroundColor Yellow }
}

$engineRunning = [bool](Get-Process Rog20Monitor -ErrorAction SilentlyContinue)
if ($StartEngine) {
    if ($engineRunning) {
        Write-Host 'The engine is already running.'
    }
    else {
        Write-Host 'Starting the engine (scheduled task Rog20Monitor)...'
        schtasks.exe /Run /TN Rog20Monitor | Out-Null
        if ($LASTEXITCODE -ne 0) {
            # The task isn't there or this user may not run it: start the engine directly (UAC prompt).
            $engine = Join-Path $PSScriptRoot 'Engine\Rog20Monitor.exe'
            if (Test-Path $engine) { Start-Process $engine -ArgumentList '--background' -WorkingDirectory (Split-Path $engine) -Verb RunAs }
        }
    }
}
elseif ($engineRunning -and ($installed -contains 'PawnIO' -or $installed -contains 'PresentMon')) {
    Write-Host 'The engine was already running: restart it (Rog20 Control, Engine page) so it picks up the new driver/tools.' -ForegroundColor Yellow
}

if ($OpenControl) {
    $control = Join-Path $PSScriptRoot 'Rog20Control.exe'
    if (Test-Path $control) { Start-Process $control }
}

Write-Host ''
Read-Host 'Done. Press Enter to close'
