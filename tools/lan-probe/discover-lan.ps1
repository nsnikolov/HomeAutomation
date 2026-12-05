<#
  HomeAutomation - локално откриване на смарт устройства (само четене)
  Пусни го на лаптоп, свързан към Wi-Fi мрежата в Стъргел:
      powershell -ExecutionPolicy Bypass -File .\discover-lan.ps1
  Скриптът не изпраща команди към устройствата. Той само:
    - чете ARP таблицата;
    - пита по mDNS за eWeLink/Sonoff (_ewelink._tcp);
    - слуша UDP 6666/6667 за Tuya broadcast-и;
    - праща Daikin UDP discovery (порт 30050) и чете /common/basic_info;
    - проверява кои адреси в /24 мрежата имат отворени портове 80, 443, 502, 6668, 8081.
  Резултатът се записва в lan-discovery-<дата>.txt до скрипта.
#>

$ErrorActionPreference = 'Continue'
$out = Join-Path $PSScriptRoot ("lan-discovery-{0:yyyyMMdd-HHmm}.txt" -f (Get-Date))
function Log([string]$s) { Write-Host $s; Add-Content -Path $out -Value $s -Encoding UTF8 }

# 1. Локален адрес и мрежа
$ip = Get-NetIPAddress -AddressFamily IPv4 |
  Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' -and $_.PrefixOrigin -ne 'WellKnown' } |
  Sort-Object InterfaceMetric | Select-Object -First 1
if (-not $ip) { Write-Host 'Няма IPv4 адрес.'; exit 1 }
$prefix = ($ip.IPAddress -split '\.')[0..2] -join '.'
Log "=== Мрежа: $($ip.IPAddress)/$($ip.PrefixLength) на $($ip.InterfaceAlias)"

# 2. TCP проверка на портове в /24 (паралелно, 400 ms timeout)
$ports = @{ 80='HTTP (Daikin BRP/уеб)'; 443='HTTPS'; 502='Modbus TCP'; 6668='Tuya local'; 8081='Sonoff DIY' }
Log "`n=== Отворени портове (сканиране на $prefix.1-254)"
$tasks = @()
foreach ($h in 1..254) {
  $addr = "$prefix.$h"
  if ($addr -eq $ip.IPAddress) { continue }
  foreach ($p in $ports.Keys) {
    $c = New-Object System.Net.Sockets.TcpClient
    $tasks += [pscustomobject]@{ Ip=$addr; Port=$p; Client=$c; Task=$c.ConnectAsync($addr, $p) }
  }
}
Start-Sleep -Milliseconds 1500
$open = foreach ($t in $tasks) {
  if ($t.Task.Status -eq 'RanToCompletion' -and $t.Client.Connected) { [pscustomobject]@{ Ip=$t.Ip; Port=$t.Port } }
  $t.Client.Dispose()
}
$open | Sort-Object { [version]$_.Ip }, Port | ForEach-Object { Log ("{0,-16} {1,-5} {2}" -f $_.Ip, $_.Port, $ports[$_.Port]) }

# 3. ARP таблица (MAC -> производител по първите 3 байта се проверява ръчно)
Log "`n=== ARP таблица"
Get-NetNeighbor -AddressFamily IPv4 -ErrorAction SilentlyContinue |
  Where-Object { $_.IPAddress -like "$prefix.*" -and $_.LinkLayerAddress -and $_.LinkLayerAddress -ne '00-00-00-00-00-00' -and $_.LinkLayerAddress -ne 'FF-FF-FF-FF-FF-FF' } |
  Sort-Object { [version]$_.IPAddress } | ForEach-Object { Log ("{0,-16} {1}" -f $_.IPAddress, $_.LinkLayerAddress) }

