// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Which process hosts a Windows service, asked of the service control manager by the
/// service's name. The Task Scheduler's <c>svchost.exe</c> cannot be opened by an ordinary
/// user, so its image cannot be read to recognise it.
/// </summary>
internal static partial class ServiceHost
{
    private const uint ManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int StatusProcessInfo = 0;

    /// <summary>The size of <c>SERVICE_STATUS_PROCESS</c>: nine four-byte fields.</summary>
    private const int StatusProcessBytes = 36;

    /// <summary>Where <c>dwProcessId</c> sits in it: the eighth field.</summary>
    private const int ProcessIdOffset = 28;

    /// <summary>The pid of the process that hosts a service, or zero when it is not running.</summary>
    public static int ProcessIdOf(string service)
    {
        var manager = OpenSCManagerW(null, null, ManagerConnect);

        if (manager == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The service control manager could not be opened.");
        }

        try
        {
            var handle = OpenServiceW(manager, service, ServiceQueryStatus);

            if (handle == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"The service '{service}' could not be opened.");
            }

            try
            {
                var status = new byte[StatusProcessBytes];

                return QueryServiceStatusEx(handle, StatusProcessInfo, status, (uint)status.Length, out _)
                    ? BinaryPrimitives.ReadInt32LittleEndian(status.AsSpan(ProcessIdOffset))
                    : throw new Win32Exception(Marshal.GetLastPInvokeError(), $"The service '{service}' did not say which process hosts it.");
            }
            finally
            {
                _ = CloseServiceHandle(handle);
            }
        }
        finally
        {
            _ = CloseServiceHandle(manager);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenServiceW(nint manager, string serviceName, uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", EntryPoint = "QueryServiceStatusEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatusEx(nint service, int infoLevel, [Out] byte[] buffer, uint bufferSize, out uint bytesNeeded);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", EntryPoint = "CloseServiceHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);
}
