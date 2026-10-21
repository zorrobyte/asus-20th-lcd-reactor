<#
  Launches the renderer, then samples for -Seconds:
   - CPU % of the Godot process (normalised to the whole machine and as "% of one core")
   - 3D-engine utilisation per GPU adapter LUID for that PID (\GPU Engine(pid_X_*engtype_3D)\Utilization Percentage)
  and prints the renderer's own SUMMARY line (fps, readback, encode).
  Example: .\tools\measure.ps1 -SceneArgs '--size=2240x2160','--fps=0'
#>
param([int]$GpuIndex = 1, [int]$Seconds = 15, [string[]]$SceneArgs = @())
$godot = (Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\GodotEngine.GodotEngine*\Godot_v4*_console.exe" | Select-Object -First 1).FullName
$proj = Split-Path $PSScriptRoot -Parent
$log = Join-Path $env:TEMP ("coolant_measure_{0}.log" -f $PID)
$bench = $Seconds + 8
$argList = @('--path', "`"$proj`"", '--gpu-index', $GpuIndex, '--', '--no-stream', "--bench=$bench") + $SceneArgs
$p = Start-Process -FilePath $godot -ArgumentList $argList -PassThru -WindowStyle Minimized -RedirectStandardOutput $log
Start-Sleep -Seconds 4   # warm-up (shader compile etc.)
# the *_console.exe is a thin wrapper that launches the real Godot exe as a child process
$child = Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)" | Where-Object { $_.Name -like 'Godot*' } | Select-Object -First 1
$wrapper = $p
if ($child) { $p = Get-Process -Id $child.ProcessId }
"measuring pid $($p.Id) ($($p.ProcessName))"

# Map adapter LUIDs -> names using dedicated memory size (iGPU has a small carve-out)
$luidNames = @{}
foreach ($s in (Get-Counter '\GPU Adapter Memory(*)\Dedicated Usage').CounterSamples) {
    if ($s.InstanceName -match '(luid_0x[0-9a-f]+_0x[0-9a-f]+)') { $luidNames[$matches[1]] = $s.CookedValue }
}

$cores = [Environment]::ProcessorCount
$cpu0 = (Get-Process -Id $p.Id).TotalProcessorTime
$sw = [Diagnostics.Stopwatch]::StartNew()
$gpu = @{}
$n = 0
while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
    $samples = (Get-Counter "\GPU Engine(pid_$($p.Id)_*)\Utilization Percentage" -ErrorAction SilentlyContinue).CounterSamples
    $agg = @{}
    foreach ($s in $samples) {
        if ($s.InstanceName -match '(luid_0x[0-9a-f]+_0x[0-9a-f]+)_phys_\d+_eng_\d+_engtype_(.*)$') {
            $k = "$($matches[1]) $($matches[2])"
            $agg[$k] = [double]($agg[$k]) + $s.CookedValue
        }
    }
    foreach ($k in $agg.Keys) { $gpu[$k] = [double]($gpu[$k]) + $agg[$k] }
    $n++
}
$cpu1 = (Get-Process -Id $p.Id).TotalProcessorTime
$el = $sw.Elapsed.TotalSeconds
$wrapper.WaitForExit(30000) | Out-Null
"CPU: {0:N1}% of machine ({1} logical) = {2:N0}% of one core" -f ((($cpu1 - $cpu0).TotalSeconds / $el / $cores) * 100), $cores, ((($cpu1 - $cpu0).TotalSeconds / $el) * 100)
"GPU engine utilisation for pid $($p.Id) (avg over $n samples):"
foreach ($k in ($gpu.Keys | Sort-Object)) {
    $l = $k.Split(' ')[0]
    "  {0,-40} {1,6:N1}%   (adapter dedicated mem in use: {2:N0} MB)" -f $k, ($gpu[$k] / $n), ($luidNames[$l] / 1MB)
}
Get-Content $log | Select-String 'Using Device|adapter:|SUMMARY'
