# Builds Rog20Native with the Android SDK's own tools (no Gradle): aapt2 link, javac, d8, zipalign, apksigner.
# Output: build\Rog20Screen.apk, signed with the same Xamarin debug key as the old .NET app so it can take over
# that app's registration on the screens. d8 and apksigner run from their jars (the SDK's wrappers for them are .bat files).
$ErrorActionPreference = 'Stop'
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { "$env:USERPROFILE\Android\sdk" }
$bt = "$sdk\build-tools\36.0.0"
$jar = "$sdk\platforms\android-36\android.jar"
$jdk = 'C:\Program Files\Eclipse Adoptium\jdk-21.0.12.101-hotspot'
$keystore = "$env:LOCALAPPDATA\Xamarin\Mono for Android\debug.keystore"
$out = "$PSScriptRoot\build"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force "$out\classes" | Out-Null

function Run($exe, [string[]]$a) { & $exe @a; if ($LASTEXITCODE -ne 0) { throw "$exe failed ($LASTEXITCODE)" } }

# The same Barlow fonts the PC renderer embeds, as assets.
New-Item -ItemType Directory -Force "$out\assets" | Out-Null
Copy-Item "$PSScriptRoot\..\..\shared\Rog20.Core\Fonts\*.ttf" "$out\assets\"
Run "$bt\aapt2.exe" @('link', '-o', "$out\base.apk", '-I', $jar, '--manifest', "$PSScriptRoot\AndroidManifest.xml", '-A', "$out\assets")
$sources = Get-ChildItem "$PSScriptRoot\src" -Recurse -Filter *.java | ForEach-Object FullName
Run "$jdk\bin\javac.exe" (@('--release', '11', '-classpath', $jar, '-d', "$out\classes") + $sources)
$classes = Get-ChildItem "$out\classes" -Recurse -Filter *.class | ForEach-Object FullName
$env:JAVA_HOME = $jdk
Run "$jdk\bin\java.exe" (@('-cp', "$bt\lib\d8.jar", 'com.android.tools.r8.D8', '--release', '--min-api', '26', '--lib', $jar, '--output', $out) + $classes)

Copy-Item "$out\base.apk" "$out\unaligned.apk"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open("$out\unaligned.apk", 'Update')
[void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$out\classes.dex", 'classes.dex')
$zip.Dispose()
Run "$bt\zipalign.exe" @('-f', '-p', '4', "$out\unaligned.apk", "$out\aligned.apk")
Run "$jdk\bin\java.exe" @('-jar', "$bt\lib\apksigner.jar", 'sign', '--ks', $keystore, '--ks-pass', 'pass:android', '--ks-key-alias', 'androiddebugkey',
    '--key-pass', 'pass:android', '--out', "$out\Rog20Screen.apk", "$out\aligned.apk")
Run "$jdk\bin\java.exe" @('-jar', "$bt\lib\apksigner.jar", 'verify', "$out\Rog20Screen.apk")
"built $out\Rog20Screen.apk ($((Get-Item "$out\Rog20Screen.apk").Length) bytes)"
