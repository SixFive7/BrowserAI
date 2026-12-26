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
    /// the arm of the low priority had.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClosedJobIsOverOnceItsLastProcessIsGone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("ended-tree");
        using var job = JobObject.CreateKillOnClose();
        using var held = await HeldAtItsEnd.StartAsync(job, scratch.Path);

        var closing = closeAsync();
        await held.IsEndingAsync();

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
        using var job = JobObject.CreateKillOnClose();
        using var held = await HeldAtItsEnd.StartAsync(job, scratch.Path);

        var ended = await EndedTree.CloseAsync(job, TimeSpan.FromMilliseconds(500), counted: false);

        await Assert.That(ended.StillThere).IsEquivalentTo([Named(held.ProcessId)]);

        // Windows can have given the probe a console host, which the job holds as well.
        await Assert.That(ended.ToString()).StartsWith($"of {ended.Held.Count} processes 1 still there ").And.EndsWith($": {Named(held.ProcessId)}");
        await Assert.That((await EndedTree.CloseAsync(job, counted: false)).ToString()).IsEqualTo("nothing was in the job");
    }

    private static string Named(int processId) => string.Create(CultureInfo.InvariantCulture, $"BrowserAI.TestProbe.exe (pid {processId})");
}
