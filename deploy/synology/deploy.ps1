<#
.SYNOPSIS
Routine update of Home Automation on the Synology NAS, with automatic rollback of the app image.

.DESCRIPTION
Steps (each one prints what it does; -DryRun prints them without building, connecting or copying anything):
  1. build      build-image.ps1 -> artifacts/synology/homeautomation-<tag>.tar.gz (+ .sha256); with -SkipBuild the
                archive of that tag is reused when it exists and its SHA-256 matches the .sha256 file
  2. preflight  SSH: project files present, docker reachable, current HA_VERSION read from .env, free space
  3. upload     scp -O the archive and its checksum into ${HA_BASE}/images
  4. load       sha256sum -c, then gunzip | docker load; the tag must exist afterwards
  5. backup     backup-mysql.sh (label pre-<tag>) before any migration
  6. migrate    HA_VERSION=<tag> in .env (previous tag kept in .deploy-previous), docker compose run --rm migrate
  7. app        docker compose up -d (migrate is a no-op by now, then the app)
  8. health     /health/ready from inside the app container until -HealthTimeoutSeconds
  9. prune      keep the newest -KeepImages tags and archives (the running and previous tags always stay)

Failures:
  - migrate fails: the app is stopped, HA_VERSION goes back to the previous tag, and the backup to restore is named.
    Migrations are never rolled back automatically (MySQL DDL commits as it goes).
  - health fails: HA_VERSION goes back to the previous tag and the previous app image is started again (without
    migrate). The database keeps the new schema; the backup taken in step 5 is named in case it is needed.

Authentication: an SSH key in ssh-agent or at -KeyPath (default ~/.ssh/synology_deploy). No passwords anywhere.
Docker on the NAS runs through "sudo -n" (see the SSH section of docs/deployment/synology.md) unless -NoSudo.
Every NAS step is a /bin/sh script sent on ssh's standard input with LF line endings only (see nas-remote.ps1).

.EXAMPLE
.\deploy\synology\deploy.ps1 -NasHost nas-name.tailnet-name.ts.net -SshUser hadeploy -DryRun
.EXAMPLE
.\deploy\synology\deploy.ps1 -NasHost nas-name.tailnet-name.ts.net -SshUser hadeploy
.EXAMPLE
# Rerun with the archive already built for the current commit (no docker build):
.\deploy\synology\deploy.ps1 -NasHost nas-name.tailnet-name.ts.net -SshUser hadeploy -SkipBuild
.EXAMPLE
# Rerun with the archive of another commit, e.g. after a commit that changed only these scripts:
.\deploy\synology\deploy.ps1 -NasHost nas-name.tailnet-name.ts.net -SshUser hadeploy -SkipBuild -ImageTag 9222ddb9b5
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^[A-Za-z0-9.:-]{1,253}$')] [string] $NasHost,
    [Parameter(Mandatory)] [ValidatePattern('^[a-z_][a-z0-9_.-]{0,31}$')] [string] $SshUser,
    [string] $KeyPath = (Join-Path $HOME '.ssh\synology_deploy'),
    [ValidateRange(1, 65535)] [int] $SshPort = 22,
    [ValidatePattern('^/[A-Za-z0-9_./-]+$')] [string] $HaBase = '/volume1/docker/homeautomation',
    [ValidatePattern('^/[A-Za-z0-9_./-]+$')] [string] $RemoteDocker = '/usr/local/bin/docker',
    [ValidateRange(30, 1800)] [int] $HealthTimeoutSeconds = 240,
    [ValidateRange(2, 10)] [int] $KeepImages = 3,
    [string] $ImageArchive,
    # Reuse artifacts/synology/homeautomation-<tag>.tar.gz when it exists and its SHA-256 matches; else build as usual.
    [switch] $SkipBuild,
    # With -SkipBuild: the tag to reuse instead of the current commit's. Its archive must exist (it cannot be built).
    [ValidatePattern('^[0-9a-f]{7,40}(-dirty)?$')] [string] $ImageTag,
    [switch] $NoSudo,
    [switch] $AllowDirty,
    [switch] $DryRun,
    # With -DryRun: also write each generated NAS script to this folder (for "sh -n" checks).
    [string] $ScriptOutput
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'nas-remote.ps1')
if ($ImageTag -and -not $SkipBuild) { throw '-ImageTag is used with -SkipBuild.' }
if ($ImageArchive -and $SkipBuild) { throw 'Use either -ImageArchive or -SkipBuild.' }

$target = "$SshUser@$NasHost"
$started = Get-Date

