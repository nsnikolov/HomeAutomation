<#
  HomeAutomation - проба на локалните API-та в Стъргел (само четене)
      powershell -ExecutionPolicy Bypass -File .\probe-local.ps1
  Всички заявки са четене (GET или "op":2 = retrieve). Не се изпращат команди.
  Резултатът се записва в lan-probe-<дата>.txt до скрипта.
#>
$ErrorActionPreference = 'Continue'
$out = Join-Path $PSScriptRoot ("lan-probe-{0:yyyyMMdd-HHmm}.txt" -f (Get-Date))
function Log([string]$s) { Write-Host $s; Add-Content -Path $out -Value $s -Encoding UTF8 }
function Mask([string]$s) { $s -replace '(mac|ssid1?|adp_kind|key|pw)=[^,&]*', '$1=<скрито>' -replace '"(mac|ssid|key|password)"\s*:\s*"[^"]*"', '"$1":"<скрито>"' }

function Get-Http([string]$url) {
  try { (Invoke-WebRequest -Uri $url -TimeoutSec 5 -UseBasicParsing).Content }
  catch { "ГРЕШКА: $($_.Exception.Message)" }
}
function Post-Json([string]$url, [string]$body) {
  try { (Invoke-WebRequest -Uri $url -Method Post -Body $body -ContentType 'application/json' -TimeoutSec 5 -UseBasicParsing).Content }
  catch { "ГРЕШКА: $($_.Exception.Message)" }
}

# 1. Daikin с класическия API (фърмуер 4.x)
$classic = @{ '192.168.0.110' = 'Sturgel Kitchen'; '192.168.0.121' = 'Sturgel Room 1' }
foreach ($ip in $classic.Keys) {
  Log "`n=== $($classic[$ip]) ($ip) - класически API"
  foreach ($p in 'aircon/get_control_info','aircon/get_sensor_info','aircon/get_model_info','aircon/get_week_power','aircon/get_day_power_ex') {
    Log ("--- /{0}" -f $p)
    Log (Mask (Get-Http "http://$ip/$p"))
  }
}

# 2. Daikin с протокол DGC (/dsiot/multireq), op 2 = четене
$dgc = @{ '192.168.0.113' = 'Sturgel Big Room'; '192.168.0.122' = 'Sturgel Small room 2' }
$req = '{"requests":[{"op":2,"to":"/dsiot/edge/adr_0100.dgc_status?filter=pv,pt,md"},{"op":2,"to":"/dsiot/edge/adr_0200.dgc_status?filter=pv,pt,md"},{"op":2,"to":"/dsiot/edge.adp_i"}]}'
foreach ($ip in $dgc.Keys) {
  Log "`n=== $($dgc[$ip]) ($ip) - /dsiot/multireq"
  Log (Mask (Post-Json "http://$ip/dsiot/multireq" $req))
}

# 3. Altherma BRP069A78 - WebSocket ws://<ip>/mca, op 2 = четене
$alt = '192.168.0.107'
Log "`n=== Altherma BRP069A78 ($alt) - ws://$alt/mca"
$paths = @(
  '/[0]/MNAE/0/UnitProfile/la', '/[0]/MNAE/1/UnitProfile/la', '/[0]/MNAE/2/UnitProfile/la',
  '/[0]/MNAE/1/Operation/Power/la', '/[0]/MNAE/1/Operation/OperationMode/la',
  '/[0]/MNAE/1/Sensor/LeavingWaterTemperatureCurrent/la', '/[0]/MNAE/1/Sensor/OutdoorTemperature/la',
  '/[0]/MNAE/1/Sensor/IndoorTemperature/la', '/[0]/MNAE/1/Operation/LeavingWaterTemperatureHeating/la',
  '/[0]/MNAE/1/UnitStatus/ErrorState/la', '/[0]/MNAE/1/UnitStatus/WarningState/la',
  '/[0]/MNAE/1/Consumption/la',
  '/[0]/MNAE/2/Sensor/TankTemperature/la', '/[0]/MNAE/2/Operation/Power/la', '/[0]/MNAE/2/Consumption/la'
)
try {
  $ws = New-Object System.Net.WebSockets.ClientWebSocket
  $ct = [Threading.CancellationToken]::None
  $ws.ConnectAsync([Uri]"ws://$alt/mca", $ct).Wait(5000) | Out-Null
  if ($ws.State -ne 'Open') { throw "WebSocket не се отвори (state=$($ws.State))" }
  $i = 0
  foreach ($p in $paths) {
    $i++
    $msg = '{"m2m:rqp":{"fr":"/HomeAutomationProbe","rqi":"p' + $i + '","op":2,"to":"' + $p + '"}}'
    $bytes = [Text.Encoding]::UTF8.GetBytes($msg)
    $ws.SendAsync((New-Object ArraySegment[byte] (,$bytes)), 'Text', $true, $ct).Wait(3000) | Out-Null
    $buf = New-Object byte[] 16384
    $sb = New-Object Text.StringBuilder
    do {
      $t = $ws.ReceiveAsync((New-Object ArraySegment[byte] (,$buf)), $ct)
      if (-not $t.Wait(4000)) { [void]$sb.Append('(timeout)'); break }
      [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $t.Result.Count))
    } while (-not $t.Result.EndOfMessage)
    Log ("--- {0}" -f $p)
    Log (Mask $sb.ToString())
  }
  $ws.CloseAsync('NormalClosure', 'done', $ct).Wait(2000) | Out-Null
} catch { Log "Altherma грешка: $($_.Exception.Message)" }

# 4. eWeLink th_plug (192.168.0.129) - /zeroconf/info работи само в DIY режим
$ew = '192.168.0.129'
Log "`n=== eWeLink th_plug (${ew}:8081) - /zeroconf/info"
Log (Mask (Post-Json "http://${ew}:8081/zeroconf/info" '{"deviceid":"","data":{}}'))

Log "`nГотово: $out"
