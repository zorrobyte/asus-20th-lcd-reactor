<#
.SYNOPSIS
    Checks for and installs what Rog20 needs besides itself, using winget.

.DESCRIPTION
    PawnIO        required. The signed kernel driver LibreHardwareMonitor uses for sensors and fan control
                  (and the engine for the Memory Q-Fan on the board's EC). Without it the screens still work,
                  but most readings are empty and fan control can't run.
    PresentMon    optional. Intel's frame-time capture; game mode (FPS, 1% low, frame pacing) needs it.
    OpenRGB       optional, RGB only. The engine drives lights through an OpenRGB SDK server on 127.0.0.1:6742.
                  This installs upstream OpenRGB, which has no ROG Astral RTX 5090 Edition 20 support; the author
                  runs a fork as a Windows service (see the README).

    The Rog20 installer runs this after Finish with the boxes you ticked. Run it from the Start menu
    ("Rog20 prerequisites") without arguments to be asked about each missing one.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File Install-Prerequisites.ps1 -PawnIO -PresentMon -StartEngine
#>
param(
    [switch]$PawnIO,
    [switch]$PresentMon,
    [switch]$OpenRGB,
    [switch]$StartEngine,  # afterwards, start the engine's scheduled task (the installer passes this)
    [switch]$OpenControl   # afterwards, open Rog20 Control
)
$ErrorActionPreference = 'Continue'
$Host.UI.RawUI.WindowTitle = 'Rog20 prerequisites'
$interactive = -not ($PawnIO -or $PresentMon -or $OpenRGB -or $StartEngine -or $OpenControl)

function Test-PawnIO { Test-Path "$env:ProgramFiles\PawnIO\PawnIOLib.dll" }
function Test-PresentMon {
    # Where the engine looks (FrameStats.cs): winget's per-user links, then PATH.
    if (Test-Path "$env:LOCALAPPDATA\Microsoft\WinGet\Links\presentmon.exe") { return $true }
    return [bool](Get-Command presentmon.exe -ErrorAction SilentlyContinue)
}
function Test-OpenRgbService { [bool](Get-Service OpenRGB -ErrorAction SilentlyContinue) }
function Test-OpenRgb { (Test-OpenRgbService) -or (Test-Path "$env:ProgramFiles\OpenRGB\OpenRGB.exe") }

$items = @(
    [pscustomobject]@{ Name = 'PawnIO';     Id = 'namazso.PawnIO';           Want = [bool]$PawnIO;     Found = (Test-PawnIO);
                       What = 'required: sensors and fan control' },
    [pscustomobject]@{ Name = 'PresentMon'; Id = 'Intel.PresentMon.Console'; Want = [bool]$PresentMon; Found = (Test-PresentMon);
                       What = 'optional: game mode' },
    [pscustomobject]@{ Name = 'OpenRGB';    Id = 'OpenRGB.OpenRGB';          Want = [bool]$OpenRGB;    Found = (Test-OpenRgb);
                       What = 'optional: RGB (upstream build, no RTX 5090 Edition 20 support)' }
)

Write-Host ''
Write-Host 'Rog20 prerequisites' -ForegroundColor Yellow
foreach ($i in $items) {
    $state = if ($i.Found) { 'installed' } else { 'not found' }
    if ($i.Name -eq 'OpenRGB' -and (Test-OpenRgbService)) { $state = 'service installed' }
    Write-Host ('  {0,-11} {1,-18} {2}' -f $i.Name, $state, $i.What)
}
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
        Write-Host '  OpenRGB     https://openrgb.org'
    }
    else {
        foreach ($i in $todo) {
            Write-Host "Installing $($i.Name) ($($i.Id))..." -ForegroundColor Cyan
            # Each installer that needs admin asks through UAC itself.
            & $winget.Source install --id $i.Id --exact --source winget --accept-package-agreements --accept-source-agreements
            $ok = switch ($i.Name) { 'PawnIO' { Test-PawnIO } 'PresentMon' { Test-PresentMon } 'OpenRGB' { Test-OpenRgb } }
            if ($ok) { Write-Host "$($i.Name): installed" -ForegroundColor Green; $installed += $i.Name }
            else { Write-Host "$($i.Name): winget finished (exit code $LASTEXITCODE) but it isn't where Rog20 looks for it" -ForegroundColor Red }
        }
    }
}

if ($installed -contains 'OpenRGB') {
    Write-Host ''
    Write-Host 'OpenRGB: the engine needs its SDK server. In OpenRGB, open the SDK Server tab and start the server' -ForegroundColor Yellow
    Write-Host '(or run OpenRGB with --server --startminimized at logon). Then switch RGB on in Rog20 Control.'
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
