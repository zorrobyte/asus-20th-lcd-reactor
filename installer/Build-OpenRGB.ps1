<#
.SYNOPSIS
    Builds the OpenRGB fork in openrgb\ and stages it, with its Qt runtime, for the installer.

.DESCRIPTION
    - Finds a Visual Studio (2022 or newer, Build Tools are enough) with the C++ x64 tools through vswhere, and loads
      its x64 build environment into this process. Stops with a clear error if there is none.
    - Uses Qt 6.8.3 msvc2022_64 (with qt5compat) and jom from the tools folder, fetching whichever is missing:
      Qt through aqtinstall (an `aqt` already on PATH, else `uv tool run`, else a private Python venv), jom from
      download.qt.io.
    - Shadow-builds openrgb\OpenRGB.pro with qmake + jom (incremental: a second run only rebuilds what changed) in
      installer\obj\openrgb-build, so the openrgb\ tree stays clean.
    - Runs windeployqt, adds the two Qt libraries it misses (Qt6Core5Compat, Qt6OpenGL) and the Visual C++ runtime
      DLLs app-locally (a fresh Windows has no VC++ redistributable), and copies the result to
      installer\obj\openrgb-dist, which is exactly what the MSI ships.

    Replaces rig\build-openrgb.bat from the fork's old rig-notes branch.

.PARAMETER ToolsDir
    Where Qt and jom live or are fetched to (default: .tools at the repository root; ROG20_TOOLS overrides it).

.PARAMETER QtVersion
    Qt version (default 6.8.3, the one OpenRGB's Windows CI uses).

.PARAMETER Jobs
    Parallel compile jobs for jom (default: all logical processors this process may use).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File installer\Build-OpenRGB.ps1
#>
param(
    [string]$ToolsDir = $(if ($env:ROG20_TOOLS) { $env:ROG20_TOOLS } else { Join-Path $PSScriptRoot '..\.tools' }),
    [string]$QtVersion = '6.8.3',
    [int]$Jobs = 0
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is many times slower with the progress bar on

$repo     = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$source   = Join-Path $repo 'openrgb'
$buildDir = Join-Path $PSScriptRoot 'obj\openrgb-build'
$distDir  = Join-Path $PSScriptRoot 'obj\openrgb-dist'
New-Item -ItemType Directory -Force $ToolsDir | Out-Null
$ToolsDir = (Resolve-Path $ToolsDir).Path
$qtRoot   = Join-Path $ToolsDir "Qt\$QtVersion\msvc2022_64"
$qtBin    = Join-Path $qtRoot 'bin'
$jomDir   = Join-Path $ToolsDir 'jom'

function Step($m) { Write-Host "== OpenRGB: $m" -ForegroundColor Cyan }
function Invoke-Checked([string]$what, [scriptblock]$cmd) {
    # Exit codes decide; qmake and friends print progress on stderr, which Windows PowerShell would otherwise turn
    # into errors when the output is redirected.
    $eap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $cmd } finally { $ErrorActionPreference = $eap }
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)" }
}

if (-not (Test-Path (Join-Path $source 'OpenRGB.pro'))) { throw "openrgb\OpenRGB.pro not found: is the openrgb subtree there?" }

#---------------------------------------------------------------------------------------------- Visual Studio
Step 'Visual Studio C++ tools'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsPath = $null
if (Test-Path $vswhere) {
    $vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath |
        Select-Object -First 1
}
if (-not $vsPath -or -not (Test-Path (Join-Path $vsPath 'VC\Auxiliary\Build\vcvarsall.bat'))) {
    throw @'
No Visual Studio with the C++ x64 build tools was found (vswhere). Install the free Build Tools:
  winget install Microsoft.VisualStudio.2022.BuildTools --override "--wait --quiet --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"
'@
}
Write-Host "   $vsPath"
# Load vcvarsall's x64 environment into this process. ProcessStartInfo keeps the quoting exactly as written, which
# PowerShell's own native-argument passing does not (it differs between 5.1 and 7).
$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvarsall.bat'
$env:PATH = "$(Split-Path $vswhere);$env:PATH"   # vcvarsall looks for vswhere.exe on PATH
$psi = New-Object System.Diagnostics.ProcessStartInfo 'cmd.exe'
$psi.Arguments = "/s /c `"`"$vcvars`" x64 >nul && set`""
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$p = [System.Diagnostics.Process]::Start($psi)
$envText = $p.StandardOutput.ReadToEnd()
$p.WaitForExit()
if ($p.ExitCode -ne 0) { throw "vcvarsall.bat x64 failed (exit code $($p.ExitCode))" }
foreach ($line in $envText -split "`r?`n") {
    if ($line -match '^([^=]+)=(.*)$') { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2] }
}
if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) { throw 'vcvarsall.bat ran but cl.exe is not on PATH' }

