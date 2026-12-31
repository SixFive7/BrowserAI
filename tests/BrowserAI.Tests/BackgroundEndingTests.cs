// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>What a background does when Windows tells it to end, and what its record says of it.</summary>
internal sealed class BackgroundEndingTests
{
    /// <summary>
    /// The one who asks may only ask: <c>taskkill</c> without <c>/F</c> and an installer do not end the process
    /// themselves. A background that ran on would be recorded as ended, and a later crash would go unnamed.
    /// </summary>
    [Test]
    [Arguments(false, "EndCommand")]
    [Arguments(true, "SessionEnding")]
    public async Task WhateverWindowsTellsEndsTheBackgroundAndTheRecordKeepsThatEnd(bool signsOut, string recorded)
    {
        using var scratch = await ScratchDirectory.CreateAsync("background-ending");
        var record = await StartedAsync(scratch.Path);
        var closes = 0;

        await using var ending = Ending(record, () =>
        {
            closes++;
            return Task.CompletedTask;
        });

        await ending.ToldAsync(signsOut ? SessionEndNotice.SessionEnding : SessionEndNotice.CloseRequested);

        await Assert.That(ending.Stopping.IsCancellationRequested).IsTrue();
        await Assert.That(closes).IsEqualTo(signsOut ? 1 : 0).Because("after the Task Scheduler's End there is no time to close a browser first");

        await ending.EverySessionIsClosedAsync(stopped: true);

        await TheRecordNamesAsync(record, recorded);
    }

    [Test]
    public async Task AStopThatWindowsDidNotTellOfIsRecordedAsAStop()
    {
        using var scratch = await ScratchDirectory.CreateAsync("background-ending");
        var record = await StartedAsync(scratch.Path);

        await using var ending = Ending(record, static () => Task.CompletedTask);

        await ending.StopAsync();
        await ending.EverySessionIsClosedAsync(stopped: true);

        await TheRecordNamesAsync(record, nameof(BackgroundEnd.Stopped));
    }

    /// <summary>The record's write waits behind whatever the file-system thread does, and Windows allows five seconds for all of it.</summary>
    [Test]
    public async Task ASignOutClosesTheBrowsersBeforeItWaitsForTheRecord()
    {
        using var scratch = await ScratchDirectory.CreateAsync("background-ending");
        var record = await StartedAsync(scratch.Path);
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closes = 0;

        await using var ending = Ending(record, () =>
        {
            closes++;
            return closing.Task;
        });

        Task told;
        int closesByThen;

        // Open for reading, so the record cannot be replaced while this runs. Only the count is taken here: the write
        // gives up after two seconds, and an assertion can take that long on a busy PC.
        await using (new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous))
        {
            told = ending.ToldAsync(SessionEndNotice.SessionEnding);
            closesByThen = closes;
        }

        await Assert.That(closesByThen).IsEqualTo(1);

        closing.SetResult();
        await told.WaitAsync(TestDefaults.InProcessHang);

