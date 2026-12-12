<#
.SYNOPSIS
Exports the Windows Home Automation database for the first transfer to the Synology NAS.

.DESCRIPTION
1. Checks that no OAuth grant is still in the previous format (prompt 0088): runs
   --reencrypt-provider-grants=daikin --dry-run and =ewelink --dry-run through the API project with the normal
   development configuration and stops if either reports anything other than 0 in the previous format.
2. Refuses to run while the Windows backend listens on its port (stop it first, so the dump is the final state),
   unless -AllowRunningBackend is given for a rehearsal export.
3. Runs mysqldump --single-transaction --routines --triggers --set-gtid-purged=OFF --hex-blob --no-tablespaces
   with the migration account. The password is read hidden and passed through a temporary option file that only
   the current Windows user can read; it never appears in the command line or the history.
4. Writes artifacts/synology/db/<schema>-windows-export-<timestamp>.sql.gz and a .sha256 file (sha256sum format).
   The dump has no CREATE DATABASE or USE statement, so it restores into any schema name.

The export contains the whole database (encrypted grants and secrets, password hashes, telemetry). Keep it on
encrypted storage, copy it only to the NAS and delete it after the transfer.

.EXAMPLE
.\deploy\synology\export-database.ps1 -Database homeautomation
.EXAMPLE
.\deploy\synology\export-database.ps1 -Database homeautomation -AllowRunningBackend   # rehearsal only
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^[A-Za-z0-9_]{1,64}$')] [string] $Database,
    [string] $Server = '127.0.0.1',
    [int] $Port = 3306,
    [ValidatePattern('^[A-Za-z0-9_]{1,32}$')] [string] $User = 'home_migrator',
    [string] $MySqlDump,
    [string] $OutputDirectory,
    [int] $BackendPort = 5080,
    [switch] $AllowRunningBackend,
    [switch] $SkipGrantCheck
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts\synology\db' }

function Find-MySqlDump {
    if ($MySqlDump) {
        if (-not (Test-Path -LiteralPath $MySqlDump)) { throw "mysqldump not found at $MySqlDump." }
        return $MySqlDump
    }
    $command = Get-Command mysqldump -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    $candidates = @(Get-ChildItem -Path "$env:ProgramFiles\MySQL\*\bin\mysqldump.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending)
    if ($candidates.Count -gt 0) { return $candidates[0].FullName }
    throw 'mysqldump was not found. Pass -MySqlDump "C:\Program Files\MySQL\MySQL Server 8.0\bin\mysqldump.exe".'
}

function Test-GrantsConverted([string] $provider) {
    Write-Host "Checking $provider OAuth grants (dry run, nothing is written)..."
    $output = & dotnet run --project (Join-Path $root 'src\backend\HomeAutomation.Api') -- "--reencrypt-provider-grants=$provider" --dry-run |
        ForEach-Object { "$_" }   # stdout only: in Windows PowerShell 2>&1 with Stop turns any stderr line into an error
    $exit = $LASTEXITCODE
    # The command logs counts only (event 6110). Accept the JSON console format and the plain text format.
    $pending = $null
    foreach ($line in $output) {
        if ($line -match '"Pending"\s*:\s*(\d+)') { $pending = [int] $Matches[1] }
        elseif ($line -match '(\d+) in the previous format') { $pending = [int] $Matches[1] }
    }
    if ($exit -ne 0 -or $null -eq $pending) {
        throw "The $provider grant check did not finish (exit $exit). Run it by hand: dotnet run --project src/backend/HomeAutomation.Api -- --reencrypt-provider-grants=$provider --dry-run"
    }
    if ($pending -ne 0) {
        throw "$pending $provider grant(s) are still in the previous format. Stop here: run --reencrypt-provider-grants=$provider (with the API stopped) and check that the dry run reports 0 before exporting."
    }
    Write-Host "  $provider : 0 grants in the previous format."
}

if (-not $SkipGrantCheck) {
    Test-GrantsConverted 'daikin'
    Test-GrantsConverted 'ewelink'
}

$listening = @(Get-NetTCPConnection -LocalPort $BackendPort -State Listen -ErrorAction SilentlyContinue)
if ($listening.Count -gt 0 -and -not $AllowRunningBackend) {
    throw "Something listens on port $BackendPort (PID $($listening[0].OwningProcess)). Stop the Windows backend before the final export, so no token refresh happens after the dump."
}

$dump = Find-MySqlDump
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$sql = Join-Path $OutputDirectory "$Database-windows-export-$stamp.sql"
$archive = "$sql.gz"

$secure = Read-Host "MySQL password for $User" -AsSecureString
$optionFile = Join-Path ([System.IO.Path]::GetTempPath()) ("ha-export-" + [guid]::NewGuid().ToString('N') + '.cnf')
try {
    # Create the option file empty, restrict it to the current user, then write the password.
    New-Item -ItemType File -Path $optionFile | Out-Null
    $acl = Get-Acl -LiteralPath $optionFile
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($rule in @($acl.Access)) { [void] $acl.RemoveAccessRule($rule) }
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
    $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new($identity, 'FullControl', 'Allow'))
    Set-Acl -LiteralPath $optionFile -AclObject $acl

    $plain = [System.Net.NetworkCredential]::new('', $secure).Password
    if ($plain -match '[\r\n"\\]') { throw 'The password contains a quote, backslash or line break; the option file cannot carry it safely.' }
    [System.IO.File]::WriteAllText($optionFile, "[client]`nuser=$User`npassword=`"$plain`"`n", [System.Text.UTF8Encoding]::new($false))
    $plain = $null

    Write-Host "Dumping $Database from ${Server}:$Port as $User..."
    & $dump "--defaults-extra-file=$optionFile" --host=$Server --port=$Port --protocol=TCP `
        --single-transaction --routines --triggers --set-gtid-purged=OFF --hex-blob --no-tablespaces `
        --default-character-set=utf8mb4 --result-file=$sql $Database
    if ($LASTEXITCODE -ne 0) { throw "mysqldump failed (exit $LASTEXITCODE)." }
}
finally {
    if (Test-Path -LiteralPath $optionFile) { Remove-Item -LiteralPath $optionFile -Force }
    $secure.Dispose()
}

try {
    $source = [System.IO.File]::OpenRead($sql)
    try {
        $target = [System.IO.File]::Create($archive)
        try {
            $gzip = [System.IO.Compression.GZipStream]::new($target, [System.IO.Compression.CompressionLevel]::Optimal)
            try { $source.CopyTo($gzip) } finally { $gzip.Dispose() }
        } finally { $target.Dispose() }
    } finally { $source.Dispose() }
} finally {
    Remove-Item -LiteralPath $sql -ErrorAction SilentlyContinue
}

$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant()
$name = Split-Path -Leaf $archive
[System.IO.File]::WriteAllText("$archive.sha256", "$hash  $name`n", [System.Text.UTF8Encoding]::new($false))
$size = [math]::Round((Get-Item -LiteralPath $archive).Length / 1MB, 1)
Write-Host "Saved $archive ($size MB), SHA-256 $hash"
Write-Host 'Copy both files to ${HA_BASE}/backups on the NAS, then follow "Restore the database" in docs/deployment/synology.md.'
