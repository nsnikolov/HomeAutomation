# Checks for deploy/synology/deploy.ps1 that need no Docker, NAS or network. Run with Windows PowerShell 5.1:
#   powershell -NoProfile -File tests/synology-deploy.tests.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$deploy = Join-Path $root 'deploy\synology\deploy.ps1'
. (Join-Path $root 'deploy\synology\nas-remote.ps1')

function Invoke-DryRun([string[]] $extra) {
    # Native stderr redirected with 2>&1 is an error record in Windows PowerShell 5.1; collect it as text instead.
    $ErrorActionPreference = 'Continue'
    $text = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $deploy -NasHost 192.0.2.10 -SshUser hadeploy -DryRun @extra 2>&1 |
        ForEach-Object { "$_" } | Out-String
    return [pscustomobject]@{ Code = $LASTEXITCODE; Text = $text }
}

$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('ha-deploy-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $sandbox | Out-Null
try {
    # 1. The script built for a step has no CR, even from CRLF here-strings, and keeps everything else.
    $script = New-NasScript "set -eu`r`nA='x'`r`n" "echo `"one`"`r`nprintf 'a\r\n'`r`n"
    if ($script.Contains("`r")) { throw 'New-NasScript left a carriage return.' }
    if ($script -ne "set -eu`nA='x'`n`nmain() {`necho `"one`"`nprintf 'a\r\n'`n}`nmain </dev/null`n") {
        throw "New-NasScript changed the script: $script"
    }

    # 2. Every step deploy.ps1 sends (from a dry run, which writes them) is LF-only and starts with the prelude.
    $steps = 'preflight', 'load', 'backup', 'migrate', 'app', 'rollback', 'prune'
    $out = Join-Path $sandbox 'steps'
    $run = Invoke-DryRun @('-AllowDirty', '-ScriptOutput', $out)
    $text = $run.Text
    if ($run.Code -ne 0) { throw "The dry run failed:`n$text" }
    foreach ($step in $steps) {
        $file = Join-Path $out "$step.sh"
        if (-not (Test-Path -LiteralPath $file)) { throw "The dry run wrote no script for '$step'." }
        $bytes = [IO.File]::ReadAllBytes($file)
        if ($bytes -contains 13) { throw "The '$step' script contains a carriage return." }
        if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF) { throw "The '$step' script starts with a BOM." }
        $content = [IO.File]::ReadAllText($file)
        if (-not $content.StartsWith("set -eu`n") -or -not $content.EndsWith("main </dev/null`n")) { throw "The '$step' script is not complete." }
    }
    # The dry run still lists every step and the prelude.
    foreach ($heading in @('== build', '== preflight', '== upload', '== load', '== backup', '== migrate', '== app', '== rollback', '== prune',
            'Every NAS step starts with this prelude', 'Dry run finished')) {
        if (-not $text.Contains($heading)) { throw "The dry run output lacks '$heading'." }
    }
    $sh = @('C:\Program Files\Git\bin\sh.exe', 'C:\Program Files\Git\usr\bin\sh.exe') | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($sh) {
        foreach ($step in $steps) {
            & $sh -n (Join-Path $out "$step.sh")
            if ($LASTEXITCODE -ne 0) { throw "sh -n rejected the '$step' script." }
        }
    } else { Write-Host 'Skipped sh -n: Git for Windows sh.exe was not found.' }

    # 3. The bytes that reach the remote command's standard input are exactly the LF script (no CRLF added on the way),
    #    arguments with spaces and quotes arrive intact, and output lines and the exit code come back.
    $received = Join-Path $sandbox 'stdin with space.bin'
    $fake = 'param([string] $path, [string] $note) $in = [Console]::OpenStandardInput(); $file = [IO.File]::Create($path); ' +
        '$in.CopyTo($file); $file.Dispose(); [Console]::Out.Write("NOTE=$note`r`nDONE=1`n"); exit 7'
    $fakeFile = Join-Path $sandbox 'fake ssh.ps1'
    [IO.File]::WriteAllText($fakeFile, $fake)
    $sent = New-NasScript ([IO.File]::ReadAllText((Join-Path $out 'preflight.sh'))) 'echo extra'
    $result = Invoke-NasProcess 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $fakeFile, $received, 'a "quoted" value\') $sent
    $bytes = [IO.File]::ReadAllBytes($received)
    if ($bytes -contains 13) { throw 'A carriage return reached the remote standard input.' }
    if ([Text.Encoding]::UTF8.GetString($bytes) -ne $sent) { throw 'The remote standard input differs from the script.' }
    if ($result.ExitCode -ne 7) { throw "Exit code $($result.ExitCode) instead of 7." }
    if (($result.Lines -join '|') -ne 'NOTE=a "quoted" value\|DONE=1') { throw "Unexpected output lines: $($result.Lines -join '|')" }

    # 4. -SkipBuild reuses an archive only when its SHA-256 matches.
    $archive = Join-Path $sandbox 'homeautomation-0123456789.tar.gz'
    [IO.File]::WriteAllBytes($archive, [byte[]](1..200))
    if (-not (Test-ImageArchive $archive).Contains('.sha256 does not exist')) { throw 'A missing checksum file was accepted.' }
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$archive.sha256", "$hash  homeautomation-0123456789.tar.gz`n")
    if ($null -ne (Test-ImageArchive $archive)) { throw 'A matching archive was refused.' }
    [IO.File]::WriteAllBytes($archive, [byte[]](1..201))
    if (-not (Test-ImageArchive $archive).Contains('does not match')) { throw 'A changed archive was accepted.' }

    # -SkipBuild -ImageTag with no such archive stops before anything else (dry run, so nothing could be touched anyway).
    $run = Invoke-DryRun @('-SkipBuild', '-ImageTag', 'ffffffffff')
    if ($run.Code -eq 0 -or -not $run.Text.Contains('Cannot reuse homeautomation:ffffffffff')) { throw "-ImageTag without an archive was not refused:`n$($run.Text)" }
    if ($run.Text.Contains('== preflight')) { throw 'The run went on after refusing the archive.' }
    $run = Invoke-DryRun @('-ImageTag', 'ffffffffff')
    if ($run.Code -eq 0 -or -not $run.Text.Contains('-ImageTag is used with -SkipBuild')) { throw "-ImageTag without -SkipBuild was accepted:`n$($run.Text)" }

    # -SkipBuild reuses a valid archive of the given tag and goes on to the NAS steps (dry run).
    $artifacts = Join-Path $root 'artifacts\synology'
    $reuseTag = 'abcdef0123'
    $reused = Join-Path $artifacts "homeautomation-$reuseTag.tar.gz"
    if (Test-Path -LiteralPath $reused) { throw "Refusing to overwrite $reused." }
    New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
    try {
        [IO.File]::WriteAllBytes($reused, [byte[]](1..64))
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $reused).Hash.ToLowerInvariant()
        [IO.File]::WriteAllText("$reused.sha256", "$hash  homeautomation-$reuseTag.tar.gz`n")
        $run = Invoke-DryRun @('-SkipBuild', '-ImageTag', $reuseTag)
        if ($run.Code -ne 0 -or -not $run.Text.Contains('(not rebuilt)') -or $run.Text.Contains('[dry run] docker build') -or
            -not $run.Text.Contains("homeautomation:$reuseTag")) { throw "-SkipBuild did not reuse the archive:`n$($run.Text)" }
    } finally {
        Remove-Item -LiteralPath $reused, "$reused.sha256" -ErrorAction SilentlyContinue
    }

    Write-Host 'synology-deploy tests passed.'
} finally {
    Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue
}
