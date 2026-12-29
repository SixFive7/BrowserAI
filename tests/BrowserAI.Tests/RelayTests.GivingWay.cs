// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Relay;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// When a relay lowers its own processor and disk priority: behind its first answer to
/// <c>tools/list</c>, or at the bound when its client asks for none.
/// </summary>
/// <remarks>
/// It does not do so from its start, because at low disk priority a server shows its tools too
/// late for a client's first turn (<c>internals/kb/windows/processes.md</c> has the measurement).
/// Windows is a stand-in here. <c>LowPriorityTests</c> reads the priorities of the real server.
/// </remarks>
internal sealed partial class RelayTests
{
    /// <summary>The event id of the line a relay writes when it has given way.</summary>
    private const int GaveWayLine = 33;

    /// <summary>The event id of the line a relay writes when Windows would not lower one of the two.</summary>
    private const int GivingWayRefusedLine = 34;

    /// <summary>
    /// A relay gives way once the first tool list has been written to the client, not while the answer
    /// is on its way, and once in its life.
    /// </summary>
    [Test]
    public async Task ARelayGivesWayOnceItsFirstToolListIsWrittenAndNotBefore()
    {
        var windows = new WindowsStandIn(0);
        await using var rig = RelayRig.Start(gated: true, giveWay: windows.Lower);

        _ = await rig.InitializeAsync();
        _ = await rig.BarrierAsync();
        await rig.SettledAsync();
        await Assert.That(windows.Asked).IsEqualTo(0).Because("the client has not asked for the tool list yet");

        // The answer is held in the relay's output, as a client that is slow to read holds it.
        rig.Gate!.Hold();
        await rig.SendAsync("""{"jsonrpc":"2.0","id":"held","method":"tools/list"}""");
        await rig.Gate.Waiting.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(windows.Asked).IsEqualTo(0).Because("the client does not have the answer yet");

        rig.Gate.Open();
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("held");
        await rig.SettledAsync();
        await Assert.That(windows.Asked).IsEqualTo(1);

        // Neither a second list nor the bound asks again.
        _ = await rig.ListAsync();
        await rig.StepAsync(RelayConstants.FirstListBound * 2);
        await Assert.That(windows.Asked).IsEqualTo(1);

        var lines = rig.Logs.Where(logged => logged.EventId.Id == GaveWayLine).ToList();

        await Assert.That(lines.Count).IsEqualTo(1);
        await Assert.That(lines[0].Message).IsEqualTo("Relay: at low processor and disk priority from here on, because the client has its tool list.");
    }

    /// <summary>
    /// A relay whose client never asks for the tool list gives way at the bound, and a list asked for
    /// after that is answered as ever.
    /// </summary>
    [Test]
    public async Task ARelayThatIsNeverAskedForItsToolsGivesWayAtTheBound()
    {
        var windows = new WindowsStandIn(0);
        await using var rig = RelayRig.Start(giveWay: windows.Lower);

        _ = await rig.InitializeAsync();
        _ = await rig.BarrierAsync();

        await rig.StepAsync(RelayConstants.FirstListBound - TimeSpan.FromTicks(1));
        await Assert.That(windows.Asked).IsEqualTo(0).Because("the client can still ask in time");

        await rig.StepAsync(TimeSpan.FromTicks(1));
        await Assert.That(windows.Asked).IsEqualTo(1);
        await Assert.That(rig.Logs.Single(logged => logged.EventId.Id == GaveWayLine).Message)
            .IsEqualTo("Relay: at low processor and disk priority from here on, because no tool list was asked for in the time a client gives a start.");

        await Assert.That((await rig.ListAsync()).Result?["tools"]?.AsArray().Count).IsEqualTo(2);
        await rig.SettledAsync();
        await Assert.That(windows.Asked).IsEqualTo(1);
    }

    /// <summary>
    /// A priority Windows refuses to lower is one line in the log: every answer goes on, and Windows
    /// is not asked again.
    /// </summary>
    [Test]
    public async Task APriorityWindowsRefusesIsOneLineInTheLogAndEveryAnswerGoesOn()
    {
        const int AccessDenied = unchecked((int)0xC0000022);

        var windows = new WindowsStandIn(AccessDenied);
        await using var rig = RelayRig.Start(giveWay: windows.Lower);

        _ = await rig.InitializeAsync();
        await Assert.That((await rig.ListAsync()).Result?["tools"]?.AsArray().Count).IsEqualTo(2);
        await Assert.That((await rig.ListAsync()).Result?["tools"]?.AsArray().Count).IsEqualTo(2);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.StepAsync(RelayConstants.FirstListBound);

        await Assert.That(windows.Asked).IsEqualTo(1);
        await Assert.That(rig.Logs.Single(logged => logged.EventId.Id == GivingWayRefusedLine).Message)
            .IsEqualTo("Relay: Windows refused this relay low processor or disk priority (0xC0000022), so it keeps the one it was started with.");
        await Assert.That(rig.Logs.Any(logged => logged.EventId.Id == GaveWayLine)).IsFalse();
    }

    /// <summary>Stands in for Windows: counts how often it is asked, and answers the status it was given.</summary>
    private sealed class WindowsStandIn(int status)
    {
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);

        public int Lower()
        {
            _ = Interlocked.Increment(ref _asked);

            return status;
        }
    }
}
