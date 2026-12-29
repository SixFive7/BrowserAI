// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Background;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;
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

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.Ended.ToString()).IsEqualTo(recorded);
    }

    [Test]
    public async Task AStopThatWindowsDidNotTellOfIsRecordedAsAStop()
    {
        using var scratch = await ScratchDirectory.CreateAsync("background-ending");
        var record = await StartedAsync(scratch.Path);

        await using var ending = Ending(record, static () => Task.CompletedTask);

        await ending.StopAsync();
        await ending.EverySessionIsClosedAsync(stopped: true);

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.Ended).IsEqualTo(BackgroundEnd.Stopped);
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

        // Open for reading, so the record cannot be replaced while this runs.
        await using (new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous))
        {
            told = ending.ToldAsync(SessionEndNotice.SessionEnding);

            await Assert.That(closes).IsEqualTo(1);
        }

        closing.SetResult();
        await told.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((await BackgroundRecord.ReadAsync(record))!.Ended).IsEqualTo(BackgroundEnd.SessionEnding);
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
        var waited = Stopwatch.StartNew();

        while ((await BackgroundRecord.ReadAsync(record))?.Ended is not BackgroundEnd.SessionEnding)
        {
            await Assert.That(waited.Elapsed).IsLessThan(TestDefaults.InProcessHang);
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }

        // Its own part is done with the record, and a moment later it would have answered.
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        await Assert.That(told.IsCompleted).IsFalse();

        await ending.EverySessionIsClosedAsync(stopped: true);
        await told.WaitAsync(TestDefaults.InProcessHang);
    }

    private static async Task<string> StartedAsync(string directory)
    {
        var record = Path.Combine(directory, "background.json");
        _ = await BackgroundRecord.StartedAsync(record, "1.2.3", @"C:\nowhere\BrowserAI.exe", DateTimeOffset.UtcNow);
        return record;
    }

    private static BackgroundEnding Ending(string record, Func<Task> close) =>
        new(record, close, static () => BackgroundState.Serving, TimeProvider.System, NullLogger.Instance);
}
