// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The close of a session whose browser server has ended while its browser still counts as open. Nobody is
/// left to answer the close, so it must not wait for an answer.
/// </summary>
internal sealed class CloseWithoutAServerTests
{
    /// <summary>What the transport logs of a request that nobody will answer.</summary>
    private const string Dropped = "a JSON-RPC message was dropped";

    /// <summary>
    /// The clock stands still from the moment the close begins, so a close that waits for its cap never ends.
    /// </summary>
    /// <remarks>
    /// The agent's own close is asked of the session itself. <c>browserai_close</c> looks at the browser server
    /// first, and a server that ends right after that look is what this case is about.
    /// </remarks>
    [Test]
    [Arguments(SessionCloseCause.Caller)]
    [Arguments(SessionCloseCause.Idle)]
    [Arguments(SessionCloseCause.Stopped)]
    public async Task ASessionWhoseBrowserServerHasGoneClosesWithoutWaiting(SessionCloseCause cause)
    {
        var clock = new ManualClock();

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            static child => child.Tools["browser_navigate"] = new FakeToolBehaviour(),
            opensDefaultSession: false,
            clock: clock);

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = Path.Combine(sessions.Root, "without-a-server");

        await AssertAnsweredAsync(await client.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose browser outlives its browser server",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));
        await AssertAnsweredAsync(await client.CallAsync("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite bringing the session's browser up",
            ["url"] = "data:text/html,<h1>ok</h1>",
        }));

        var session = rig.Host.Sessions.Find(directory)!;

        await sessions.SessionChildren.Single().DisposeAsync();
        await WaitUntilAsync(() => session.Child.ChildHasGone, "the end of the browser server was never noticed");
        await Assert.That(session.BrowserIsOpen).IsTrue()
            .Because("with no browser up nothing is asked of the server, and this would be about nothing");

        // The call lets go of the countdown after its answer is out, and until then a countdown that runs out closes nothing.
        await WaitUntilAsync(() => session.Idle!.ClosesAt is not null, "the call that brought the browser up never let go of the countdown");

        var closing = beginAsync();

        try
        {
            await WaitUntilAsync(() => closing.IsCompleted || rig.Logs.Logged(Dropped), "the close neither ended nor asked the browser server anything");
            await Assert.That(closing.IsCompleted).IsTrue()
                .Because("the close waits for an answer of a browser server that has gone");
        }
        finally
        {
            // Lets a close that did wait run out, so that the rig can be taken down.
            clock.Advance(SessionTimes.BrowserCloseCap);
        }

        await closing;

        async Task beginAsync()
        {
            switch (cause)
            {
                case SessionCloseCause.Caller:
                    var ended = await session.CloseForTheAgentAsync(client.Proxy.Connection, "the suite closing a session without a browser server", CancellationToken.None);

                    await Assert.That(ended).IsEqualTo(AgentClose.ServerEnded);
                    break;

                case SessionCloseCause.Idle:
                    clock.Advance(session.Idle!.Period);
                    await WaitUntilAsync(() => rig.Logs.Logged("Browser server ended after "), "the idle close never ended");
                    break;

                default:
                    await rig.Host.Sessions.CloseEverySessionAsync(cause);
                    break;
            }

            await Assert.That(session.Closed?.Cause).IsEqualTo(cause);
        }
    }

    private static async Task AssertAnsweredAsync(JsonObject answer) =>
        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(TextOf(answer));
}
