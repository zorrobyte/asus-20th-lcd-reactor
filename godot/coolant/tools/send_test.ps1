<#
  Test sender: connects to the renderer's input port and streams newline-delimited JSON
  sensor values (a 30 s sweep), e.g.
    {"cpuTemp":71.2,"pumpRpm":2650,"fanRpm":[1500,1490,1510],"cpuLoad":0.62}
  cpuLoad accepts 0..1 or 0..100.
#>
param([int]$Port = 47031, [double]$Seconds = 30, [int]$Hz = 10)
$c = New-Object System.Net.Sockets.TcpClient("127.0.0.1", $Port)
$w = New-Object System.IO.StreamWriter($c.GetStream())
$w.AutoFlush = $true
$inv = [Globalization.CultureInfo]::InvariantCulture
$sw = [Diagnostics.Stopwatch]::StartNew()
while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
    $u = 0.5 - 0.5 * [Math]::Cos(2 * [Math]::PI * $sw.Elapsed.TotalSeconds / $Seconds)
    $o = [ordered]@{
        cpuTemp = [Math]::Round(40 + 50 * $u, 1)
        pumpRpm = [Math]::Round(1600 + 1500 * $u)
        fanRpm  = @([Math]::Round(500 + 1700 * $u), [Math]::Round(520 + 1650 * $u), [Math]::Round(480 + 1720 * $u))
        cpuLoad = [Math]::Round($u, 3)
    }
    $line = ($o | ConvertTo-Json -Compress)
    $w.WriteLine($line)
    Write-Host $line
    Start-Sleep -Milliseconds (1000 / $Hz)
}
$c.Close()