function Write-Step([string] $name, [string] $text) {
    Write-Host ''
    Write-Host ("== {0,-9} {1}" -f $name, $text) -ForegroundColor Cyan
}

function Find-OpenSsh([string] $name) {
    # Prefer Windows OpenSSH: it talks to the Windows ssh-agent service. Git's ssh does not.
    $windows = Join-Path $env:SystemRoot "System32\OpenSSH\$name.exe"
    if (Test-Path -LiteralPath $windows) { return $windows }
    $command = Get-Command $name -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    if ($DryRun) { return $name }
    throw "$name was not found. Install the Windows OpenSSH client (Settings -> Optional features)."
}

$ssh = Find-OpenSsh 'ssh'
$scp = Find-OpenSsh 'scp'
$sshOptions = @('-o', 'BatchMode=yes', '-o', 'ConnectTimeout=15', '-o', 'ServerAliveInterval=30')
if (Test-Path -LiteralPath $KeyPath) { $sshOptions += @('-i', $KeyPath, '-o', 'IdentitiesOnly=yes') }
elseif (-not $DryRun) { Write-Host "No key at $KeyPath; relying on ssh-agent." }

$sudo = if ($NoSudo) { '' } else { 'sudo -n ' }
$prelude = @"
set -eu
HA_BASE='$HaBase'
DOCKER='$sudo$RemoteDocker'
cd "`$HA_BASE"
if `$DOCKER compose version >/dev/null 2>&1; then DC="`$DOCKER compose"
elif [ -x /usr/local/bin/docker-compose ]; then DC='${sudo}/usr/local/bin/docker-compose'
else echo 'docker compose is not available on the NAS.' >&2; exit 20; fi
DC="`$DC --project-directory `$HA_BASE -f `$HA_BASE/compose.yaml --env-file `$HA_BASE/.env"
set_version() {
  if grep -q '^HA_VERSION=' .env; then sed -i "s/^HA_VERSION=.*/HA_VERSION=`$1/" .env; else printf 'HA_VERSION=%s\n' "`$1" >> .env; fi
}
ready() {
  `$DOCKER exec homeautomation-app bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health/ready HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" >&3 && head -n 1 <&3' 2>/dev/null | tr -d '\r'
}
wait_ready() {
  deadline=`$((`$(date +%s) + `$1)); status=''
  while [ "`$(date +%s)" -lt "`$deadline" ]; do
    status="`$(ready || true)"
    case "`$status" in *' 200 '*) echo "READY=`$status"; return 0 ;; esac
    sleep 5
  done
  echo "NOTREADY=`$status"; return 1
}

"@

function Invoke-Remote([string] $step, [string] $body) {
    # The one place that sends a NAS step: New-NasScript removes every CR, Invoke-NasProcess writes the bytes to ssh.
    $script = New-NasScript $prelude $body
    if ($DryRun) {
        Write-Host "[dry run] $ssh -p $SshPort $target sh -s   (common prelude, then:)"
        $body.Trim().Replace("`r`n", "`n").Split("`n") | ForEach-Object { Write-Host "    $_" }
        if ($ScriptOutput) {
            New-Item -ItemType Directory -Force -Path $ScriptOutput | Out-Null
            [System.IO.File]::WriteAllText((Join-Path $ScriptOutput "$step.sh"), $script, [System.Text.UTF8Encoding]::new($false))
        }
        return @()
    }
    $result = Invoke-NasProcess $ssh ($sshOptions + @('-p', "$SshPort", $target, 'sh -s')) $script
    $result.Lines | ForEach-Object { Write-Host "    $_" }
    if ($result.ExitCode -ne 0) { throw [System.Exception]::new("Step '$step' failed on the NAS (exit $($result.ExitCode)).") }
    return $result.Lines
}

function Get-Marker([object[]] $lines, [string] $name) {
    $match = @($lines | Where-Object { "$_" -like "$name=*" } | Select-Object -Last 1)
    if ($match.Count -eq 0) { return $null }
    return ("$($match[0])").Substring($name.Length + 1)
}

if ($DryRun) {
    Write-Host '[dry run] Nothing is built, copied or changed. Every NAS step starts with this prelude:'
    $prelude.Trim().Replace("`r`n", "`n").Split("`n") | ForEach-Object { Write-Host "    $_" }
}

