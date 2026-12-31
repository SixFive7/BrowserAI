// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Sessions;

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

    /// <summary>The longest that <see cref="LetGoInAMomentAsync"/> waits, a third of the product's limit on the end of a tree.</summary>
    private static readonly TimeSpan LongestMoment = SessionTimes.ChildTreeEnd / 3;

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
    /// Lets the process go after a moment, for a test whose subject has to be waiting for it by
    /// then.
    /// </summary>
    /// <remarks>
    /// The moment is twenty short waits and not a time on the clock, because each of them needs a turn of the thread
    /// pool: on a busy PC the subject gets there late, and so does the end of this. It is over in
    /// <see cref="LongestMoment"/> all the same, because the product waits for an end for a limited time. The output then says
    /// how many of the waits there were, because the subject may not have come that far.
    /// </remarks>
    /// <param name="meanwhile">What the test does after each of those waits. The process is still held then.</param>
    public async Task LetGoInAMomentAsync(Func<Task>? meanwhile = null)
    {
        const int Turns = 20;

        var waited = Stopwatch.StartNew();
        var done = 0;

        while (done < Turns && waited.Elapsed < LongestMoment)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50));
            done++;

            if (meanwhile is not null)
            {
                await meanwhile();
            }
        }

        _debugger.Dispose();
        Patience.WaitedFor("the moment before a process held at its end is let go", waited.Elapsed);

        if (done < Turns)
        {
            await (TestContext.Current?.OutputWriter.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"Process {ProcessId} was let go of after {done} of {Turns} short waits, in {waited.Elapsed.TotalSeconds:F1} s. What waits for it may not have been waiting by then.")) ?? Task.CompletedTask);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _debugger.Dispose();
        _process.Dispose();
    }
}