        await TheRecordNamesAsync(record, nameof(BackgroundEnd.SessionEnding));
    }

    /// <summary>A stop has taken the sessions it closes, and Windows ends the process as soon as the sign-out is answered.</summary>
    [Test]
    public async Task ASignOutDuringAStopWaitsForTheSessionsTheStopCloses()
    {
        using var scratch = await ScratchDirectory.CreateAsync("background-ending");
        var record = await StartedAsync(scratch.Path);

        await using var ending = Ending(record, static () => Task.CompletedTask);

        await ending.StopAsync();

        var told = ending.ToldAsync(SessionEndNotice.SessionEnding);

        _ = await WaitForAsync(async () => (await BackgroundRecord.ReadAsync(record))?.Ended is BackgroundEnd.SessionEnding);
        await TheRecordNamesAsync(record, nameof(BackgroundEnd.SessionEnding));

        // Its own part is done with the record, and a moment later it would have answered.
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        await Assert.That(told.IsCompleted).IsFalse();

        await ending.EverySessionIsClosedAsync(stopped: true);
        await told.WaitAsync(TestDefaults.InProcessHang);
    }

    /// <summary>A background can run for days, and without a record of its own no relay can say that it crashed.</summary>
    [Test]
    public async Task AStartThatCouldNotBeRecordedIsRecordedOnceTheFileIsFree()
    {
        using var scratch = await ScratchDirectory.CreateAsync("background-late-start");
        using var log = new CapturingLoggerProvider();
        var record = Path.Combine(scratch.Path, "background.json");
        var clock = new ManualClock();

        await HandWrittenRecord.GoneAsync(record);

        await using var ending = Ending(record, static () => Task.CompletedTask, clock, log.CreateLogger("background"));

        await using (Held(record))
        {
            await ending.RecordTheStartAsync("1.2.3", Image, Started, TimeSpan.Zero);

            await Assert.That(ending.LateStart.IsCompleted).IsFalse().Because("the background would have no record for as long as it runs");

            // One late try that finds the file still held.
            await TriesAsync(clock, ending, tries: 1);
        }

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.CreatedFileTime).IsNotEqualTo(ProcessLiveness.CreationTimeOfThisProcess());

        await TriesUntilItIsRecordedAsync(clock, ending);

        var written = (await BackgroundRecord.ReadAsync(record))!;

        await Assert.That(written.ProcessId).IsEqualTo(Environment.ProcessId);
        await Assert.That(written.CreatedFileTime).IsEqualTo(ProcessLiveness.CreationTimeOfThisProcess());
        await Assert.That(written.StartedAt).IsEqualTo(Started);
        await Assert.That(written.Ended).IsNull();
        await Assert.That(log.Logged("goes on trying")).IsTrue();
        await Assert.That(log.Logged("is written now")).IsTrue();

        await ending.StopAsync();
        await ending.EverySessionIsClosedAsync(stopped: true);

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.Ended).IsEqualTo(BackgroundEnd.Stopped);
    }

    /// <summary>
    /// A background that did not get the record's lock in time writes its start without it. Whoever had the lock can put back
    /// what it read before that, so the background looks once more.
    /// </summary>
    /// <param name="putBack">Whether that happens.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AStartThatWasWrittenWithoutTheLockIsLookedAtOnceMore(bool putBack)
    {
        using var scratch = await ScratchDirectory.CreateAsync("background-start-no-lock");
        using var log = new CapturingLoggerProvider();
        var record = Path.Combine(scratch.Path, "background.json");
        var clock = new ManualClock();

        await HandWrittenRecord.GoneAsync(record);

        await using var ending = Ending(record, static () => Task.CompletedTask, clock, log.CreateLogger("background"));

        using (var mutex = MachineMutex.Create(BackgroundRecord.LockNameFor(record)))
        await using (var hold = await mutex.HoldAsync(TimeSpan.Zero))
        {
            await Assert.That(hold.Held).IsTrue();

            await ending.RecordTheStartAsync("1.2.3", Image, Started, TimeSpan.Zero);

            await Assert.That(ending.LateStart.IsCompleted).IsFalse().Because("the record of a background that is gone would stand there for as long as this one runs");

            if (putBack)
            {
                await HandWrittenRecord.GoneAsync(record);
            }
        }

        await TriesUntilItIsRecordedAsync(clock, ending);

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.CreatedFileTime).IsEqualTo(ProcessLiveness.CreationTimeOfThisProcess());
        await Assert.That(log.Logged("is written now")).IsEqualTo(putBack);
    }

    /// <summary>A start that is written after the end would read as a crash, and so would one over the record of the next background.</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ALateStartIsNotRecordedOverAnEndOrOverALaterBackground(bool ended)
    {
        using var scratch = await ScratchDirectory.CreateAsync("background-late-start-end");
        using var scope = new JobObjectScope();
        var record = Path.Combine(scratch.Path, "background.json");
        var clock = new ManualClock();

        // It waits for its input and so runs until the test ends.
        var later = ended ? null : await scope.LaunchAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), scratch.Path);
        var theirs = later is null ? ProcessLiveness.CreationTimeOfThisProcess() - 1 : ProcessIdentity.CreationTimeOf(later.Id);

        await HandWrittenRecord.WriteAsync(record, later?.Id ?? Environment.ProcessId, theirs);

        await using var ending = Ending(record, static () => Task.CompletedTask, clock);

        await using (Held(record))
        {
            await ending.RecordTheStartAsync("1.2.3", Image, Started, TimeSpan.Zero);
        }

        if (ended)
        {
            await ending.RecordTheEndAsync(BackgroundEnd.Update);
        }

        await TriesAsync(clock, ending, tries: 1);

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.CreatedFileTime).IsEqualTo(theirs);

        await ending.StopAsync();
        await ending.LateStart.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.CreatedFileTime).IsEqualTo(theirs);
    }

    /// <summary>
    /// Windows can set the PC's clock back between two backgrounds, and the one that is gone then seems to have started
    /// later. The one that runs is recorded all the same, or its crash would have no record.
    /// </summary>
    [Test]
    public async Task ALateStartIsRecordedOverABackgroundThatIsGoneWhateverItsTimeSays()
    {
        using var scratch = await ScratchDirectory.CreateAsync("background-late-start-clock");
        var record = Path.Combine(scratch.Path, "background.json");
        var clock = new ManualClock();

        await HandWrittenRecord.WriteAsync(record, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess() + TimeSpan.TicksPerHour);

        await using var ending = Ending(record, static () => Task.CompletedTask, clock);

        await using (Held(record))
        {
            await ending.RecordTheStartAsync("1.2.3", Image, Started, TimeSpan.Zero);
        }

        await TriesUntilItIsRecordedAsync(clock, ending);

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.CreatedFileTime).IsEqualTo(ProcessLiveness.CreationTimeOfThisProcess());
    }

    /// <summary>The log calls an end recorded only when the record names it, because whoever reads of a crash looks there first.</summary>
    [Test]
    public async Task AnEndThatTheRecordDoesNotNameIsNotSaidToBeRecorded()
    {
        const string Recorded = "It is recorded as a clean end.";

        using var scratch = await ScratchDirectory.CreateAsync("background-end-not-recorded");
        using var log = new CapturingLoggerProvider();
        var record = await StartedAsync(scratch.Path);

        await using var ending = Ending(record, static () => Task.CompletedTask, logger: log.CreateLogger("background"));

        await using (Held(record))
        {
            await ending.ToldAsync(SessionEndNotice.CloseRequested);
        }

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.Ended).IsNull();
        await Assert.That(log.Logged(Recorded)).IsFalse();
        await Assert.That(log.Logged("could not be written into its record")).IsTrue();

        // The control: with nobody at the record.
        await TestFiles.WaitUntilOthersLetGoAsync(record);
        await ending.ToldAsync(SessionEndNotice.CloseRequested);

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.Ended).IsEqualTo(BackgroundEnd.EndCommand);
        await Assert.That(log.Logged(Recorded)).IsTrue();
    }

    private const string Image = @"C:\nowhere\BrowserAI.exe";

    private static readonly DateTimeOffset Started = HandWrittenRecord.StartedAt;

    /// <summary>The record open in another program, so that nobody can replace it.</summary>
    private static FileStream Held(string record) =>
        new(record, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);

    /// <summary>
    /// Lets the background try until the record tells of its start. Another program can have the file open at any one try.
    /// </summary>
    private static Task TriesUntilItIsRecordedAsync(ManualClock clock, BackgroundEnding ending) =>
        clock.AdvanceUntilAsync(ending.LateStart, ProcessBounds.BackgroundRecordLateRetry);

    /// <summary>Lets the background try that often to write its start, and waits until the last of those tries is over.</summary>
    private static async Task TriesAsync(ManualClock clock, BackgroundEnding ending, int tries)
    {
        for (var made = 1; made <= tries; made++)
        {
            clock.Advance(ProcessBounds.BackgroundRecordLateRetry);
            await WaitUntilAsync(() => clock.TimersCreated > made || ending.LateStart.IsCompleted, "the late try neither ended nor waited for the next one");
        }
    }

    /// <summary>
    /// Writes the record of a background that started. No other program has it open afterwards: a virus scanner that did for
    /// more than two seconds would cost the record its end, because the write gives up then.
    /// </summary>
    private static async Task<string> StartedAsync(string directory)
    {
        var record = Path.Combine(directory, "background.json");
        _ = await BackgroundRecord.StartedAsync(record, "1.2.3", @"C:\nowhere\BrowserAI.exe", DateTimeOffset.UtcNow);
        await TestFiles.WaitUntilOthersLetGoAsync(record);
        return record;
    }

    /// <summary>The end that the record names. A failure shows the whole record.</summary>
    private static async Task TheRecordNamesAsync(string record, string end)
    {
        await TestFiles.WaitUntilOthersLetGoAsync(record);

        await Assert.That((await BackgroundRecord.ReadAsync(record))?.Ended.ToString()).IsEqualTo(end)
            .Because($"the record holds {await File.ReadAllTextAsync(record)}");
    }

    private static BackgroundEnding Ending(string record, Func<Task> close, TimeProvider? clock = null, ILogger? logger = null) =>
        new(record, close, static () => BackgroundState.Serving, clock ?? TimeProvider.System, logger ?? NullLogger.Instance);
}