#---------------------------------------------------------------------------------------------- Qt and jom
if (-not (Test-Path (Join-Path $qtBin 'qmake.exe')) -or -not (Test-Path (Join-Path $qtBin 'Qt6Core5Compat.dll'))) {
    Step "Qt $QtVersion msvc2022_64 + qt5compat -> $ToolsDir\Qt (aqtinstall)"
    $aqtArgs = @('install-qt', 'windows', 'desktop', $QtVersion, 'win64_msvc2022_64', '-m', 'qt5compat', '--outputdir', (Join-Path $ToolsDir 'Qt'))
    Push-Location $ToolsDir   # aqt writes aqtinstall.log to the current folder
    try {
        if (Get-Command aqt -ErrorAction SilentlyContinue) {
            Invoke-Checked 'aqt install-qt' { & aqt @aqtArgs }
        }
        elseif (Get-Command uv -ErrorAction SilentlyContinue) {
            Invoke-Checked 'aqt install-qt (uv)' { & uv tool run --from aqtinstall aqt @aqtArgs }
        }
        else {
            $python = Get-Command python -ErrorAction SilentlyContinue
            if (-not $python) { throw "Qt $QtVersion is missing from $ToolsDir and neither aqt, uv nor Python is available to fetch it (winget install astral-sh.uv)" }
            $venv = Join-Path $ToolsDir 'aqt-venv'
            if (-not (Test-Path "$venv\Scripts\aqt.exe")) {
                Invoke-Checked 'python -m venv' { & $python.Source -m venv $venv }
                Invoke-Checked 'pip install aqtinstall' { & "$venv\Scripts\python.exe" -m pip install --quiet aqtinstall }
            }
            Invoke-Checked 'aqt install-qt' { & "$venv\Scripts\aqt.exe" @aqtArgs }
        }
    }
    finally { Pop-Location }
    if (-not (Test-Path (Join-Path $qtBin 'qmake.exe'))) { throw "aqtinstall finished but $qtBin\qmake.exe is missing" }
}
if (-not (Test-Path (Join-Path $jomDir 'jom.exe'))) {
    Step "jom -> $jomDir"
    New-Item -ItemType Directory -Force $jomDir | Out-Null
    Invoke-WebRequest 'https://download.qt.io/official_releases/jom/jom.zip' -OutFile (Join-Path $jomDir 'jom.zip') -UseBasicParsing
    Expand-Archive (Join-Path $jomDir 'jom.zip') -DestinationPath $jomDir -Force
}
$env:PATH = "$qtBin;$jomDir;$env:PATH"

#---------------------------------------------------------------------------------------------- build
Step "qmake + jom in $buildDir"
New-Item -ItemType Directory -Force $buildDir | Out-Null
if ($Jobs -le 0) {
    # Respect a CPU affinity the build was started with (e.g. pinned to some cores), not just the core count.
    $mask = [int64][System.Diagnostics.Process]::GetCurrentProcess().ProcessorAffinity
    $Jobs = 0
    for ($i = 0; $i -lt 64; $i++) { if ($mask -band ([int64]1 -shl $i)) { $Jobs++ } }
    if ($Jobs -le 0) { $Jobs = [Environment]::ProcessorCount }
}
Push-Location $buildDir
try {
    Invoke-Checked 'qmake' { & qmake.exe (Join-Path $source 'OpenRGB.pro') 'CONFIG-=debug_and_release' 'CONFIG+=release' }
    Invoke-Checked 'jom' { & jom.exe -j $Jobs }
}
finally { Pop-Location }
$exe = Join-Path $buildDir 'release\OpenRGB.exe'
if (-not (Test-Path $exe)) { throw "the build finished but $exe is missing" }

#---------------------------------------------------------------------------------------------- stage
Step "stage -> $distDir"
if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
New-Item -ItemType Directory -Force $distDir | Out-Null
# The release folder holds the exe and the libraries/PawnIO modules OpenRGB.pro copies next to it; nothing else.
Get-ChildItem (Join-Path $buildDir 'release') -File |
    Where-Object { $_.Extension -in '.exe', '.dll', '.bin' } |
    Copy-Item -Destination $distDir
Invoke-Checked 'windeployqt' {
    & windeployqt.exe --no-patchqt --no-quick-import --no-translations --no-system-d3d-compiler --no-compiler-runtime `
        --no-opengl-sw --no-network (Join-Path $distDir 'OpenRGB.exe')
}
# windeployqt misses these two (Qt5Compat through the Qt6Core5Compat module, OpenGL through the GUI).
Copy-Item (Join-Path $qtBin 'Qt6Core5Compat.dll'), (Join-Path $qtBin 'Qt6OpenGL.dll') $distDir -Force
# Visual C++ runtime, app-local (allowed by the VC++ redistributable terms), newest MSVC redist folder.
$crt = Get-ChildItem (Join-Path $vsPath 'VC\Redist\MSVC') -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' } | Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Get-ChildItem (Join-Path $_.FullName 'x64') -Directory -Filter 'Microsoft.VC*.CRT' -ErrorAction SilentlyContinue } |
    Select-Object -First 1
if (-not $crt) { throw "no Visual C++ runtime found under $vsPath\VC\Redist\MSVC\<version>\x64\Microsoft.VC*.CRT" }
Copy-Item (Join-Path $crt.FullName '*.dll') $distDir -Force

$required = 'OpenRGB.exe', 'Qt6Core.dll', 'Qt6Gui.dll', 'Qt6Widgets.dll', 'Qt6Core5Compat.dll', 'platforms\qwindows.dll',
            'hidapi-hotplug.dll', 'libusb-1.0.dll', 'PawnIOLib.dll', 'SmbusPIIX4.bin', 'vcruntime140.dll', 'msvcp140.dll'
$missing = @($required | Where-Object { -not (Test-Path (Join-Path $distDir $_)) })
if ($missing.Count) { throw "staged OpenRGB is missing: $($missing -join ', ')" }
$size = (Get-ChildItem $distDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
'OpenRGB staged in {0} ({1:N1} MB, {2} files)' -f $distDir, $size, (Get-ChildItem $distDir -Recurse -File).Count
