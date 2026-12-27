// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>An arm that closes a job and goes on is told when everything in it is gone, and what is not.</summary>
internal sealed class EndedTreeTests
{
    /// <summary>
    /// The close of a job is over once its last process is gone, and not when the process the arm
    /// started itself has gone.
    /// </summary>
    /// <remarks>
    /// A debugger holds one process at its end (<see cref="HeldAtItsEnd"/>), so nothing here depends
    /// on how long an end takes. Red against the wait for the started process alone, which is what
    /// the arm of the low priority had. It is let go once every other process of the job is gone,
    /// because Windows can have given the probe a console host, and the last to go is the one named.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClosedJobIsOverOnceItsLastProcessIsGone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("ended-tree");
        using var job = JobObject.CreateKillOnClose();
        using var held = await HeldAtItsEnd.StartAsync(job, scratch.Path);

        var others = BrowserProcesses.HoldMembersOf(job);
        var closing = closeAsync();
        await held.IsEndingAsync();

        foreach (var other in others)
        {
            using (other)
            {
                await Assert.That(other.ProcessId == held.ProcessId || await HandleWaits.WhenSignaledAsync(other, TestDefaults.ProcessHang)).IsTrue();
            }
        }

        // The wait under test is waiting on it by the time it is let go or has returned already.
        var letGo = held.LetGoInAMomentAsync();
        var ended = await closing;
        var gone = await held.IsGoneAsync();
        await letGo;

        await Assert.That(gone).IsTrue().Because($"a process that is still ending can have its files open; the close answered: {ended}");
        await Assert.That(ended.StillThere).IsEmpty();
        await Assert.That(ended.Slowest).IsEqualTo(Named(held.ProcessId));
        await Assert.That(ended.ToString()).EndsWith($"s after the job was closed: {Named(held.ProcessId)}");
        await Assert.That(EndedTree.CoverageRow).DoesNotContain(Named(held.ProcessId)).Because("a process this arm held itself says nothing about the machine");

        async Task<EndedTree> closeAsync() => await EndedTree.CloseAsync(job, counted: false);
    }

    /// <summary>A process that does not go is named once the bound is over, and a job that is closed already has nothing left.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AProcessThatDoesNotGoIsNamed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("ended-tree-left");
        using var scratchOfTheSecond = await ScratchDirectory.CreateAsync("ended-tree-left-second");
        using var job = JobObject.CreateKillOnClose();
        using var held = await HeldAtItsEnd.StartAsync(job, scratch.Path);
        using var second = await HeldAtItsEnd.StartAsync(job, scratchOfTheSecond.Path);

        var ended = await EndedTree.CloseAsync(job, TimeSpan.FromMilliseconds(500), counted: false);

        // Windows can have given a probe a console host, which the job holds as well and which a
        // busy machine can still be ending when the bound is over.
        await Assert.That(ended.StillThere).Contains(Named(held.ProcessId));
        await Assert.That(ended.StillThere).Contains(Named(second.ProcessId));
        await Assert.That(ended.ToString()).StartsWith($"of {ended.Held.Count} processes {ended.StillThere.Count} still there ").And.EndsWith($": {string.Join(", ", ended.StillThere)}");
        await Assert.That((await EndedTree.CloseAsync(job, counted: false)).ToString()).IsEqualTo("nothing was in the job");
    }

    private static string Named(int processId) => string.Create(CultureInfo.InvariantCulture, $"BrowserAI.TestProbe.exe (pid {processId})");
}
