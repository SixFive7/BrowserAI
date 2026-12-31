// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What a live process was started with, read from outside by pid: its image path and its
/// command line. A Playwright that drops a setting says nothing, so only the browser's own command
/// line says whether the sandbox is on.
/// </summary>
/// <remarks>
/// Class 60 of <c>NtQueryInformationProcess</c> needs only
/// <c>PROCESS_QUERY_LIMITED_INFORMATION</c> and reads no memory of the process.
/// </remarks>
internal static partial class ProcessCommandLine
{
    private const uint ProcessQueryLimitedInformation = 0x00001000;
    private const int ProcessCommandLineInformation = 60;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);

    /// <summary>The full image path of a live process, or <see langword="null"/> when it is gone or cannot be read.</summary>
    public static string? ImagePathOf(int processId)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            return null;
        }

        var buffer = new char[32768];
        var size = buffer.Length;

        return QueryFullProcessImageNameW(handle, 0, ref buffer[0], ref size)
            ? new string(buffer, 0, size)
            : null;
    }

    /// <summary>The command line of a live process, or <see langword="null"/> when it is gone or cannot be read.</summary>
    public static string? Of(int processId)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            return null;
        }

        // The first call answers the size. Chromium's switches run to well over 4 KB, so a
        // fixed buffer would cut them off.
        var length = 0;
        var status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, nint.Zero, 0, ref length);

        if (status is not (StatusInfoLengthMismatch or StatusBufferTooSmall) || length <= 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal(length);

        try
        {
            status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, length, ref length);

            if (status < 0)
            {
                // The process can end between the two calls, and then Windows does not answer the size any more either.
                var again = 0;

                if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, nint.Zero, 0, ref again) is not (StatusInfoLengthMismatch or StatusBufferTooSmall))
                {
                    return null;
                }

                throw new Win32Exception(
                    $"NtQueryInformationProcess(ProcessCommandLineInformation) failed for pid {processId} with 0x{status:X8}.");
            }

            // UNICODE_STRING on x64: Length in bytes, MaximumLength, four bytes of padding, Buffer.
            var bytes = (ushort)Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, 8);

            return bytes is 0 || text == nint.Zero ? string.Empty : Marshal.PtrToStringUni(text, bytes / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(
        SafeProcessHandle hProcess,
        uint dwFlags,
        ref char lpExeName,
        ref int lpdwSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(
        SafeProcessHandle processHandle,
        int processInformationClass,
        nint processInformation,
        int processInformationLength,
        ref int returnLength);
}
