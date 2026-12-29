// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using BrowserAI.Tests.Harness;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests;

/// <summary>
/// What the restart registration reader answers for a process that runs, for one that has exited
/// while a handle to it is open, for one that has exited and that nothing holds, and for one that
/// refuses to be opened.
/// </summary>
/// <remarks>
/// <c>GetApplicationRestartSettings</c> reads the registration out of the process's address space.
/// For a process that has exited with a handle still open it answers 0x8007012B, which is
/// <c>ERROR_PARTIAL_COPY</c>, and for a running one with no registration 0x80070490.
/// </remarks>
internal sealed partial class RestartRegistrationTests
{
    /// <summary>The test probe, which plays every process.</summary>
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary><c>ERROR_INVALID_PARAMETER</c>, what <c>OpenProcess</c> answers for a pid no process has.</summary>
    private const int InvalidParameter = 87;

    /// <summary>
    /// How many probes the test lets go of before it gives up finding a pid that no new process has
    /// taken.
    /// </summary>
    private const int LetGoAttempts = 5;

    [Test]
    public async Task AProcessThatHasExitedReadsAsGoneAndOneThatRunsReadsAsNotRegistered()
    {
        using var work = await ScratchDirectory.CreateAsync("restart-registration");
        using var scope = new JobObjectScope();

        var exited = await scope.LaunchAsync(ProbePath, work.Path, "say", "an exited probe");

        await Assert.That(await exited.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(RestartRegistration.Of(exited.Id)).IsEqualTo(RestartRegistration.Gone);

        var ready = Path.Combine(work.Path, "ready.json");
        var running = await scope.LaunchAsync(ProbePath, work.Path, "hold-file", Path.Combine(work.Path, "held.txt"), ready);

        await Assert.That(await AppearsWithinAsync(ready, TestDefaults.ProcessHang)).IsTrue()
            .Because($"the holding probe never wrote its ready file. It said: {await scope.SaidByAsync(running.Id)}");
        await Assert.That(RestartRegistration.Of(running.Id)).IsEqualTo(RestartRegistration.NotRegistered);
    }

    /// <summary>
    /// A process that has exited and that nothing holds reads as gone, and one that runs and refuses to
    /// be opened is still refused.
    /// </summary>
    /// <remarks>
    /// Once the last handle to an exited process closes, its pid opens no process at all and
    /// <c>OpenProcess</c> answers <c>ERROR_INVALID_PARAMETER</c>. The reader is asked only once an open of
    /// the pid answers that, so the order does not depend on luck.
    /// </remarks>
    [Test]
    public async Task AProcessThatHasExitedAndIsHeldByNothingReadsAsGoneAndOneThatRefusesIsStillRefused()
    {
        using var work = await ScratchDirectory.CreateAsync("restart-registration-let-go");

        var (letGo, how) = await LetGoOfAnExitedProbeAsync(work.Path);

        await Assert.That(letGo).IsNotNull().Because(how);
        await Assert.That(RestartRegistration.Of(letGo!.Value)).IsEqualTo(RestartRegistration.Gone).Because(how);

        using var scope = new JobObjectScope();

        var ready = Path.Combine(work.Path, "ready-refusing.json");
        var refusing = await scope.LaunchAsync(ProbePath, work.Path, "hold-file", Path.Combine(work.Path, "held-refusing.txt"), ready);

        await Assert.That(await AppearsWithinAsync(ready, TestDefaults.ProcessHang)).IsTrue()
            .Because($"the probe to be refused never wrote its ready file. It said: {await scope.SaidByAsync(refusing.Id)}");

        DenyEveryOpen(refusing.Id);

        var refused = Assert.Throws<InvalidOperationException>(() => _ = RestartRegistration.Of(refusing.Id));

        await Assert.That(refused.Message).Contains("(Win32 5)");
    }

    /// <summary>
    /// Starts a probe that exits at once, lets go of every handle this test holds to it, and waits
    /// until its pid opens no process. Returns the pid, or none, with what was found.
    /// </summary>
    private static async Task<(int? ProcessId, string How)> LetGoOfAnExitedProbeAsync(string directory)
    {
        var found = new List<string>();

        for (var attempt = 1; attempt <= LetGoAttempts; attempt++)
        {
            int pid;
            long created;

            using (var scope = new JobObjectScope())
            {
                var probe = await scope.LaunchAsync(ProbePath, directory, "say", $"a probe let go, attempt {attempt}");

                if (!await probe.WaitForExitAsync(TestDefaults.ProcessHang))
                {
                    return (null, $"attempt {attempt}: the probe never exited. It said: {await scope.SaidByAsync(probe.Id)}");
                }

                pid = probe.Id;

                // Read while the job's handle still holds the exited process, so that its pid still opens.
                created = ProcessIdentity.CreationTimeOf(pid);
            }

            // Every handle this test held to the probe closed with the job. Any other holder's goes in
            // milliseconds.
            var instead = await UntilNoProcessHasThePidAsync(pid, created, TestDefaults.ProcessHang);

            if (instead is null)
            {
                return (pid, $"pid {pid}, created {created}, exited and let go: an open of it answers ERROR_INVALID_PARAMETER (attempt {attempt})");
            }

            found.Add($"attempt {attempt}: pid {pid}, created {created}: {instead}");
        }

        return (null, string.Join(Environment.NewLine, found));
    }

    /// <summary>
    /// Waits until an open of a pid answers <c>ERROR_INVALID_PARAMETER</c>. Returns nothing then, or
    /// what the pid named instead: Windows can give the pid to a new process, which its creation time
    /// tells.
    /// </summary>
    private static async Task<string?> UntilNoProcessHasThePidAsync(int processId, long createdFileTime, TimeSpan patience)
    {
        using var deadline = new CancellationTokenSource(patience);

        while (true)
        {
            var error = ProcessIdentity.OpenProcessErrorFor(processId);

            if (error is InvalidParameter)
            {
                return null;
            }

            if (error is not 0)
            {
                return $"an open of the pid answered Win32 {error}, so another process has it";
            }

            long? creation = null;

            try
            {
                creation = ProcessIdentity.CreationTimeOf(processId);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Gone between the two opens. The next open says so.
            }

            if (creation is { } other && other != createdFileTime)
            {
                return $"the pid names a process created at {other}, which is not the probe";
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(5), deadline.Token);
            }
            catch (OperationCanceledException)
            {
                return $"the pid still opened the probe after {patience}";
            }
        }
    }

