<#
  Runs the coolant-loop renderer on the AMD Radeon iGPU (never the RTX 5090).
  Usage:  .\run.ps1                       # 1120x1080, 23 fps cap, demo until JSON arrives on :47031
          .\run.ps1 -GpuIndex 1 -- --size=2240x2160 --fps=0 --bench=20
  Everything after the script params is passed to the scene (see header of main.gd).
  main.gd refuses to render (exit 2) if the selected adapter is not AMD/Radeon.
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [int]$GpuIndex = 1,                  # Vulkan device #1 = "AMD Radeon(TM) Graphics" on this PC
    [string]$Driver = "vulkan",
    [string]$Godot = "",
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$SceneArgs
)
if (-not $Godot) {
    $Godot = (Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\GodotEngine.GodotEngine*\Godot_v4*_console.exe" | Select-Object -First 1).FullName
}
$proj = $PSScriptRoot
$SceneArgs = @($SceneArgs | Where-Object { $_ -ne '--' })
& $Godot --path $proj --rendering-driver $Driver --gpu-index $GpuIndex -- @SceneArgs
exit $LASTEXITCODE