# 1. build ---------------------------------------------------------------------------------------------------------
Write-Step 'build' 'image for linux/amd64'
$reuse = $null
if ($SkipBuild) {
    $reuseTag = $ImageTag
    if (-not $reuseTag) {
        # The tag build-image.ps1 would use for this commit (its dry run builds nothing).
        $reuseTag = (@(& (Join-Path $PSScriptRoot 'build-image.ps1') -AllowDirty:$AllowDirty -DryRun) |
            Where-Object { $_ -is [pscustomobject] } | Select-Object -Last 1).Tag
    }
    $candidate = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path "artifacts\synology\homeautomation-$reuseTag.tar.gz"
    $problem = Test-ImageArchive $candidate
    if (-not $problem) { $reuse = $candidate }
    elseif ($ImageTag) { throw "Cannot reuse homeautomation:${ImageTag}: $problem. Build it from that commit, or leave out -ImageTag." }
    else { Write-Host "-SkipBuild: $problem; building instead." }
}
if ($ImageArchive -or $reuse) {
    $archive = if ($reuse) { $reuse } else { $ImageArchive }
    if (-not $DryRun -and -not (Test-Path -LiteralPath $archive)) { throw "Image archive not found: $archive" }
    if ((Split-Path -Leaf $archive) -notmatch '^homeautomation-([0-9a-f]{7,40}(-dirty)?)\.tar\.gz$') {
        throw 'The archive name must be homeautomation-<tag>.tar.gz as written by build-image.ps1.'
    }
    $tag = $Matches[1]
    if (-not $DryRun -and -not $reuse -and ($problem = Test-ImageArchive $archive)) { throw "Cannot use the archive: $problem." }
    Write-Host "Using $archive (not rebuilt)"
} else {
    $build = @(& (Join-Path $PSScriptRoot 'build-image.ps1') -AllowDirty:$AllowDirty -DryRun:$DryRun) |
        Where-Object { $_ -is [pscustomobject] } | Select-Object -Last 1
    if (-not $build) { throw 'build-image.ps1 did not report an image.' }
    $tag = $build.Tag
    $archive = $build.Archive
}
if ($tag -notmatch '^[0-9a-f]{7,40}(-dirty)?$') { throw "Unexpected image tag '$tag'." }
$archiveName = Split-Path -Leaf $archive

# 2. preflight -----------------------------------------------------------------------------------------------------
Write-Step 'preflight' "$target ($HaBase)"
$lines = Invoke-Remote 'preflight' @"
for f in compose.yaml .env backup-mysql.sh; do [ -f "`$f" ] || { echo "Missing `$HA_BASE/`$f (see the first transfer in the guide)." >&2; exit 21; }; done
[ -w .env ] || { echo ".env is not writable by `$(id -un)." >&2; exit 21; }
`$DOCKER version --format 'DOCKER={{.Server.Version}}'
mkdir -p images
echo "CURRENT=`$(sed -n 's/^HA_VERSION=//p' .env | tail -n 1)"
echo "FREEKB=`$(df -Pk "`$HA_BASE" | awk 'NR==2 {print `$4}')"
"@
$current = Get-Marker $lines 'CURRENT'
$freeKb = Get-Marker $lines 'FREEKB'
if (-not $DryRun) {
    if ($current -and $current -notmatch '^[0-9a-f]{7,40}(-dirty)?$') { throw "HA_VERSION on the NAS has an unexpected value." }
    $needKb = [math]::Ceiling((Get-Item -LiteralPath $archive).Length / 1KB) * 4
    if ($freeKb -and [long] $freeKb -lt $needKb) { throw "Not enough free space in $HaBase ($freeKb KB free, about $needKb KB needed)." }
    Write-Host "Running version: $(if ($current) { $current } else { '(none)' }); new version: $tag"
    if ($current -eq $tag) { Write-Host 'This tag is already configured; continuing re-applies it.' }
}

# 3. upload --------------------------------------------------------------------------------------------------------
Write-Step 'upload' "$archiveName -> $HaBase/images"
$scpArgs = @('-O', '-P', $SshPort) + $sshOptions + @($archive, "$archive.sha256", "${target}:$HaBase/images/")
if ($DryRun) { Write-Host "[dry run] $scp $($scpArgs -join ' ')" }
else {
    & $scp @scpArgs
    if ($LASTEXITCODE -ne 0) { throw "scp failed (exit $LASTEXITCODE)." }
}

# 4. load ----------------------------------------------------------------------------------------------------------
Write-Step 'load' "homeautomation:$tag"
Invoke-Remote 'load' @"
cd images
sha256sum -c '$archiveName.sha256'
gunzip -c '$archiveName' | `$DOCKER load
`$DOCKER image inspect 'homeautomation:$tag' --format 'LOADED={{.Id}}'
"@ | Out-Null

