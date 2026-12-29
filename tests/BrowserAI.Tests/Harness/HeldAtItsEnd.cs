// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Protocol;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A process that is held at its end until the test lets it go: its threads are gone and its exit
/// code is set, but the process still exists.
/// </summary>
/// <remarks>
/// A debugger in a process of its own holds it (<c>EndingProbe</c>), and ending that debugger lets
/// it go, so the test says when the end is over. It cannot stand in for a process with an open
/// file: the files of a process held like this are already free.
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

    public int ProcessId => _process.ProcessId;

    /// <summary>
    /// Starts a process in a job, and its debugger outside that job. The reports go into
    /// <paramref name="scratch"/>.
    /// </summary>
    public static async Task<HeldAtItsEnd> StartAsync(JobObject job, string scratch)
    {
        var ready = Path.Combine(scratch, "ready.json");

        using var process = await JobLauncher.Start(job, Probe, ["hold-file", Path.Combine(scratch, "held.bin"), ready], scratch, ChildEnvironment.Build());
        _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

        return await AttachAsync(process.Id, scratch);
    }

    /// <summary>
    /// Attaches a debugger to a process the test started itself. The reports go into
    /// <paramref name="scratch"/>.
    /// </summary>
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

    /// <summary>Waits until the process has been told to end and is held.</summary>
    public async Task IsEndingAsync() => _ = await ProbeReport.ReadAsync(_endingPath, TestDefaults.ProcessHang);

    /// <summary>
    /// Whether the process is gone: its handle is signalled, and not only its exit code set.
    /// </summary>
    public Task<bool> IsGoneAsync() => HandleWaits.WhenSignaledAsync(_process, TimeSpan.Zero);

    /// <summary>
    /// Lets the process go after a second, for a test whose subject has to be waiting for it by
    /// then.
    /// </summary>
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
