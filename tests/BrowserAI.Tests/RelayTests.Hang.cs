// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>A background that stops answering, and what the relay tells the calls it was carrying.</summary>
internal sealed partial class RelayTests
{
    /// <summary>
    /// While a call is outstanding the relay asks the background every ten seconds
    /// whether it is alive; when nothing has been answered for the hang bound, a call that
    /// is running is answered with the hang sentence, a new call is answered at once, the
    /// probes go on, a late answer is dropped, and the first answered probe ends it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// D10 in the maintainer's version and R, 2026-10-08: 150 s, and nothing is killed or
    /// restarted.
    /// </para>
    /// <para>
    /// ⚠️ <i>Corrected 2026-12-28, 250 (previously the call the silence began under was
    /// itself answered with the hang sentence, 150 s after it was sent):</i> that call has its
    /// answer at 45 s, the probes go on without it, and the call the hang sentence reaches is
    /// one sent ten seconds before the bound.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AHungBackgroundIsReportedAfterTheHangBoundAndAnsweringAProbeClearsIt()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync(KnownClients.ClaudeCode);
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

        var probes = (int)(RelayConstants.HangBound / RelayConstants.ProbeInterval);

        for (var probe = 1; probe < probes; probe++)
        {
            await rig.StepAsync(RelayConstants.ProbeInterval);
            var asked = await background.NextAsync();

            await Assert.That(asked.Method).IsEqualTo("ping");
            await Assert.That(asked.IdText).IsEqualTo($"{RelayWire.IdPrefix}ping-{probe}");
        }

        // A probe interval short of the bound, the call the silence began under has had the
        // relay's own answer, and a new one is still the background's.
        Match((await OnlyAnswerAsync(rig, "1")).ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered("browser_navigate", RelayConstants.AnswerWithin));

        var second = RelayRig.CallFrame("2");
        await rig.SendAsync(second);
        await ReportedAsync(background, RelayConstants.HangBound - RelayConstants.ProbeInterval + RelayConstants.IdleCountdown);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(second);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(RelayConstants.ProbeInterval);
        var hung = await rig.NextAsync();

        await Assert.That(hung.IdText).IsEqualTo("2");
        await Assert.That(hung.IsToolError).IsTrue();
        Match(hung.ToolText, nameof(RelayErrors.Hung), RelayErrors.Hung("browser_navigate", wasPassedOn: true, RelayRig.Facts.LogPath));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo($"{RelayWire.IdPrefix}ping-{probes}");

        // While hung, a new call is answered at once and is not passed on: the
        // background hears of it as activity, and that is all.
        await rig.SendAsync(RelayRig.CallFrame("3"));
        var refused = await rig.NextAsync();

        await Assert.That(refused.IdText).IsEqualTo("3");
        Match(refused.ToolText, nameof(RelayErrors.Hung), RelayErrors.Hung("browser_navigate", wasPassedOn: false, RelayRig.Facts.LogPath));
        await ReportedAsync(background, RelayConstants.HangBound + RelayConstants.IdleCountdown);

        // The probes go on, with nothing outstanding.
        await rig.StepAsync(RelayConstants.ProbeInterval);
        var next = await background.NextAsync();

        await Assert.That(next.Method).IsEqualTo("ping");
        await Assert.That(next.IdText).IsEqualTo($"{RelayWire.IdPrefix}ping-{probes + 1}");

        // The late answers to the first two calls are dropped, and an answered probe ends the
        // hang. The marker after them is the first thing the client sees.
        await background.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"late"}]}}""");
        await background.SendAsync("""{"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":"late"}]}}""");
        await background.SendAsync(Frames.Empty(next.IdText!));

        const string Marker = """{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":"marker","progress":1}}""";
        await background.SendAsync(Marker);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Marker);

        var fourth = RelayRig.CallFrame("4");
        await rig.SendAsync(fourth);
        await ReportedAsync(background, RelayConstants.HangBound + RelayConstants.ProbeInterval + RelayConstants.IdleCountdown);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(fourth);
    }

    /// <summary>
    /// A background that answers its probes is never reported hung, however long it leaves a
    /// call unanswered; the call has the relay's own answer long before, and a late one is
    /// dropped.
    /// </summary>
    /// <remarks>
    /// ⚠️ <i>Corrected 2026-12-28, 250 (previously the call stayed open for three hang bounds
    /// and the background's answer then went to the client):</i> no call stays open past 50 s.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABackgroundThatAnswersItsProbesIsNeverReportedHung()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

        // Three hang bounds' worth of probes, every one answered, with a call open all the
        // time: a new one each time the last has had the relay's answer.
        var open = 1;

        for (var moved = TimeSpan.Zero; moved < RelayConstants.HangBound * 3; moved += WithTheGrace)
        {
            await KeepAnsweringAsync(rig, background, WithTheGrace);

            Match((await OnlyAnswerAsync(rig, $"{open}")).ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered("browser_navigate", WithTheGrace));

            open++;
            await rig.SendAsync(RelayRig.CallFrame($"{open}"));
            await Assert.That((await NextAboutCallsAsync(background)).IdText).IsEqualTo($"{open}");
        }

        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        // The one still open has the background's answer, and the first one's comes too late.
        await background.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"content":[]}}""");
        var answer = $$$"""{"jsonrpc":"2.0","id":{{{open}}},"result":{"content":[]}}""";
        await background.SendAsync(answer);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(answer);
    }

    /// <summary>
    /// Moves the clock a probe interval at a time, answering each probe the background
    /// is sent, and waits each time until the relay has read the answer.
    /// </summary>
    /// <remarks>
    /// The wait is a question the background asks after its answer, whose own answer
    /// can only come once the relay has handled the probe's: without it, a relay starved
    /// of a thread can fall a hang bound behind the clock and report a hang nobody made.
    /// </remarks>
    /// <param name="rig">The rig.</param>
    /// <param name="background">The background.</param>
    /// <param name="span">How far.</param>
    /// <returns>The task.</returns>
    private static async Task KeepAnsweringAsync(RelayRig rig, FakeBackground background, TimeSpan span)
    {
        for (var moved = TimeSpan.Zero; moved < span; moved += RelayConstants.ProbeInterval)
        {
            await rig.StepAsync(RelayConstants.ProbeInterval);
            var probe = await background.NextAsync();

            await Assert.That(probe.Method).IsEqualTo("ping");
            await background.SendAsync(Frames.Empty(probe.IdText!));
            _ = await AskAsync(background, $"after-{probe.IdText}");
        }
    }
}
