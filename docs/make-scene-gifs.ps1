# Renders README media for scenes with the engine's --preview-scene/--preview-anim (synthetic sensors, no
# screens or admin needed): a full-resolution PNG and an animated GIF (at half resolution, the size the
# screens are fed) for each target the scene supports. Godot scenes work too (their renderers start on the
# iGPU for the duration).
#   .\docs\make-scene-gifs.ps1 thermals power threads        # -> docs/scenes/<id>-gpu.png/.gif, <id>-aio.png/.gif
[CmdletBinding(PositionalBinding = $false)]
param([Parameter(Mandatory, ValueFromRemainingArguments)][string[]]$Ids, [double]$Seconds = 5)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$build = Join-Path $env:TEMP 'rog20-scene-media-build'
$work = Join-Path $env:TEMP 'rog20-scene-media'
$out = Join-Path $PSScriptRoot 'scenes'
New-Item -ItemType Directory -Force $out | Out-Null

# Build to a temp folder: the live engine may be running from the normal bin folder.
dotnet build "$repo\windows\Rog20Monitor" -c Release -o $build | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
$env:ROG20_DEMO = '1'; $env:ROG20_NO_HID = '1'; $env:ROG20_GODOT_PROJECTS = Join-Path $repo 'godot'

foreach ($id in $Ids) {
    $dir = Join-Path $work $id
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
    $log = & "$build\Rog20Monitor.exe" --preview-scene $id $dir --preview-anim $Seconds
    $resolves = ($log | Select-String 'resolves: gpu=(\S+) aio=(\S+)').Matches[0].Groups
    $supported = @{ gpu = $resolves[1].Value -eq $id; aio = $resolves[2].Value -eq $id }
    foreach ($target in 'gpu', 'aio') {
        $png = Join-Path $out "$id-$target.png"; $gif = Join-Path $out "$id-$target.gif"
        if (-not $supported[$target]) {
            # The other target only shows the monitor fallback: no media for it.
            Remove-Item $png, $gif -ErrorAction SilentlyContinue
            continue
        }
        Copy-Item (Join-Path $dir "$id-$target-2.5s.png") $png
        # Two-pass palette for clean gradients; 12 fps; half-res frames scaled down to keep the GIFs small
        # (busy scenes like the thread heat map change every pixel every frame).
        $frames = Join-Path $dir "$id-$target\%04d.png"
        & ffmpeg -v error -y -framerate 12 -i $frames -vf "scale=iw*0.5:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=3:diff_mode=rectangle" -loop 0 $gif
        "{0,-28} {1,7:N0} KB" -f (Split-Path $gif -Leaf), ((Get-Item $gif).Length / 1KB)
    }
}
