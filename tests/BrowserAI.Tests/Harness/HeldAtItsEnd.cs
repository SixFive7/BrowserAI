// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Protocol;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A process that, once it is told to end, is held there until the arm lets it go: every
/// thread of it is gone and its exit code is set, and it is not gone.
/// </summary>
/// <remarks>
/// <b>Added 2026-12-26.</b> A debugger in a process of its own holds it
/// (<c>EndingProbe</c>), and letting go is ending that debugger, so an arm says when the end
/// is over and nothing in it depends on how long one takes. <b>What it does not show is an
/// open file</b>: the files of a process held this way were free when it was measured.
/// </remarks>
internal sealed class HeldAtItsEnd : IDisposable
{
    private static readonly string Probe = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    private readonly JobObjectScope _debugger;
    private readonly HeldProcess _process;
    private readonly string _endingPath;

    private HeldAtItsEnd(JobObjectScope debugger, HeldProcess process, string endingPath)
    {
        _debugger = debugger;
        _process = process;
        _endingPath = endingPath;
    }

    /// <summary>The process that is held.</summary>
    public int ProcessId => _process.ProcessId;

    /// <summary>Starts a process in a job, and its debugger outside it.</summary>
    /// <param name="job">The job, a session child's own.</param>
    /// <param name="scratch">Where the reports go.</param>
    /// <returns>The process, running, with the debugger attached.</returns>
    public static async Task<HeldAtItsEnd> StartAsync(JobObject job, string scratch)
    {
        var ready = Path.Combine(scratch, "ready.json");

        using var process = await JobLauncher.Start(job, Probe, ["hold-file", Path.Combine(scratch, "held.bin"), ready], scratch, ChildEnvironment.Build());
        _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

        return await AttachAsync(process.Id, scratch);
    }

    /// <summary>Attaches a debugger to a process the arm started itself.</summary>
    /// <param name="processId">The process.</param>
    /// <param name="scratch">Where the reports go.</param>
    /// <returns>The process, running, with the debugger attached.</returns>
    public static async Task<HeldAtItsEnd> AttachAsync(int processId, string scratch)
    {
        var attached = Path.Combine(scratch, "attached.json");
        var ending = Path.Combine(scratch, "ending.json");
        var process = BrowserProcesses.Hold(processId, ProcessIdentity.CreationTimeOf(processId))
            ?? throw new InvalidOperationException($"Process {processId} had gone before its debugger could be attached.");
        var debugger = new JobObjectScope();

        try
        {
            _ = await debugger.LaunchAsync(Probe, scratch, "hold-at-its-end", processId.ToString(CultureInfo.InvariantCulture), attached, ending);
            _ = await ProbeReport.ReadAsync(attached, TestDefaults.ProcessHang);

            return new HeldAtItsEnd(debugger, process, ending);
        }
        catch
        {
            debugger.Dispose();
            process.Dispose();
            throw;
        }
    }

    /// <summary>Waits until the process has been told to end and is held there.</summary>
    /// <returns>The wait.</returns>
    public async Task IsEndingAsync() => _ = await ProbeReport.ReadAsync(_endingPath, TestDefaults.ProcessHang);

    /// <summary>Whether the process is gone: its handle is signalled, and not only its exit code set.</summary>
    /// <returns><see langword="true"/> once it is gone.</returns>
    public Task<bool> IsGoneAsync() => HandleWaits.WhenSignaledAsync(_process, TimeSpan.Zero);

    /// <summary>
    /// Lets the process finish a second from now, for an arm whose subject has to be waiting
    /// on it by then.
    /// </summary>
    /// <returns>The second and the end of the debugger.</returns>
    public async Task LetGoInAMomentAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(1));
        _debugger.Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _debugger.Dispose();
        _process.Dispose();
    }
}