    /// <summary>
    /// Empties a process's access control list, so that an open of it is refused with
    /// <c>ERROR_ACCESS_DENIED</c>. The job's handle was granted before, so closing the job still ends
    /// the process.
    /// </summary>
    private static void DenyEveryOpen(int processId)
    {
        using var handle = OpenProcess(WriteDac, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            throw new InvalidOperationException($"Process {processId} could not be opened to change its access control list (Win32 {Marshal.GetLastPInvokeError()}).");
        }

        // An ACL with no entry: revision 2, eight bytes, no ACE.
        byte[] empty = [2, 0, 8, 0, 0, 0, 0, 0];

        var result = SetSecurityInfo(handle, SeKernelObject, DaclSecurityInformation, nint.Zero, nint.Zero, empty, nint.Zero);

        if (result is not 0)
        {
            throw new InvalidOperationException($"Process {processId}'s access control list could not be emptied (Win32 {result}).");
        }
    }

    /// <summary><c>WRITE_DAC</c>.</summary>
    private const uint WriteDac = 0x00040000;

    /// <summary><c>SE_KERNEL_OBJECT</c>.</summary>
    private const int SeKernelObject = 6;

    /// <summary><c>DACL_SECURITY_INFORMATION</c>.</summary>
    private const uint DaclSecurityInformation = 0x00000004;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll")]
    private static partial uint SetSecurityInfo(
        SafeProcessHandle handle,
        int objectType,
        uint securityInfo,
        nint psidOwner,
        nint psidGroup,
        byte[] pDacl,
        nint pSacl);

    /// <summary>Whether a file appears within a bound.</summary>
    private static async Task<bool> AppearsWithinAsync(string path, TimeSpan patience)
    {
        using var deadline = new CancellationTokenSource(patience);

        while (!File.Exists(path))
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
            }
            catch (OperationCanceledException)
            {
                return File.Exists(path);
            }
        }

        return true;
    }
}
