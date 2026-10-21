# Installs the Rog20 ADB watchdog on one screen that already has the screen app (android/README.md), then
# reboots it once so init picks up the new rule. See watchdog.sh for what it does and install.sh for exactly
# what changes on the screen.
#   .\install-watchdog.ps1 -Serial TC26051100102975 [-BackupDir F:\ROG-Edition-20\05-Device-Backups]
param([Parameter(Mandatory)][string]$Serial, [string]$BackupDir = 'F:\ROG-Edition-20\05-Device-Backups')
$ErrorActionPreference = 'Stop'
$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')

# adb on this screen; throws if adb fails. (Named so it can't shadow adb.exe: PowerShell names ignore case.)
function Invoke-ScreenAdb { & adb.exe -s $Serial @args; if ($LASTEXITCODE -ne 0) { throw "adb $args failed" } }

if ((& adb.exe -s $Serial get-state) -ne 'device') { throw "screen $Serial is not on adb" }

# Keep a copy of the stock gallery that install.sh removes (it is also in the full product.img backups).
$keep = Join-Path $BackupDir "$Serial\product-app-Gallery2"
if ((Invoke-ScreenAdb shell "[ -d /product/app/Gallery2 ] && echo yes || echo no").Trim() -eq 'yes' -and -not (Test-Path $keep)) {
    New-Item -ItemType Directory -Force (Split-Path $keep) | Out-Null
    Invoke-ScreenAdb pull /product/app/Gallery2 $keep | Out-Null
    "backed up /product/app/Gallery2 -> $keep"
}

# Push with LF line endings whatever git checked out.
$tmp = Join-Path $env:TEMP "rog20wd-$Serial"
New-Item -ItemType Directory -Force $tmp | Out-Null
foreach ($f in 'watchdog.sh', 'rog20.rc', 'install.sh') {
    [IO.File]::WriteAllText("$tmp\$f", ((Get-Content -Raw "$PSScriptRoot\$f") -replace "`r`n", "`n"))
    Invoke-ScreenAdb push "$tmp\$f" "/data/local/tmp/$f" | Out-Null
}
Invoke-ScreenAdb shell sh /data/local/tmp/install.sh

"rebooting $Serial so init loads /product/etc/init/rog20.rc"
Invoke-ScreenAdb reboot
$ErrorActionPreference = 'Continue' # adb complains while the screen is down; that's expected
$t0 = Get-Date
do { Start-Sleep 5 } until ("$(cmd /c "adb -s $Serial shell getprop sys.boot_completed 2>nul")".Trim() -eq '1' -or ((Get-Date) - $t0).TotalSeconds -gt 180)
Start-Sleep 5
"watchdog service: $(& adb.exe -s $Serial shell getprop init.svc.rog20wd)"
& adb.exe -s $Serial logcat -d -s Rog20wd
