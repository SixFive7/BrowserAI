// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static BrowserAI.Interop.Kernel32;

namespace BrowserAI.Interop;

/// <summary>
/// One process that is held open: its pid, its creation time and its program, as they were read from the
/// handle that keeps the pid from being reused for as long as this object lives.
/// </summary>
/// <remarks>
/// <para>
/// What can be done with it is what <see cref="BrowserProcesses"/> opened it for, and Windows refuses the
/// rest. One from <see cref="BrowserProcesses.ScanFor"/> or <see cref="BrowserProcesses.OpenToEnd"/> can be
/// ended and not waited on. One from a method that holds can be waited on and never be ended.
/// </para>
/// <para>
/// Wait on it through <see cref="HandleWaits.WhenSignaledAsync(WaitHandle, TimeSpan, CancellationToken)"/>,
/// which blocks no thread.
/// </para>
/// </remarks>
internal sealed class HeldProcess : WaitHandle
{
    internal HeldProcess(int processId, long createdFileTime, string imagePath, SafeWaitHandle handle)
    {
        ProcessId = processId;
        CreatedFileTime = createdFileTime;
        ImagePath = imagePath;
        SafeWaitHandle = handle;
    }

    /// <summary>Its pid. The open handle keeps it from being reused.</summary>
    public int ProcessId { get; }

    /// <summary>Its creation time, which with the pid is its identity.</summary>
    public long CreatedFileTime { get; }

    /// <summary>The full path of its executable, or nothing when Windows would not say.</summary>
    public string ImagePath { get; }

    /// <summary>Whether the handle still names the process that was found, by its creation time.</summary>
    public bool IsStillTheProcessThatWasFound() =>
        GetProcessTimes(SafeWaitHandle, out var created, out _, out _, out _) && created == CreatedFileTime;

    /// <summary>Ends the process, after one more check that it is still the one that was found.</summary>
    /// <param name="refusal">Why nothing was ended, when nothing was.</param>
    /// <returns>Whether the process was ended.</returns>
    public bool TryTerminate(out string? refusal)
    {
        if (!IsStillTheProcessThatWasFound())
        {
            refusal = $"pid {ProcessId} is no longer the process that was found: its creation time has changed, so the pid now names something else. Nothing was ended";
            return false;
        }

        if (!TerminateProcess(SafeWaitHandle, 1))
        {
            refusal = new Win32Exception(Marshal.GetLastPInvokeError()).Message;
            return false;
        }

        refusal = null;
        return true;
    }

    /// <summary>
    /// Its exit code, or <see langword="null"/> when it cannot be read. Ask only once the handle is
    /// signalled.
    /// </summary>
    /// <remarks>
    /// A browser whose window a person closes ends with 0; a crash or a kill leaves another code.
    /// </remarks>
    public int? ExitCodeOnceEnded() =>
        GetExitCodeProcess(SafeWaitHandle, out var code) ? unchecked((int)code) : null;

    /// <summary>
    /// When it ended, or <see langword="null"/> when it cannot be read. Ask only once the handle is signalled:
    /// Windows gives no meaning to the time before.
    /// </summary>
    public DateTimeOffset? EndedAt() =>
        GetProcessTimes(SafeWaitHandle, out _, out var ended, out _, out _) && ended > 0 ? DateTimeOffset.FromFileTime(ended).ToUniversalTime() : null;

    /// <summary>
    /// Whether it has ended, asked without waiting, and its exit code when it has.
    /// <see langword="false"/> also when the code cannot be read.
    /// </summary>
    /// <remarks>
    /// A process that ends with the very code <see cref="StillActive"/> reads as running, a limit of
    /// <see cref="GetExitCodeProcess"/>.
    /// </remarks>
    public bool HasEnded(out int? exitCode)
    {
        if (GetExitCodeProcess(SafeWaitHandle, out var code) && code is not StillActive)
        {
            exitCode = unchecked((int)code);
            return true;
        }

        exitCode = null;
        return false;
    }
}
