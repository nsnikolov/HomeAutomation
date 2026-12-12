<#
.SYNOPSIS
Builds the Home Automation image for the Synology NAS (linux/amd64) and saves it as a gzip archive.

.DESCRIPTION
Runs docker build from docker/Dockerfile at the repository root, tags the image homeautomation:<git short hash>
and writes artifacts/synology/homeautomation-<tag>.tar.gz plus a .sha256 file (sha256sum format).
A working tree with uncommitted changes to tracked files gets a "-dirty" tag and needs -AllowDirty.
Writes the tag and archive path as the last output object, so deploy.ps1 can call it.

Load the archive on the NAS with Container Manager -> Image -> Add -> Add from file, or over SSH:
  gunzip -c homeautomation-<tag>.tar.gz | sudo docker load

.EXAMPLE
.\deploy\synology\build-image.ps1
.EXAMPLE
.\deploy\synology\build-image.ps1 -DryRun
#>
[CmdletBinding()]
param(
    [string] $OutputDirectory,
    [switch] $AllowDirty,
    [switch] $DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts\synology' }

function Get-ImageTag {
    $hash = (& git -C $root rev-parse --short=10 HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $hash) { throw 'Could not read the Git commit (is this the repository?).' }
    # Only tracked files count; the many untracked local helper files do not change the image.
    $changes = & git -C $root status --porcelain --untracked-files=no
    if ($changes) {
        if (-not $AllowDirty) {
            throw 'Tracked files have uncommitted changes. Commit them first, or pass -AllowDirty for a "-dirty" test image.'
        }
        return "$hash-dirty"
    }
    return $hash
}

$tag = Get-ImageTag
$image = "homeautomation:$tag"
$archive = Join-Path $OutputDirectory "homeautomation-$tag.tar.gz"
$dockerfile = Join-Path $root 'docker\Dockerfile'

if ($DryRun) {
    Write-Host "[dry run] docker build --platform linux/amd64 -f `"$dockerfile`" -t $image `"$root`""
    Write-Host "[dry run] docker save $image | gzip > `"$archive`" (+ .sha256)"
    return [pscustomobject]@{ Tag = $tag; Image = $image; Archive = $archive; DryRun = $true }
}

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw 'Docker was not found. Install Docker Desktop (or another Docker engine with buildx), start it, and run this again.'
}
& docker version --format '{{.Server.Version}}' *> $null
if ($LASTEXITCODE -ne 0) { throw 'Docker is installed but its engine is not running. Start Docker Desktop and run this again.' }

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

Write-Host "Building $image for linux/amd64..."
& docker build --platform linux/amd64 -f $dockerfile -t $image --label "org.opencontainers.image.revision=$tag" $root | Out-Host
if ($LASTEXITCODE -ne 0) { throw "docker build failed (exit $LASTEXITCODE)." }

$tar = Join-Path $OutputDirectory "homeautomation-$tag.tar"
Write-Host "Saving $image..."
& docker save -o $tar $image | Out-Host
if ($LASTEXITCODE -ne 0) { throw "docker save failed (exit $LASTEXITCODE)." }

try {
    $source = [System.IO.File]::OpenRead($tar)
    try {
        $target = [System.IO.File]::Create($archive)
        try {
            $gzip = [System.IO.Compression.GZipStream]::new($target, [System.IO.Compression.CompressionLevel]::Optimal)
            try { $source.CopyTo($gzip) } finally { $gzip.Dispose() }
        } finally { $target.Dispose() }
    } finally { $source.Dispose() }
} finally {
    Remove-Item -LiteralPath $tar -ErrorAction SilentlyContinue
}

$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant()
$name = Split-Path -Leaf $archive
[System.IO.File]::WriteAllText("$archive.sha256", "$hash  $name`n", [System.Text.UTF8Encoding]::new($false))

$size = [math]::Round((Get-Item -LiteralPath $archive).Length / 1MB, 1)
Write-Host "Saved $archive ($size MB), SHA-256 $hash"
[pscustomobject]@{ Tag = $tag; Image = $image; Archive = $archive; DryRun = $false }
