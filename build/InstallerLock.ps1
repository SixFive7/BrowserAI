# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Takes or lets go of `.work/installer.lock` for a gate driver.

.DESCRIPTION
    One lock for this checkout and all its worktrees, so that two gates never install
    over each other.
    The suite takes it when a session starts (tests/BrowserAI.Tests/Harness/InstallerLock.cs).
    A gate driver takes it earlier, before its first clearance snapshot, and passes the
    token on in BROWSERAI_INSTALLER_LOCK_HELD, so the test host it starts knows the
    holder and does not wait for it.

    The rules are the same in both:
      - the file is created with CreateNew and holds one line, the holder's pid and its
        creation time as a FILETIME;
      - a file whose holder is gone is taken over;
      - a live holder is waited for, and after the wait this script exits 1 naming it;
      - the holder deletes the file, and only a file that still names it.

    `-Take` prints the token on stdout and nothing else. The holder is a pid the caller
    names, which has to live for the whole gate: `$PID` for a PowerShell driver, the
    Windows pid of the bash process for a Git Bash one.

.PARAMETER Take
    Take the lock for -HolderPid, waiting for a live holder.

.PARAMETER Release
    Let the lock go, when it still names -HolderPid.

.PARAMETER HolderPid
    The Windows pid of the process that holds it.

.PARAMETER Path
    The lock file. Defaults to the main checkout's `.work/installer.lock`.

.PARAMETER WaitSeconds
    How long to wait for a live holder. Defaults to thirty minutes, the suite's
    TestDefaults.InstallerLockWait.

.EXAMPLE
    $token = & build/InstallerLock.ps1 -Take -HolderPid $PID
#>
[CmdletBinding()]
param(
    [switch] $Take,
    [switch] $Release,
    [Parameter(Mandatory)] [int] $HolderPid,
    [string] $Path,
    [int] $WaitSeconds = 1800)

$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'

if (-not $Path) {
    $root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

    # In a linked worktree .git is a file that names its git folder, whose `commondir`
    # names the main checkout's. All checkouts share one lock.
    $dotGit = Join-Path $root '.git'
    if (Test-Path -LiteralPath $dotGit -PathType Leaf) {
        $pointer = (Get-Content -LiteralPath $dotGit -Raw).Trim()
        if ($pointer -match '^gitdir:\s*(?<dir>.+)$') {
            $gitDirectory = [System.IO.Path]::GetFullPath($Matches['dir'].Trim(), $root)
            $commonFile = Join-Path $gitDirectory 'commondir'
            if (Test-Path -LiteralPath $commonFile) {
                $common = [System.IO.Path]::GetFullPath((Get-Content -LiteralPath $commonFile -Raw).Trim(), $gitDirectory)
                $root = Split-Path -Parent ([System.IO.Path]::TrimEndingDirectorySeparator($common))
            }
        }
    }

    $Path = Join-Path $root '.work' 'installer.lock'
}

function Get-CreationFileTime([int] $ProcessId) {
    $process = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if (-not $process) { return $null }
    try { return $process.StartTime.ToFileTimeUtc() } catch { return $null }
}

function Read-Holder([string] $Text) {
    if ($Text -notmatch '\bpid(?:=|\s)(?<pid>\d+)') { return $null }
    $holder = [pscustomobject]@{ Pid = [int] $Matches['pid']; Created = $null }
    if ($Text -match '\bcreated=(?<created>\d+)') { $holder.Created = [long] $Matches['created'] }
    return $holder
}

function Test-Alive($Holder) {
    $created = Get-CreationFileTime $Holder.Pid
    if ($null -eq $created) { return $false }
    if ($null -eq $Holder.Created) { return $true }
    return $created -eq $Holder.Created
}

function Read-Lock {
    try {
        $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
        try { return (New-Object System.IO.StreamReader($stream)).ReadToEnd() } finally { $stream.Dispose() }
    }
    catch [System.IO.FileNotFoundException] { return $null }
    catch [System.IO.DirectoryNotFoundException] { return $null }
}

$created = Get-CreationFileTime $HolderPid
if ($null -eq $created) {
    [Console]::Error.WriteLine("There is no live process $HolderPid to hold the installer lock.")
    exit 2
}

$token = "pid=$HolderPid created=$created"

if ($Release) {
    $text = Read-Lock
    if ($null -ne $text) {
        $holder = Read-Holder $text
        if ($holder -and $holder.Pid -eq $HolderPid -and $holder.Created -eq $created) {
            Remove-Item -LiteralPath $Path -Force
            [Console]::Error.WriteLine("Let go of $Path ($token).")
        }
        else {
            [Console]::Error.WriteLine("$Path names '$($text.Trim())' and not $token, so it is not this holder's to let go.")
        }
    }
    exit 0
}

if (-not $Take) {
    [Console]::Error.WriteLine('Pass -Take or -Release.')
    exit 2
}

$deadline = (Get-Date).AddSeconds($WaitSeconds)
$null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path)

while ($true) {
    $text = Read-Lock

    if ($null -eq $text) {
        try {
            $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::Read -bor [System.IO.FileShare]::Delete)
            try {
                $bytes = [System.Text.Encoding]::UTF8.GetBytes("holder=gate $token at=$((Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))`n")
                $stream.Write($bytes, 0, $bytes.Length)
            }
            finally {
                $stream.Dispose()
            }

            [Console]::Error.WriteLine("Took $Path ($token).")
            Write-Output $token
            exit 0
        }
        catch [System.IO.IOException] {
            continue
        }
    }

    $holder = Read-Holder $text

    if ($holder -and $holder.Pid -eq $HolderPid -and $holder.Created -eq $created) {
        # Taking it twice is taking it once.
        Write-Output $token
        exit 0
    }

    # Gone since the read, so look again.
    $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if (-not $item) { continue }

    # A file without a holder is one being written; after ten seconds it is left over. The
    # suite's reader waits as long.
    $age = (Get-Date).ToUniversalTime() - $item.LastWriteTimeUtc
    $stale = if ($holder) { -not (Test-Alive $holder) } else { $age.TotalSeconds -ge 10 }

    if ($stale) {
        if ((Read-Lock) -eq $text) {
            Remove-Item -LiteralPath $Path -Force
            [Console]::Error.WriteLine("Removed a stale $Path ('$($text.Trim())'): its holder is gone.")
        }
        continue
    }

    if ((Get-Date) -ge $deadline) {
        [Console]::Error.WriteLine("'$($text.Trim())' held $Path for the whole wait of $WaitSeconds s. Nothing was run.")
        exit 1
    }

    Start-Sleep -Seconds 2
}
