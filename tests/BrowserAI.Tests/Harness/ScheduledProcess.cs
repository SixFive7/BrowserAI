// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using BrowserAI.TestProbe;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What shows that the Task Scheduler started a process: its parent is the process that
/// hosts the scheduler's service, and it sits in a job. The host is a shared
/// <c>svchost.exe</c>, so it is asked of the service control manager by the service's name;
/// an image path does not say which service it runs. No elevation is needed.
/// </summary>
internal static partial class ScheduledProcess
{
    /// <summary>The Task Scheduler's service name.</summary>
    public const string ServiceName = "Schedule";

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int StatusProcessInfo = 0;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>The pid of the process that hosts the Task Scheduler's service.</summary>
    public static int ServiceProcessId()
    {
        var manager = OpenSCManagerW(null, null, ScManagerConnect);

        if (manager == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The service control manager could not be opened to read the Task Scheduler's pid.");
        }

        try
        {
            var service = OpenServiceW(manager, ServiceName, ServiceQueryStatus);

            if (service == nint.Zero)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"The service '{ServiceName}' could not be opened to read its pid.");
            }

            try
            {
                return QueryServiceStatusEx(service, StatusProcessInfo, out var status, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _)
                    ? (int)status.ProcessId
                    : throw new Win32Exception(Marshal.GetLastPInvokeError(), $"The status of '{ServiceName}' could not be read.");
            }
            finally
            {
                _ = CloseServiceHandle(service);
            }
        }
        finally
        {
            _ = CloseServiceHandle(manager);
        }
    }

    /// <summary>Whether a live process is in any job.</summary>
    public static bool IsInAnyJob(int processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);

        return process.IsInvalid
            ? throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not open process {processId} to ask whether it is in a job.")
            : JobReadings.IsInAnyJob(process);
    }

    /// <summary><c>SERVICE_STATUS_PROCESS</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManagerW(string? machine, string? database, uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenServiceW(nint manager, string serviceName, uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatusEx(nint service, int infoLevel, out ServiceStatusProcess buffer, uint bufferSize, out uint bytesNeeded);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);
}
