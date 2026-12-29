// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BrowserAI.TestProbe;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Reads from the kernel who started a process. A shell between BrowserAI and its child
/// shows in nothing but the parent pid: the MCP SDK's own stdio transport starts every
/// Windows command through <c>cmd.exe /c</c>, and the child still starts and answers.
/// </summary>
internal static partial class ParentProcess
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessBasicInformationClass = 0;

    /// <summary>The id of the process that started a live process.</summary>
    public static int IdOf(int processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);

        return process.IsInvalid
            ? throw CouldNotOpen(processId, Marshal.GetLastPInvokeError())
            : ParentOf(process, processId);
    }

    private static int ParentOf(SafeProcessHandle process, int processId)
    {
        var status = NtQueryInformationProcess(
            process,
            ProcessBasicInformationClass,
            out var information,
            Marshal.SizeOf<ProcessBasicInformation>(),
            out _);

        // Thrown, because a parent pid of zero would read as "no shell" and pass the test.
        return status < 0
            ? throw new InvalidOperationException(
                $"NtQueryInformationProcess failed with NTSTATUS 0x{status:X8} for process {processId}.")
            : (int)information.InheritedFromUniqueProcessId;
    }

    /// <summary>
    /// The id of the process that started this one, or <see langword="null"/> when it has gone,
    /// which a process from a listing can do before this reads it.
    /// <c>ERROR_ACCESS_DENIED</c> counts as gone: the pid now belongs to a process this user
    /// cannot open.
    /// </summary>
    public static int? IdOfUnlessGone(int processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);

        if (!process.IsInvalid)
        {
            return ParentOf(process, processId);
        }

        var error = Marshal.GetLastPInvokeError();

        return ProcessQueryVerdict.ForFailedOpen(error) is ProcessQueryVerdict.Verdict.Exited
            ? null
            : throw CouldNotOpen(processId, error);
    }

    private static Win32Exception CouldNotOpen(int processId, int error) =>
        new(error, $"Could not open process {processId.ToString(System.Globalization.CultureInfo.InvariantCulture)} to read its parent.");

    /// <summary>
    /// The image name, without extension, of the process that started this one, or
    /// <see langword="null"/> when that process has exited.
    /// </summary>
    public static string? ParentImageNameOf(int processId)
    {
        try
        {
            using var parent = Process.GetProcessById(IdOf(processId));
            return parent.ProcessName;
        }
        catch (ArgumentException)
        {
            // The parent has exited.
            return null;
        }
    }

    // The documented layout with its real C types: 48 bytes on x64.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public int ExitStatus;
        public nint PebBaseAddress;
        public nuint AffinityMask;
        public int BasePriority;
        public nuint UniqueProcessId;
        public nuint InheritedFromUniqueProcessId;
    }

    // System32 only (CA5392), or a DLL dropped beside the test host is loaded first.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(
        SafeProcessHandle processHandle,
        int processInformationClass,
        out ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);
}
