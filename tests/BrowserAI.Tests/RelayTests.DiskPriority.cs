// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Relay;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// When a relay lowers its own disk priority: behind its first answer to <c>tools/list</c>, or
/// at the bound when its client asks for none.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 246 b of 2026-12-28, in his words verbatim:</b> <i>"246 b - the risks is
/// not there right? As it is already async not?"</i> The risk was a server that shows its tools
/// too late for a client's first turn, and it was measured to be there with every start at Low
/// ([kb](../../kb/windows/processes.md#what-low-disk-priority-does-to-the-start-of-a-clients-server----measured-2026-12-28)).
/// So a relay reads at the priority its client gave it until the tools are shown. The build's
/// choice, for his review.
/// </para>
/// <para>
/// <b>What lowers the priority is a stand-in here</b>, and Windows' own answer for the
/// published server is read by
/// <c>LowPriorityTests.AClientsServerLowersItsDiskPriorityOnceItHasAnsweredItsFirstToolList</c>.
/// </para>
/// </remarks>
internal sealed partial class RelayTests
{
    /// <summary>The event id of the line a relay writes when it is at Low disk priority from there on.</summary>
    private const int GaveWayOnTheDiskLine = 33;

    /// <summary>The event id of the line a relay writes when Windows would not lower its disk priority.</summary>
    private const int DiskPriorityRefusedLine = 34;

    /// <summary>
    /// The disk priority goes down once the first tool list has been written to the client, not
    /// while the answer is on its way, and once in the relay's life.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARelayLowersItsDiskPriorityOnceItsFirstToolListIsWrittenAndNotBefore()
    {
        var disk = new DiskStandIn(0);
        await using var rig = RelayRig.Start(gated: true, lowerTheDisk: disk.Lower);

        _ = await rig.InitializeAsync();
        _ = await rig.BarrierAsync();
        await rig.SettledAsync();
        await Assert.That(disk.Asked).IsEqualTo(0).Because("the client has not asked for the tool list yet");

        // The answer is held in the relay's output, as a client that is slow to read holds it.
        rig.Gate!.Hold();
        await rig.SendAsync("""{"jsonrpc":"2.0","id":"held","method":"tools/list"}""");
        await rig.Gate.Waiting.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(disk.Asked).IsEqualTo(0).Because("the client does not have the answer yet");

        rig.Gate.Open();
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("held");
        await rig.SettledAsync();
        await Assert.That(disk.Asked).IsEqualTo(1);

        // Neither a second list nor the bound asks again.
        _ = await rig.ListAsync();
        await rig.StepAsync(RelayConstants.FirstListBound * 2);
        await Assert.That(disk.Asked).IsEqualTo(1);

        var lines = rig.Logs.Where(logged => logged.EventId.Id == GaveWayOnTheDiskLine).ToList();

        await Assert.That(lines.Count).IsEqualTo(1);
        await Assert.That(lines[0].Message).IsEqualTo("Relay: at low disk priority from here on, because the client has its tool list.");
    }

    /// <summary>
    /// A relay whose client never asks for the tool list is at Low disk priority from the bound
    /// on, and a list asked for after that is answered as ever.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARelayThatIsNeverAskedForItsToolsLowersItsDiskPriorityAtTheBound()
    {
        var disk = new DiskStandIn(0);
        await using var rig = RelayRig.Start(lowerTheDisk: disk.Lower);

        _ = await rig.InitializeAsync();
        _ = await rig.BarrierAsync();

        await rig.StepAsync(RelayConstants.FirstListBound - TimeSpan.FromTicks(1));
        await Assert.That(disk.Asked).IsEqualTo(0).Because("the client can still ask in time");

        await rig.StepAsync(TimeSpan.FromTicks(1));
        await Assert.That(disk.Asked).IsEqualTo(1);
        await Assert.That(rig.Logs.Single(logged => logged.EventId.Id == GaveWayOnTheDiskLine).Message)
            .IsEqualTo("Relay: at low disk priority from here on, because no tool list was asked for in the time a client gives a start.");

        await Assert.That((await rig.ListAsync()).Result?["tools"]?.AsArray().Count).IsEqualTo(2);
        await rig.SettledAsync();
        await Assert.That(disk.Asked).IsEqualTo(1);
    }

    /// <summary>
    /// A disk priority Windows refuses to lower is one line in the log: the list is answered, so
    /// is what comes after it, and Windows is not asked again.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADiskPriorityWindowsRefusesIsOneLineInTheLogAndEveryAnswerGoesOn()
    {
        const int AccessDenied = unchecked((int)0xC0000022);

        var disk = new DiskStandIn(AccessDenied);
        await using var rig = RelayRig.Start(lowerTheDisk: disk.Lower);

        _ = await rig.InitializeAsync();
        await Assert.That((await rig.ListAsync()).Result?["tools"]?.AsArray().Count).IsEqualTo(2);
        await Assert.That((await rig.ListAsync()).Result?["tools"]?.AsArray().Count).IsEqualTo(2);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.StepAsync(RelayConstants.FirstListBound);

        await Assert.That(disk.Asked).IsEqualTo(1);
        await Assert.That(rig.Logs.Single(logged => logged.EventId.Id == DiskPriorityRefusedLine).Message)
            .IsEqualTo("Relay: Windows refused this relay low disk priority (0xC0000022), so it keeps the one it was started with.");
        await Assert.That(rig.Logs.Any(logged => logged.EventId.Id == GaveWayOnTheDiskLine)).IsFalse();
    }

    /// <summary>What a relay asks to lower its disk priority, which counts and answers as it was told to.</summary>
    /// <param name="status">The status it answers.</param>
    private sealed class DiskStandIn(int status)
    {
        private int _asked;

        /// <summary>How often it was asked.</summary>
        public int Asked => Volatile.Read(ref _asked);

        /// <summary>One lowering.</summary>
        /// <returns>The status.</returns>
        public int Lower()
        {
            _ = Interlocked.Increment(ref _asked);

            return status;
        }
    }
}
