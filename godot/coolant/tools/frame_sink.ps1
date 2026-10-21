<#
  Minimal test listener for the renderer's output stream on 127.0.0.1:47030.
  Frame record (little-endian), sent for screen 0 (top) then 1 (bottom) every frame:
    'RJF1' (4 bytes) | u8 screen | u32 frame number | u32 jpeg length | jpeg bytes
  Prints fps and optionally dumps the latest JPEG of each screen to -DumpDir.
#>
param([int]$Port = 47030, [double]$Seconds = 15, [string]$DumpDir = "")
$l = [System.Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $Port)
$l.Start()
Write-Host "listening on $Port ..."
$cl = $l.AcceptTcpClient()
$s = $cl.GetStream()
$r = New-Object System.IO.BinaryReader($s)
$sw = [Diagnostics.Stopwatch]::StartNew()
$n = 0; $bytes = 0
while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
    $magic = [Text.Encoding]::ASCII.GetString($r.ReadBytes(4))
    if ($magic -ne 'RJF1') { throw "bad magic '$magic'" }
    $screen = $r.ReadByte(); $fno = $r.ReadUInt32(); $len = $r.ReadUInt32()
    $jpg = $r.ReadBytes([int]$len)
    $n++; $bytes += $len
    if ($DumpDir) { [IO.File]::WriteAllBytes((Join-Path $DumpDir "sink_$screen.jpg"), $jpg) }
}
"{0} jpegs in {1:N1}s = {2:N1} frames/s (pairs), avg {3:N0} KB/jpeg" -f $n, $sw.Elapsed.TotalSeconds, ($n / 2 / $sw.Elapsed.TotalSeconds), ($bytes / $n / 1024)
$cl.Close(); $l.Stop()
