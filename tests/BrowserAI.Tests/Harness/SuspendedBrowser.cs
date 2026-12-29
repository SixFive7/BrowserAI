// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using BrowserAI.Interop;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Holds the browser of a test's own job suspended until it is disposed, for a test that needs
/// a call to meet a browser that does not answer.
/// </summary>
/// <remarks>
/// A process is chosen by the job and its full image path. Whether it is in the job is read
/// again once its handle is open, so that a reused pid is not suspended.
/// </remarks>
internal sealed partial class SuspendedBrowser : IDisposable
{
    private const uint ProcessSuspendResume = 0x0800;

    private readonly List<SafeProcessHandle> _held;

    private SuspendedBrowser(List<SafeProcessHandle> held) => _held = held;

    /// <summary>How many processes are held.</summary>
    public int Count => _held.Count;

    /// <summary>Suspends every process of the job that runs the executable.</summary>
    public static SuspendedBrowser Of(Func<IReadOnlyList<int>> jobProcessIds, string executable)
    {
        ArgumentNullException.ThrowIfNull(jobProcessIds);
        ArgumentNullException.ThrowIfNull(executable);

        var inTheJob = jobProcessIds().ToHashSet();
        var browser = BrowserProcesses.RunningFrom(BrowserAiPaths.BrowsersDirectory)
            .Where(process => inTheJob.Contains(process.ProcessId)
                && string.Equals(process.ImagePath, executable, StringComparison.OrdinalIgnoreCase))
            .Select(process => process.ProcessId)
            .ToList();

        var held = new List<SafeProcessHandle>();

        foreach (var processId in browser)
        {
            var handle = OpenProcess(ProcessSuspendResume, inheritHandle: false, (uint)processId);

            // Still in the job while its handle is open, so the pid was not reused.
            if (handle.IsInvalid || !jobProcessIds().Contains(processId))
            {
                handle.Dispose();
                continue;
            }

            _ = NtSuspendProcess(handle);
            held.Add(handle);
        }

        return new SuspendedBrowser(held);
    }

    /// <summary>Lets every held process run again.</summary>
    public void Dispose()
    {
        foreach (var handle in _held)
        {
            _ = NtResumeProcess(handle);
            handle.Dispose();
        }

        _held.Clear();
    }

    // Every P/Invoke in this repository loads from System32 only (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtSuspendProcess(SafeProcessHandle processHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtResumeProcess(SafeProcessHandle processHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);
}
