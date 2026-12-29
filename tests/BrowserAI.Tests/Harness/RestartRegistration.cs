// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Whether a live process has asked Windows to start it again after a crash or an update.
/// Playwright's browser command line is longer than the 1,023 characters
/// <c>RegisterApplicationRestart</c> takes, so the registration fails and Windows brings no
/// session's browser back. A shorter command line would change that, so the running process
/// is asked. See <c>internals/kb/chromium/resurrection.md</c>.
/// </summary>
internal static partial class RestartRegistration
{
    /// <summary><c>HRESULT_FROM_WIN32(ERROR_NOT_FOUND)</c>: no registration, the healthy answer.</summary>
    public const int NotRegistered = unchecked((int)0x80070490);

    /// <summary>The process had exited when it was asked. No <c>HRESULT</c> of this call has this value.</summary>
    public const int Gone = int.MaxValue;

    private const uint ProcessQueryInformation = 0x00000400;
    private const uint ProcessVmRead = 0x00000010;

    /// <summary><c>ERROR_INVALID_PARAMETER</c>, what <c>OpenProcess</c> answers for a pid no process has.</summary>
    private const int InvalidParameter = 87;

    /// <summary>
    /// The raw <c>HRESULT</c> for a process: <see cref="NotRegistered"/>, <c>S_OK</c> when a
    /// registration exists, or <see cref="Gone"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The process is there and could not be opened.</exception>
    public static int Of(int processId)
    {
        // PROCESS_VM_READ too, because the answer comes out of the target's memory. Without it the
        // call fails with an error that reads like "not registered".
        using var handle = OpenProcess(ProcessQueryInformation | ProcessVmRead, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();

            // Nothing holds the exited process, so its pid opens nothing. Any other error comes from
            // a process that is there.
            if (error is InvalidParameter)
            {
                return Gone;
            }

            throw new InvalidOperationException(
                $"Process {processId} could not be opened to read its restart registration (Win32 {error}). A closed answer is not the same as 'not registered'.");
        }

        uint size = 0;
        var result = GetApplicationRestartSettings(handle, nint.Zero, ref size, out _);

        // The same handle, so that the answer and the exit are about one process.
        var gone = result == PartialCopy && GetExitCodeProcess(handle, out var exitCode) && exitCode != StillActive;

        GC.KeepAlive(handle);
        return gone ? Gone : result;
    }

    /// <summary><c>HRESULT_FROM_WIN32(ERROR_PARTIAL_COPY)</c>, what an exited process answers.</summary>
    private const int PartialCopy = unchecked((int)0x8007012B);

    /// <summary><c>STILL_ACTIVE</c>, the exit code of a process that runs.</summary>
    private const uint StillActive = 259;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeProcessHandle hProcess, out uint lpExitCode);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial int GetApplicationRestartSettings(
        SafeProcessHandle hProcess,
        nint pwzCommandline,
        ref uint pcchSize,
        out uint pdwFlags);
}