# 5. backup --------------------------------------------------------------------------------------------------------
Write-Step 'backup' 'database dump before the migration'
$lines = Invoke-Remote 'backup' @"
`$DC up -d db
i=0; until [ "`$(`$DOCKER inspect --format '{{.State.Health.Status}}' homeautomation-db)" = healthy ]; do
  i=`$((i + 1)); [ "`$i" -le 60 ] || { echo 'The db container did not become healthy.' >&2; exit 22; }; sleep 5
done
echo "BACKUP=`$(HA_BASE="`$HA_BASE" HA_DOCKER="`$DOCKER" HA_BACKUP_LABEL='pre-$tag' sh ./backup-mysql.sh | tail -n 1)"
"@
$backup = Get-Marker $lines 'BACKUP'
if (-not $DryRun -and -not $backup) { throw 'backup-mysql.sh did not report a backup file; stopping before the migration.' }

# 6. migrate -------------------------------------------------------------------------------------------------------
Write-Step 'migrate' 'docker compose run --rm migrate'
try {
    Invoke-Remote 'migrate' @"
printf '%s\n' '$current' > .deploy-previous
set_version '$tag'
if ! `$DC run --rm migrate; then
  `$DC stop app || true
  set_version '$current'
  echo 'MIGRATE=failed'
  exit 30
fi
echo 'MIGRATE=ok'
"@ | Out-Null
} catch {
    Write-Host ''
    Write-Host 'The migration failed. The app is stopped and HA_VERSION points to the previous tag again.' -ForegroundColor Red
    Write-Host "Backup taken just before it: $backup" -ForegroundColor Red
    Write-Host 'Migrations are not rolled back automatically. Read the migrate output above, then either fix and rerun,'
    Write-Host 'or restore that backup (docs/deployment/synology.md, "Restore a backup") and start the previous version.'
    throw
}

# 7 + 8. app and health --------------------------------------------------------------------------------------------
Write-Step 'app' "start homeautomation:$tag and wait for /health/ready (up to $HealthTimeoutSeconds s)"
$rollback = @"
`$DOCKER logs --tail 60 homeautomation-app 2>&1 | sed 's/^/app: /' || true
set_version '$current'
`$DC up -d --no-deps app
wait_ready $HealthTimeoutSeconds
"@
try {
    Invoke-Remote 'app' @"
`$DC up -d
wait_ready $HealthTimeoutSeconds
"@ | Out-Null
} catch {
    if (-not $current -or $current -eq $tag) {
        Write-Host "The new version is not ready and there is no previous tag to return to. Check: $RemoteDocker logs homeautomation-app" -ForegroundColor Red
        throw
    }
    Write-Step 'rollback' "back to homeautomation:$current"
    try {
        Invoke-Remote 'rollback' $rollback | Out-Null
        Write-Host "Rolled back to $current, which is ready again. The database keeps any migration of $tag;" -ForegroundColor Yellow
        Write-Host "the backup from before it is $backup." -ForegroundColor Yellow
    } catch {
        Write-Host "The rollback to $current is not ready either. Backup from before the migration: $backup" -ForegroundColor Red
    }
    throw "Deployment of $tag failed its health check."
}

if ($DryRun) {
    Write-Step 'rollback' 'only if the health check fails and a previous tag exists'
    Invoke-Remote 'rollback' $rollback | Out-Null
}

# 9. prune ---------------------------------------------------------------------------------------------------------
Write-Step 'prune' "keep the newest $KeepImages images and archives"
Invoke-Remote 'prune' @"
keep='$tag $current'
n=0
for t in `$(`$DOCKER image ls homeautomation --format '{{.Tag}}'); do
  n=`$((n + 1))
  case " `$keep " in *" `$t "*) continue ;; esac
  if [ "`$n" -gt $KeepImages ]; then `$DOCKER image rm "homeautomation:`$t" >/dev/null 2>&1 && echo "removed image `$t" || true; fi
done
ls -1t images/homeautomation-*.tar.gz 2>/dev/null | tail -n +$($KeepImages + 1) | while read -r f; do rm -f "`$f" "`$f.sha256"; echo "removed `$f"; done
echo "IMAGES=`$(`$DOCKER image ls homeautomation --format '{{.Tag}}' | tr '\n' ' ')"
"@ | Out-Null

$minutes = [math]::Round(((Get-Date) - $started).TotalMinutes, 1)
Write-Host ''
if ($DryRun) { Write-Host "Dry run finished: nothing was built, copied or changed." -ForegroundColor Green }
else { Write-Host "Deployed homeautomation:$tag in $minutes min (previous: $current, backup: $backup)." -ForegroundColor Green }