# 4. mDNS: eWeLink LAN mode (_ewelink._tcp.local)
Log "`n=== mDNS _ewelink._tcp (Sonoff/eWeLink LAN)"
try {
  $u = New-Object System.Net.Sockets.UdpClient
  $u.Client.SetSocketOption('Socket','ReuseAddress',$true)
  $u.Client.Bind((New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)))
  $q = [byte[]](0,0,0,0,0,1,0,0,0,0,0,0) +
       [byte[]](8) + [Text.Encoding]::ASCII.GetBytes('_ewelink') +
       [byte[]](4) + [Text.Encoding]::ASCII.GetBytes('_tcp') +
       [byte[]](5) + [Text.Encoding]::ASCII.GetBytes('local') + [byte[]](0, 0,12, 0x80,1)
  [void]$u.Send($q, $q.Length, (New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Parse('224.0.0.251'), 5353)))
  $u.Client.ReceiveTimeout = 800
  $seen = @{}
  $until = (Get-Date).AddSeconds(4)
  while ((Get-Date) -lt $until) {
    try {
      $ep = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)
      $data = $u.Receive([ref]$ep)
      $txt = [Text.Encoding]::ASCII.GetString($data) -replace '[^\x20-\x7E]', '.'
      if ($txt -match 'eWeLink_[0-9a-f]+') {
        $id = $Matches[0]
        if (-not $seen[$id]) { $seen[$id] = 1; Log ("{0,-16} {1}  type={2}" -f $ep.Address, $id, ([regex]::Match($txt,'type=\w+').Value)) }
      }
    } catch { }
  }
  if ($seen.Count -eq 0) { Log 'Няма отговор (LAN режимът може да е изключен или фърмуерът да не го поддържа).' }
  $u.Close()
} catch { Log "mDNS грешка: $($_.Exception.Message)" }

# 5. Tuya broadcast-и на UDP 6666/6667 (устройствата ги пращат на ~5 s)
Log "`n=== Tuya UDP broadcast (6666/6667, 12 s)"
$tuya = @{}
$listeners = foreach ($p in 6666,6667) {
  try { $l = New-Object System.Net.Sockets.UdpClient($p); $l.Client.ReceiveTimeout = 500; $l } catch { Log "Порт $p е зает: $($_.Exception.Message)" }
}
$until = (Get-Date).AddSeconds(12)
while ((Get-Date) -lt $until) {
  foreach ($l in $listeners) {
    try {
      $ep = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)
      $d = $l.Receive([ref]$ep)
      $k = "$($ep.Address)"
      if (-not $tuya[$k]) { $tuya[$k] = 1; Log ("{0,-16} port {1}, {2} bytes" -f $k, ($l.Client.LocalEndPoint.Port), $d.Length) }
    } catch { }
  }
}
$listeners | ForEach-Object { $_.Close() }
if ($tuya.Count -eq 0) { Log 'Няма Tuya broadcast-и (сензорите на батерия обикновено не поддържат локален режим).' }

# 6. Daikin: UDP discovery на порт 30050 + /common/basic_info
Log "`n=== Daikin UDP discovery (30050)"
$daikin = @{}
try {
  $d = New-Object System.Net.Sockets.UdpClient(0)
  $d.EnableBroadcast = $true
  $msg = [Text.Encoding]::ASCII.GetBytes('DAIKIN_UDP/common/basic_info')
  [void]$d.Send($msg, $msg.Length, (New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Broadcast, 30050)))
  $d.Client.ReceiveTimeout = 800
  $until = (Get-Date).AddSeconds(4)
  while ((Get-Date) -lt $until) {
    try {
      $ep = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)
      $r = [Text.Encoding]::ASCII.GetString($d.Receive([ref]$ep))
      $daikin["$($ep.Address)"] = $r
    } catch { }
  }
  $d.Close()
} catch { Log "Daikin UDP грешка: $($_.Exception.Message)" }
foreach ($h in ($open | Where-Object Port -eq 80 | Select-Object -ExpandProperty Ip -Unique)) {
  try {
    $r = Invoke-WebRequest -Uri "http://$h/common/basic_info" -TimeoutSec 3 -UseBasicParsing
    if ($r.Content -match 'ret=OK') { $daikin[$h] = $r.Content }
  } catch { }
}
if ($daikin.Count -eq 0) { Log 'Няма Daikin модул с локален HTTP API (новите Onecta модули обикновено нямат).' }
foreach ($k in $daikin.Keys) {
  $info = $daikin[$k] -replace '(mac|ssid|adp_kind|ssid1|key)=[^,]*', '$1=<скрито>'
  Log ("{0,-16} {1}" -f $k, $info)
}

Log "`nГотово. Изпрати ми файла $out"
