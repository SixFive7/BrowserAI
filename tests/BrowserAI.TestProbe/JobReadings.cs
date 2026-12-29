// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using BrowserAI.Interop;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.TestProbe;

/// <summary>
/// What Windows says about a job of the product's and about a process in a job, for the questions that only
/// the tests ask.
/// </summary>
internal static partial class JobReadings
{
    /// <summary>Lets a member leave the job on request. The product never sets it.</summary>
    public const uint BreakawayOk = 0x00000800;

    /// <summary>Lets a member leave the job silently. The product never sets it.</summary>
    public const uint SilentBreakawayOk = 0x00001000;

    private const int JobObjectBasicUiRestrictionsClass = 4;
    private const uint HandleFlagInherit = 0x00000001;

    extension(JobObject job)
    {
        /// <summary>The job's UI restrictions, which must stay zero: jobs nest only when neither has any.</summary>
        public uint UiRestrictions =>
            // JOBOBJECT_BASIC_UI_RESTRICTIONS is this one DWORD.
            QueryInformationJobObject(job.Handle, JobObjectBasicUiRestrictionsClass, out var restrictions, sizeof(uint), out _)
                ? restrictions
                : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read the job object's UI restrictions.");

        /// <summary>Whether a child would inherit this job's handle. It must be <see langword="false"/>.</summary>
        public bool HandleIsInheritable =>
            GetHandleInformation(job.Handle, out var flags)
                ? (flags & HandleFlagInherit) is not 0
                : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read the job handle's inheritance flag.");

        /// <summary>Whether a process is in this job. An error when Windows would not say, where the product takes that for no.</summary>
        public bool Contains(SafeProcessHandle process)
        {
            ArgumentNullException.ThrowIfNull(process);

            if (!IsProcessInJob(process, job.Handle.DangerousGetHandle(), out var result))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not ask whether a process belongs to the job.");
            }

            GC.KeepAlive(job);
            return result;
        }
    }

    /// <summary>Whether a process is in any job at all.</summary>
    public static bool IsInAnyJob(SafeProcessHandle process)
    {
        ArgumentNullException.ThrowIfNull(process);

        return IsProcessInJob(process, nint.Zero, out var result)
            ? result
            : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not ask whether a process belongs to a job.");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(
        SafeJobHandle hJob,
        int jobObjectInformationClass,
        out uint lpJobObjectInformation,
        uint cbJobObjectInformationLength,
        out uint lpReturnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetHandleInformation(SafeJobHandle hObject, out uint lpdwFlags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessInJob(
        SafeProcessHandle processHandle,
        nint jobHandle,
        [MarshalAs(UnmanagedType.Bool)] out bool result);
}
