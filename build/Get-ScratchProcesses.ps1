# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Names every process that runs from the suite's scratch folder.

.DESCRIPTION
    Part of the clearance's eighth reading, build/Get-ClearanceSnapshot.ps1, which prints
    what this writes. A real-installer arm installs into a scratch folder, and the Task
    Scheduler starts the background of that install, so the background is in no job of the
    suite: it outlives a test host that is ended, with the node and the browser it started.

    One line per process, with its pid, its creation time in UTC and its full image path,
    marked as one that must be absent, and a line under it that ends that process. The
    processes are chosen by their full image path and never by an image name.

    The path is the one Windows itself keeps of the process, asked through a handle to it,
    so a process that was created suspended and never ran is named like any other. WMI's
    ExecutablePath and the Path of a .NET Process are both empty for such a one, because both read
    it out of the process's own memory, which nothing has filled in yet.

    With none, the one line `  none`. A process Windows does not let this user open is not
    seen, such as one of another user's. A process that runs no file has no path and is not
    one of the suite's: System and Memory Compression are two.

    It ends nothing unless it is told to: the lines are printed, never run.

.PARAMETER Scratch
    The folder, `%LOCALAPPDATA%\BrowserAI-test-scratch` unless a caller names another.

.PARAMETER End
    What the printed line passes: the pid of the one process to end. The process is held
    open and ended only while its creation time is -Created and its path is -Image, both
    read through that one handle, so a pid that Windows gave to another process since then
    ends nothing. The call returns once the process has gone.

.PARAMETER Created
    The creation time the process must have, as a FILETIME.

.PARAMETER Image
    The full image path the process must have.
#>
[CmdletBinding(DefaultParameterSetName = 'List')]
param(
    [Parameter(ParameterSetName = 'List')]
    [string] $Scratch = (Join-Path ([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::LocalApplicationData, [System.Environment+SpecialFolderOption]::DoNotVerify)) 'BrowserAI-test-scratch'),

    [Parameter(ParameterSetName = 'End', Mandatory)]
    [int] $End,

    [Parameter(ParameterSetName = 'End', Mandatory)]
    [long] $Created,

    [Parameter(ParameterSetName = 'End', Mandatory)]
    [string] $Image
)

$ErrorActionPreference = 'Stop'

if (-not ('BrowserAI.Build.HeldProcess' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BrowserAI.Build
{
    /// <summary>One process held open: its creation time, whether it has ended, and its path.</summary>
    public sealed class HeldProcess : IDisposable
    {
        private const uint Terminate = 0x0001;
        private const uint Synchronize = 0x00100000;
        private const uint QueryLimitedInformation = 0x1000;

        private IntPtr _handle;

        private HeldProcess(IntPtr handle) { _handle = handle; }

        /// <summary>Opens a process to read it, or answers null when Windows does not let this user.</summary>
        public static HeldProcess Read(int processId) { return Open(QueryLimitedInformation, processId); }

        /// <summary>Opens a process to read and end it, or answers null when Windows does not let this user.</summary>
        public static HeldProcess ReadAndEnd(int processId) { return Open(QueryLimitedInformation | Terminate | Synchronize, processId); }

        private static HeldProcess Open(uint access, int processId)
        {
            var handle = OpenProcess(access, false, processId);
            return handle == IntPtr.Zero ? null : new HeldProcess(handle);
        }

        /// <summary>The creation time as a FILETIME, or zero for a process that has ended.</summary>
        public long CreatedWhileRunning()
        {
            long created, exited, kernel, user;
            if (!GetProcessTimes(_handle, out created, out exited, out kernel, out user)) { throw new Win32Exception(); }
            return exited == 0 ? created : 0;
        }

        /// <summary>The full path of the image, or null for a process that has ended or runs no file.</summary>
        public string Path()
        {
            var buffer = new char[32768];
            var length = (uint)buffer.Length;
            return QueryFullProcessImageNameW(_handle, 0, buffer, ref length) ? new string(buffer, 0, (int)length) : null;
        }

        /// <summary>Ends it, and answers whether it had gone within the time given.</summary>
        public bool EndAndWait(uint milliseconds)
        {
            if (!TerminateProcess(_handle, 1)) { throw new Win32Exception(); }
            return WaitForSingleObject(_handle, milliseconds) == 0;
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero) { CloseHandle(_handle); _handle = IntPtr.Zero; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] path, ref uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
'@
}

if ($PSCmdlet.ParameterSetName -eq 'End') {
    $held = [BrowserAI.Build.HeldProcess]::ReadAndEnd($End)
    if ($null -eq $held) { "pid $End is not there, or Windows does not let this user end it: nothing was ended"; return }
    try {
        if ($held.CreatedWhileRunning() -ne $Created -or $held.Path() -cne $Image) {
            "pid $End is not the process this line was printed for: nothing was ended"
            return
        }

        if (-not $held.EndAndWait(30000)) { throw "pid $End was ended and had not gone 30 seconds later" }
        "pid $End has ended"
    }
    finally {
        $held.Dispose()
    }

    return
}

$under = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($Scratch)) + '\'
$found = [System.Collections.Generic.List[object]]::new()

foreach ($process in [System.Diagnostics.Process]::GetProcesses()) {
    $id = $process.Id
    $process.Dispose()

    # One that Windows does not let this user open is not seen, and one that ended since it
    # was listed is not left behind.
    $held = [BrowserAI.Build.HeldProcess]::Read($id)
    if ($null -eq $held) { continue }
    try {
        # The path first, so that one with no path because it ended in between is read as ended.
        $path = $held.Path()
        $created = $held.CreatedWhileRunning()
        if ($created -ne 0 -and $path -and $path.StartsWith($under, [System.StringComparison]::OrdinalIgnoreCase)) {
            $found.Add([pscustomobject]@{ Id = $id; Created = $created; Path = $path })
        }
    }
    finally {
        $held.Dispose()
    }
}

$quoted = { param([string] $text) "'" + $text.Replace("'", "''") + "'" }

foreach ($left in ($found | Sort-Object Path, Id)) {
    '  pid {0} created {1} {2} <<< MUST BE ABSENT' -f $left.Id, [System.DateTime]::FromFileTimeUtc($left.Created).ToString('o', [System.Globalization.CultureInfo]::InvariantCulture), $left.Path
    '  remove with: & {0} -End {1} -Created {2} -Image {3}' -f (& $quoted $PSCommandPath), $left.Id, $left.Created, (& $quoted $left.Path)
}

if ($found.Count -eq 0) { '  none' }
