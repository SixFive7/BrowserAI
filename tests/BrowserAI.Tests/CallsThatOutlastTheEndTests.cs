// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The end of a background while a call still runs that does not stop when it is told to. The background
/// waits for it once, for as long as a browser's close may take, then closes every session and ends.
/// </summary>
internal sealed class CallsThatOutlastTheEndTests
{
    /// <summary>
    /// One session is open, with its browser up, and an open of a second one hangs. The end waits out its
    /// bound on the background's clock, says how many calls still ran, and closes the first session
    /// cleanly.
    /// </summary>
    [Test]
    public async Task TheEndWaitsItsBoundForACallThatDoesNotStopAndThenClosesTheSessions()
    {
        var clock = new ManualClock();
        var health = new HeldHealth();

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            static child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false,
            clock: clock,
            installHealth: health);

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var open = Path.Combine(sessions.Root, "open-at-the-end");

        await AssertAnsweredAsync(await client.CallAsync(SessionToolSurface.Init, InitArguments(open)));
        await AssertAnsweredAsync(await client.CallAsync("browser_navigate", new JsonObject
        {
            ["session"] = open,
            ["why"] = "the suite bringing the session's browser up",
            ["url"] = "data:text/html,<h1>ok</h1>",
        }));

        health.HoldTheNext();

        _ = await client.Client.BeginAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = InitArguments(Path.Combine(sessions.Root, "opening-at-the-end")),
        });

        try
        {
            await health.Held.WaitAsync(TestDefaults.InProcessHang);

            var ending = rig.Host.DisposeAsync().AsTask();

            await BackgroundServerRig.WaitUntilAsync(
                () => ending.IsCompleted || clock.UntilTheNewestTimerFires() == SessionTimes.BrowserCloseCap,
                "the end armed no wait for the call that still runs");

            clock.Advance(SessionTimes.BrowserCloseCap - TimeSpan.FromTicks(ManualClock.OneTick));

            await Assert.That(ending.IsCompleted).IsFalse();
            await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(1);

            clock.Advance(TimeSpan.FromTicks(ManualClock.OneTick));

            await ending.WaitAsync(TestDefaults.InProcessHang);

            await Assert.That(rig.Logs.Logged($"1 call(s) still ran {SessionTimes.BrowserCloseCap} after the background began to end. The sessions are closed all the same.")).IsTrue();

            // The open session was closed, and its browser with a close of its own.
            var first = sessions.SessionChildren[0];

            await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(0);
            await Assert.That(first.ToolCallsReceived.Count(static tool => tool == LiveSession.BrowserCloseTool)).IsEqualTo(1);
            await BackgroundServerRig.WaitUntilAsync(() => first.HasStopped, "the open session's browser server was never ended");
        }
        finally
        {
            health.GoOn();
        }

        // The call that was held goes on now, and what it opened is let go with its client.
        await client.EndAsync();
        await BackgroundServerRig.WaitUntilAsync(
            () => sessions.SessionChildren.All(static child => child.HasStopped) && rig.Host.Sessions.HeldCount is 0,
            "the session the held call opened was never let go");
    }

    private static JsonObject InitArguments(string directory) => new()
    {
        ["directory"] = directory,
        ["purpose"] = "a session of a background that ends",
        ["headed"] = false,
        ["transcript"] = false,
        ["captureNetwork"] = false,
        ["idleMinutes"] = 10,
    };

    private static async Task AssertAnsweredAsync(JsonObject answer) =>
        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(answer));

    /// <summary>
    /// Hears that an install is whole, which a session's open waits for without the call's own token. So it
    /// can hold an open that goes on after the background said that every call has to stop.
    /// </summary>
    private sealed class HeldHealth : IInstallHealth
    {
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _goOn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _holds;

        /// <summary>Completes once an open is held.</summary>
        public Task Held => _held.Task;

        public void HoldTheNext() => Volatile.Write(ref _holds, 1);

        public void GoOn() => _ = _goOn.TrySetResult();

        /// <inheritdoc />
        public Task BrokenAsync(string difference) => Task.CompletedTask;

        /// <inheritdoc />
        public async Task IntactAsync()
        {
            if (Interlocked.Exchange(ref _holds, 0) is 0)
            {
                return;
            }

            _ = _held.TrySetResult();
            await _goOn.Task;
        }
    }
}
