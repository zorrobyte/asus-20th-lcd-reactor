# Test sender for Rog20Screen's data link.
# Forwards PC tcp:47020 -> device tcp:47020 on the Astral 5090 panel ONLY, then streams
# newline-delimited JSON at the given rate. Reconnects if the socket drops (app restart etc).
param(
    [string]$Serial = 'TC26051100103730',
    [int]$Port = 47020,
    [double]$Hz = 10,
    [int]$Seconds = 0          # 0 = run until Ctrl+C
)
$ErrorActionPreference = 'Stop'
if ($Serial -ne 'TC26051100103730') { throw "Refusing: only the 5090 panel (TC26051100103730) is allowed." }
$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')
adb -s $Serial forward "tcp:$Port" "tcp:$Port" | Out-Null

$sw = [Diagnostics.Stopwatch]::StartNew()
$sent = 0
while ($Seconds -le 0 -or $sw.Elapsed.TotalSeconds -lt $Seconds) {
    $client = $null
    try {
        $client = [Net.Sockets.TcpClient]::new('127.0.0.1', $Port)
        $client.NoDelay = $true
        $w = [IO.StreamWriter]::new($client.GetStream(), [Text.UTF8Encoding]::new($false))
        $w.NewLine = "`n"
        Write-Host "connected"
        while ($Seconds -le 0 -or $sw.Elapsed.TotalSeconds -lt $Seconds) {
            $t = $sw.Elapsed.TotalSeconds
            $obj = [ordered]@{ t = [math]::Round($t, 2); cpuTemp = [math]::Round(55 + 15 * [math]::Sin($t / 3), 1); text = "hello from PC #$sent" }
            $w.WriteLine(($obj | ConvertTo-Json -Compress))
            $w.Flush()
            $sent++
            Start-Sleep -Milliseconds ([int](1000 / $Hz))
        }
    } catch {
        Write-Host "link down ($($_.Exception.GetType().Name)); retrying in 1s"
        Start-Sleep -Seconds 1
    } finally {
        if ($client) { $client.Dispose() }
    }
}
Write-Host "sent $sent lines"
