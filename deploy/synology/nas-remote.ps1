<#
.SYNOPSIS
Shared helpers for deploy.ps1: build the shell script for one NAS step, send it over SSH, and check an image archive.

.DESCRIPTION
Dot-source this file; it defines functions only.

The NAS runs every step with /bin/sh, which rejects a carriage return ($'\r': command not found). Two sources put one
there: the here-strings in this CRLF .ps1 file, and Windows PowerShell 5.1 itself, which appends CRLF to a string piped
to a native command ($script | ssh ...). So New-NasScript removes every CR, and Invoke-NasProcess writes the script's
bytes (UTF-8 without BOM) straight to ssh's standard input instead of using the PowerShell pipeline.
#>

function New-NasScript([string] $prelude, [string] $body) {
    # sh -s reads the script from stdin. The body runs as a function with stdin from /dev/null, so commands such as
    # "docker compose run" cannot swallow the rest of the script.
    $script = $prelude.TrimEnd() + "`n`nmain() {`n" + $body.Trim() + "`n}`nmain </dev/null`n"
    return $script -replace "`r", ''
}

function ConvertTo-NativeArgument([string] $value) {
    # Windows command-line quoting (CommandLineToArgvW rules), for ProcessStartInfo.Arguments in Windows PowerShell 5.1.
    if ($value -and $value -notmatch '[\s"]') { return $value }
    $builder = [System.Text.StringBuilder]::new('"')
    $slashes = 0
    foreach ($char in $value.ToCharArray()) {
        if ($char -eq '\') { $slashes++; continue }
        if ($char -eq '"') { [void] $builder.Append([char] '\', 2 * $slashes + 1) }
        elseif ($slashes) { [void] $builder.Append([char] '\', $slashes) }
        $slashes = 0
        [void] $builder.Append($char)
    }
    [void] $builder.Append([char] '\', 2 * $slashes).Append('"')
    return $builder.ToString()
}

function Invoke-NasProcess([string] $fileName, [string[]] $arguments, [string] $script) {
    # Returns the exit code and the standard output lines. Standard error is not redirected: it goes to this console.
    $info = [System.Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $fileName
    $info.Arguments = ($arguments | ForEach-Object { ConvertTo-NativeArgument $_ }) -join ' '
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false)
    $process = [System.Diagnostics.Process]::Start($info)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $bytes = [System.Text.UTF8Encoding]::new($false).GetBytes(($script -replace "`r", ''))
        $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
        $process.StandardInput.BaseStream.Flush()
        $process.StandardInput.Close()
        $text = $output.GetAwaiter().GetResult()
        $process.WaitForExit()
        $lines = @(($text -replace "`r", '').Split("`n") | Where-Object { $_ -ne '' })
        return [pscustomobject]@{ ExitCode = $process.ExitCode; Lines = $lines }
    } finally {
        $process.Dispose()
    }
}

function Test-ImageArchive([string] $archive) {
    # $null when the archive and its .sha256 (sha256sum format, written by build-image.ps1) exist and agree;
    # otherwise the reason.
    if (-not (Test-Path -LiteralPath $archive)) { return "$archive does not exist" }
    $sumFile = "$archive.sha256"
    if (-not (Test-Path -LiteralPath $sumFile)) { return "$sumFile does not exist" }
    $expected = ([System.IO.File]::ReadAllText($sumFile) -split '\s+')[0].ToLowerInvariant()
    if ($expected -notmatch '^[0-9a-f]{64}$') { return "$sumFile has no SHA-256 value" }
    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant()
    if ($actual -ne $expected) { return "the SHA-256 of $archive does not match $sumFile" }
    return $null
}
