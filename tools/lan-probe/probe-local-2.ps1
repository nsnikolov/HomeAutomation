<#
  HomeAutomation - втора проба (само четене): Daikin GPF модули и Altherma BRP069A78
      powershell -ExecutionPolicy Bypass -File .\probe-local-2.ps1
#>
$ErrorActionPreference = 'Continue'
$out = Join-Path $PSScriptRoot ("lan-probe2-{0:yyyyMMdd-HHmm}.txt" -f (Get-Date))
function Log([string]$s) { Write-Host $s; Add-Content -Path $out -Value $s -Encoding UTF8 }
function Mask([string]$s) { $s -replace '(mac|ssid1?|adp_kind|key|pw)=[^,&]*', '$1=<скрито>' }
function Err($e) { $x = $e.Exception; $m = $x.Message; while ($x.InnerException) { $x = $x.InnerException; $m += ' | ' + $x.Message }; $m }
function Try-Get([string]$url) {
  try {
    $r = Invoke-WebRequest -Uri $url -TimeoutSec 5 -UseBasicParsing
    "HTTP $($r.StatusCode): " + (Mask $r.Content)
  } catch {
    $code = $null; try { $code = [int]$_.Exception.Response.StatusCode } catch { }
    if ($code) { "HTTP $code" } else { 'ГРЕШКА: ' + (Err $_) }
  }
}

# 1. Daikin GPF/DGC модули: кои пътища съществуват
foreach ($ip in '192.168.0.113','192.168.0.122') {
  Log "`n=== Daikin GPF $ip"
  foreach ($p in 'common/basic_info','common/get_remote_method','aircon/get_control_info','aircon/get_sensor_info','aircon/get_model_info','dsiot/multireq','dsiot/edge.adp_i','skyfi/aircon/get_control_info','') {
    Log ("--- /{0}" -f $p)
    Log (Try-Get "http://$ip/$p")
  }
  foreach ($port in 80,443,8080) {
    $c = New-Object System.Net.Sockets.TcpClient
    $ok = $c.ConnectAsync($ip, $port).Wait(1500) -and $c.Connected
    Log ("TCP {0}: {1}" -f $port, $(if ($ok) { 'отворен' } else { 'затворен' }))
    $c.Dispose()
  }
}

# 2. Altherma BRP069A78
$alt = '192.168.0.107'
Log "`n=== Altherma $alt"
foreach ($port in 80,443) {
  $c = New-Object System.Net.Sockets.TcpClient
  $ok = $c.ConnectAsync($alt, $port).Wait(1500) -and $c.Connected
  Log ("TCP {0}: {1}" -f $port, $(if ($ok) { 'отворен' } else { 'затворен' }))
  $c.Dispose()
}
Log '--- GET /'
Log (Try-Get "http://$alt/")
Log '--- GET /common/basic_info'
Log (Try-Get "http://$alt/common/basic_info")
foreach ($uri in "ws://$alt/mca", "ws://$alt/mca/", "ws://${alt}:80/mca") {
  Log "--- WebSocket $uri"
  try {
    $ws = New-Object System.Net.WebSockets.ClientWebSocket
    $ct = [Threading.CancellationToken]::None
    $t = $ws.ConnectAsync([Uri]$uri, $ct)
    try { [void]$t.Wait(6000) } catch { }
    if ($ws.State -ne 'Open') {
      $why = if ($t.Exception) { $x = $t.Exception; $m = ''; while ($x) { $m += $x.Message + ' | '; $x = $x.InnerException }; $m } else { 'timeout' }
      Log "Не се отвори: state=$($ws.State); $why"
      continue
    }
    $msg = '{"m2m:rqp":{"fr":"/HomeAutomationProbe","rqi":"p1","op":2,"to":"/[0]/MNAE/1/Sensor/LeavingWaterTemperatureCurrent/la"}}'
    $b = [Text.Encoding]::UTF8.GetBytes($msg)
    [void]$ws.SendAsync((New-Object ArraySegment[byte] (,$b)), 'Text', $true, $ct).Wait(3000)
    $buf = New-Object byte[] 16384
    $r = $ws.ReceiveAsync((New-Object ArraySegment[byte] (,$buf)), $ct)
    if ($r.Wait(5000)) { Log ([Text.Encoding]::UTF8.GetString($buf, 0, $r.Result.Count)) } else { Log '(няма отговор)' }
    [void]$ws.CloseAsync('NormalClosure', 'done', $ct).Wait(2000)
    break
  } catch { Log ('ГРЕШКА: ' + (Err $_)) }
}
Log "`nГотово: $out"
