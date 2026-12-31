// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// Every close of a session's browser is recorded with its reason, a browser that ends by itself closes the
/// session, and every answer that sends an agent to <c>browserai_resume</c> says why the session was last closed.
/// </summary>
internal sealed class CloseReasonTests
{
    /// <summary>What the double answers a navigation with.</summary>
    private const string NavigateResult = """{"content":[{"type":"text","text":"Page URL: data:text/html,<h1>ok</h1>"}]}""";

    /// <summary>
    /// A job that Windows will not read for a moment says nothing of the browser in it, so the session stays open while
    /// the watch on the browser sees it up. An end that the watch sees closes the session, whatever the job says.
    /// </summary>
    [Test]
    public async Task AJobThatCannotBeReadDoesNotCloseASessionWhoseBrowserIsUp()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "job-not-readable");

        await InitAsync(rig, directory, headed: true);
        await NavigateAsync(rig, directory, "the call that brings the browser up");

        var child = sessions.SessionChildren.Single();

        child.JobQueryFailure = new System.ComponentModel.Win32Exception(5);

        var answered = await NavigateAsync(rig, directory, "a call while the job cannot be read");

        await Assert.That((bool?)answered["isError"]).IsNotEqualTo(true).Because(TextOf(answered));
        await Assert.That(child.HasStopped).IsFalse();
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.ClosedHistory).IsEmpty();

        child.CloseTheWindow(tellTheWatch: false);

        var refused = await NavigateAsync(rig, directory, "the call after the browser ended");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains("A person closed this session's browser window at");
        await WaitUntilAsync(() => child.HasStopped, "the session never ended its browser server after its browser ended");
    }

    /// <summary>
    /// <c>@playwright/mcp</c> answers a call after its window was closed by starting a new browser, so the call must
    /// not reach it.
    /// </summary>
    [Test]
    public async Task APersonClosingAHeadedWindowClosesTheSessionAndEveryAnswerSaysSo()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "window-closed");

        await InitAsync(rig, directory, headed: true);
        await NavigateAsync(rig, directory, "the call that brings the window up");

        var child = sessions.SessionChildren.Single();

        child.CloseTheWindow();

        await WaitUntilAsync(() => child.HasStopped, "the session never ended its browser server after the window closed");

        // The window is closed, so this session no longer keeps the browsers from a reinstall.
        await WaitUntilAsync(sessions.BrowsersAreFreeAsync, "the session kept the browsers from a reinstall after the person had closed its window");

        var refused = await NavigateAsync(rig, directory, "the call after a person closed the window");
        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(text).StartsWith("'browser_navigate' was not run: nothing was sent to the browser.");
        await Assert.That(text).Contains("A person closed this session's browser window at");
        await Assert.That(text).Contains($"Call {SessionToolSurface.Resume} with directory='{SessionPath.For(directory).FullPath}' first");

        // Refused and not forwarded: the double heard one navigation, and no second child was started.
        await Assert.That(child.ToolCallsReceived.Count(tool => tool == "browser_navigate")).IsEqualTo(1);
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);

        var record = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;

        await Assert.That(record.ClosedHistory.Select(close => close.Value.Cause).ToArray()).IsEquivalentTo([SessionCloseCause.WindowClosed]);
        await Assert.That(record.ClosedHistory[^1].Value.ExitCode).IsEqualTo(0);
        await Assert.That((await RecordedSession.LogOfAsync(directory)).Any(row =>
            row.Tool == CloseReasons.LogRowTool && row.Why.StartsWith("A person closed this session's browser window", StringComparison.Ordinal))).IsTrue();

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming after a person closed the window",

            // The last run's own settings, because a resume that changes them is held back once first.
            ["headed"] = true,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 60,
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(TextOf(resumed)).Contains("A person closed this session's browser window at");

        var caughtUp = await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite reading what the record says about the close",
        });

        await Assert.That(TextOf(caughtUp)).Contains("last recorded close: A person closed this session's browser window at");
    }

    /// <summary>
    /// The wait on the browser can be later than the resume that follows the closed window. That resume starts a new
    /// browser and says why, and does not say that the session is as it was.
    /// </summary>
    [Test]
    public async Task AResumeThatIsFasterThanTheWaitOnTheBrowserSeesThatItsWindowWasClosed()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "window-closed-just-before");

        await InitAsync(rig, directory, headed: true);
        await NavigateAsync(rig, directory, "the call that brings the window up");

        sessions.SessionChildren.Single().CloseTheWindow(tellTheWatch: false);

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming right after a person closed the window",
            ["headed"] = true,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 60,
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(TextOf(resumed)).Contains("A person closed this session's browser window at");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);

        var next = await NavigateAsync(rig, directory, "the call after that resume");

        await Assert.That((bool?)next["isError"]).IsNotEqualTo(true).Because(TextOf(next));
    }

    [Test]
    public async Task ABrowserThatEndsWithACodeIsACrashOrAKillAndWithZeroItsOwnExit()
    {
        foreach (var (code, says) in new[]
        {
            (1, "with exit code 1 (0x00000001), which a crash or a kill leaves"),
            (unchecked((int)0xC0000005), "with exit code -1073741819 (0xC0000005), which a crash or a kill leaves"),
            (0, "exited on its own at"),
        })
        {
#pragma warning disable CA2000 // Disposed on every path by the await using; the rule does not follow an awaited factory inside a loop.
            await using var sessions = await SessionsAsync();
#pragma warning restore CA2000
            await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

            var directory = Path.Combine(sessions.Root, $"ended-{code.ToString(CultureInfo.InvariantCulture)}");

            await InitAsync(rig, directory, headed: false);
            await NavigateAsync(rig, directory, "the call that brings the browser up");

            var child = sessions.SessionChildren.Single();

            child.CloseTheWindow(code);

            await WaitUntilAsync(() => child.HasStopped, "the session never ended its browser server after its browser ended");

            var refused = await NavigateAsync(rig, directory, "the call after the browser ended");

            await Assert.That((bool?)refused["isError"]).IsTrue();
            await Assert.That(TextOf(refused)).Contains(says);

            var record = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;

            await Assert.That(record.ClosedHistory[^1].Value.Cause)
                .IsEqualTo(code is 0 ? SessionCloseCause.BrowserEnded : SessionCloseCause.BrowserCrashed);
            await Assert.That(record.ClosedHistory[^1].Value.ExitCode).IsEqualTo(code);
        }
    }

    /// <summary>
    /// Both orders are driven, because either can happen: the wait on the browser's process hears of the end first,
    /// or the call's answer comes first. One warning is written, whichever it is.
    /// </summary>
    [Test]
    public async Task ABrowserThatEndsDuringACallIsOneWarningWithItsExitCodeWhicheverBrowserAiHearsFirst()
    {
        foreach (var waitFirst in new[] { true, false })
        {
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

#pragma warning disable CA2000 // Disposed on every path by the await using; the rule does not follow an awaited factory inside a loop.
            await using var sessions = await SessionsAsync(released.Task);
#pragma warning restore CA2000
            await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

            var directory = Path.Combine(sessions.Root, waitFirst ? "ended-wait-first" : "ended-answer-first");

            await InitAsync(rig, directory, headed: false);
            await NavigateAsync(rig, directory, "the call that brings the browser up");

            var child = sessions.SessionChildren.Single();
            var held = HeldCallAsync(rig, directory);

            await WaitUntilAsync(() => child.ToolCallsReceived.Contains(HeldTool), "the held call never reached the browser server");

            if (waitFirst)
            {
                child.CloseTheWindow(CrashCode);
            }
            else
            {
                child.CloseTheWindow(CrashCode, tellTheWatch: false);
                released.SetResult();
            }

            // Either is an answer: a JSON-RPC error when the session ended its browser server under the call, or
            // the double's own answer.
            var answered = await held;

            await WaitUntilSettledAsync(directory);

            if (!waitFirst)
            {
                child.TellTheWatch();
                await WaitUntilAsync(() => child.HasStopped, "the session never ended its browser server after its browser ended");
            }

            released.TrySetResult();

            var said = EndsDuringACall(rig);
            var why = $"{(waitFirst ? "the wait first" : "the answer first")}; the call was answered: {answered.Envelope.ToJsonString()}";

            await Assert.That(said.Count).IsEqualTo(1).Because(why);
            await Assert.That(said[0].Level).IsEqualTo(LogLevel.Warning).Because(why);
            await Assert.That(said[0].Message)
                .IsEqualTo($"The browser of {SessionPath.For(directory).FullPath} ended with exit code -1073741819 (0xC0000005) while '{HeldTool}' was running; BrowserAI had not asked it to close.")
                .Because(why);
        }
    }

    /// <summary>It came under no call, so only the close's record says how the browser ended.</summary>
    [Test]
    public async Task ABrowserThatEndsBetweenCallsIsNoSuchWarning()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "ended-between-calls");

        await InitAsync(rig, directory, headed: false);
        await NavigateAsync(rig, directory, "the call that brings the browser up");

        var child = sessions.SessionChildren.Single();

        child.CloseTheWindow(CrashCode);

        await WaitUntilAsync(() => child.HasStopped, "the session never ended its browser server after its browser ended");

        var refused = await NavigateAsync(rig, directory, "the call after the browser ended");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.ClosedHistory.Single().Value.ExitCode).IsEqualTo(CrashCode);
        await Assert.That(EndsDuringACall(rig)).IsEmpty();
    }

    /// <summary>The agent's own <c>browserai_close</c> asked for that end.</summary>
    [Test]
    public async Task ABrowserThatBrowserAiClosesUnderACallIsNoSuchWarning()
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await SessionsAsync(released.Task);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "closed-under-a-call");

        await InitAsync(rig, directory, headed: false);
        await NavigateAsync(rig, directory, "the call that brings the browser up");

        var child = sessions.SessionChildren.Single();

        // Two calls are outstanding on one client, so both are begun and their answers read in one place: a
        // client that waits for one answer drops the other's.
        var heldId = await rig.Client.BeginAsync("tools/call", HeldCall(directory));

        await WaitUntilAsync(() => child.ToolCallsReceived.Contains(HeldTool), "the held call never reached the browser server");

        var closeId = await rig.Client.BeginAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Close,
            ["arguments"] = new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite closing the browser while a call runs",
            },
        });

        await rig.Client.ReadUntilAsync(() => AnswerTo(rig, heldId) is not null && AnswerTo(rig, closeId) is not null);

        var closed = AnswerTo(rig, closeId)!;

        await Assert.That(closed["result"]?["isError"]?.GetValue<bool>()).IsNotEqualTo(true).Because(closed.ToJsonString());

        await WaitUntilSettledAsync(directory);
        released.TrySetResult();

        await Assert.That(Closes((await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!)).IsEquivalentTo(AskedAndConfirmed(SessionCloseCause.Caller));
        await Assert.That(EndsDuringACall(rig)).IsEmpty();
    }

    /// <summary>
    /// Firefox exits when its last tab is closed, so a clean exit beside a tab close is the agent's own doing; a
    /// crash beside one is not. Two calls of one session do run at the same time.
    /// </summary>
    [Test]
    public async Task ACallBesideATabCloseThatEndedTheBrowserIsNoSuchWarningAndACrashBesideItIsOne()
    {
        await BesideATabCloseAsync(0, SessionCloseCause.LastTabClosed);
        await BesideATabCloseAsync(CrashCode, SessionCloseCause.BrowserCrashed);
    }

    /// <summary>
    /// Holds a call open, starts a <c>browser_tabs</c> close beside it, ends the browser with
    /// <paramref name="code"/> while both run, answers the held call before the wait on the browser hears of it,
    /// and then reads what the session wrote and recorded.
    /// </summary>
    private static async Task BesideATabCloseAsync(int code, SessionCloseCause closedFor)
    {
        var snapshotReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tabsReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await SessionsAsync(snapshotReleased.Task, tabsReleased.Task);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, $"beside-a-tab-close-{code.ToString(CultureInfo.InvariantCulture)}");

        await InitAsync(rig, directory, headed: false);
        await NavigateAsync(rig, directory, "the call that brings the browser up");

        var child = sessions.SessionChildren.Single();

        // Two calls are outstanding on one client: see ABrowserThatBrowserAiClosesUnderACallIsNoSuchWarning.
        var heldId = await rig.Client.BeginAsync("tools/call", HeldCall(directory));

        await WaitUntilAsync(() => child.ToolCallsReceived.Contains(HeldTool), "the held call never reached the browser server");

        var tabCloseId = await rig.Client.BeginAsync("tools/call", new JsonObject
        {
            ["name"] = TabsTool,
            ["arguments"] = new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite closing the last tab beside a running call",
                ["action"] = "close",
            },
        });

        await WaitUntilAsync(() => child.ToolCallsReceived.Contains(TabsTool), "the tab close never reached the browser server");

        // The browser ends while both run, and the held call's answer reaches BrowserAI before the wait on the
        // browser hears of it.
        child.CloseTheWindow(code, tellTheWatch: false);
        snapshotReleased.SetResult();

        await rig.Client.ReadUntilAsync(() => AnswerTo(rig, heldId) is not null);
        await WaitUntilSettledAsync(directory);

        tabsReleased.SetResult();

        await rig.Client.ReadUntilAsync(() => AnswerTo(rig, tabCloseId) is not null);
        await WaitUntilSettledAsync(directory, TabsTool);

        child.TellTheWatch();

        await WaitUntilAsync(() => child.HasStopped, "the session never ended its browser server after its browser ended");

        // The session hands its close to the store's thread and ends the browser server without waiting for the
        // write, so the record can come after the stop.
        var path = SessionPath.For(directory);

        await WaitUntilAsync(
            async () => (await SessionLock.ReadRecordAsync(path))?.ClosedHistory.Count > 0,
            "the session never recorded the close of its browser");

        var said = EndsDuringACall(rig);
        var why = code is 0 ? "a clean exit beside a tab close" : "a crash beside a tab close";

        await Assert.That((await SessionLock.ReadRecordAsync(path))!.ClosedHistory.Single().Value.Cause).IsEqualTo(closedFor).Because(why);

        if (code is 0)
        {
            await Assert.That(said).IsEmpty().Because(why);
            return;
        }

        await Assert.That(said.Count).IsEqualTo(1).Because(why);
        await Assert.That(said[0].Message)
            .IsEqualTo($"The browser of {SessionPath.For(directory).FullPath} ended with exit code -1073741819 (0xC0000005) while '{HeldTool}' was running; BrowserAI had not asked it to close.")
            .Because(why);
    }

    /// <summary>Only a tab close that left no tab open makes the browser's end the agent's own doing.</summary>
    [Test]
    public async Task AWindowClosedAfterATabCloseThatLeftATabIsThePersonsDoing()
    {
        await AfterATabCloseAsync(
            "one-tab-left",
            $"### Result\n{new UpstreamTab(0, IsCurrent: true, "ok", "http://127.0.0.1:1/", Crashed: false).Line}",
            SessionCloseCause.WindowClosed,
            "A person closed this session's browser window at");
        await AfterATabCloseAsync(
            "no-tab-left",
            "### Result\nNo open tabs. Navigate to a URL to create one.",
            SessionCloseCause.LastTabClosed,
            "after browser_tabs closed its last tab");
    }

    /// <summary>
    /// Closes a tab in a session with a window, ends the browser once that call is over, and reads the reason the
    /// session recorded and the next call is given.
    /// </summary>
    /// <param name="name">The session's folder name.</param>
    /// <param name="left">What Playwright answers the tab close with: the tabs that are left.</param>
    /// <param name="closedFor">The close the session must record.</param>
    /// <param name="said">What the next call must be told.</param>
    private static async Task AfterATabCloseAsync(string name, string left, SessionCloseCause closedFor, string said)
    {
        var answer = new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = left }),
        }.ToJsonString();

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
                child.Tools[TabsTool] = new FakeToolBehaviour { RawResult = answer };
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, name);

        await InitAsync(rig, directory, headed: true);
        await NavigateAsync(rig, directory, "the call that brings the window up");

        var tabClosed = await CallAsync(rig, TabsTool, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing a tab",
            ["action"] = "close",
            ["index"] = 1,
        });

        await Assert.That((bool?)tabClosed["isError"]).IsNotEqualTo(true).Because(TextOf(tabClosed));

        // Settled, so the tab close no longer runs when the browser ends.
        await WaitUntilSettledAsync(directory, TabsTool);

        var child = sessions.SessionChildren.Single();

        child.CloseTheWindow();

        await WaitUntilAsync(() => child.HasStopped, "the session never ended its browser server after its browser ended");

        var refused = await NavigateAsync(rig, directory, "the call after the browser ended");

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(name);
        await Assert.That(TextOf(refused)).Contains(said).Because(name);

        var path = SessionPath.For(directory);

        await WaitUntilAsync(
            async () => (await SessionLock.ReadRecordAsync(path))?.ClosedHistory.Count > 0,
            "the session never recorded the close of its browser");

        await Assert.That((await SessionLock.ReadRecordAsync(path))!.ClosedHistory.Single().Value.Cause).IsEqualTo(closedFor).Because(name);
    }

    [Test]
    public async Task TheCallersOwnCloseIsRecordedWithItsClientAndItsReason()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "closed-by-the-caller");

        await InitAsync(rig, directory, headed: false);
        await NavigateAsync(rig, directory, "the call that brings the browser up");

        var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "done with the checkout page",
        });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));

        var refused = await NavigateAsync(rig, directory, "the call after the caller's own close");

        await Assert.That(TextOf(refused)).Contains($"by a {SessionToolSurface.Close} call from this conversation, which gave the reason \"done with the checkout page\".");

        var record = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;
        var close = record.ClosedHistory[^1].Value;

        await Assert.That(Closes(record)).IsEquivalentTo(AskedAndConfirmed(SessionCloseCause.Caller));
        await Assert.That(close.Why).IsEqualTo("done with the checkout page");

        // The conversation's client and folder, and never a pid. This client has no folder.
        await Assert.That(close.By).IsEqualTo("BrowserAI.RawPipeClient");
    }

    /// <summary>
    /// The first client closes the browser and goes, the background lets the closed session go, and the second
    /// client is refused with the first one's close as the reason.
    /// </summary>
    [Test]
    public async Task AnotherClientsCloseIsNamedToTheNextClient()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var first = await rig.ConnectAsync(clientName: "agent-one");
        var directory = Path.Combine(sessions.Root, "closed-by-another-client");

        _ = await first.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session two clients meet",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await first.CallAsync("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the first client bringing the browser up",
            ["url"] = "data:text/html,<h1>one</h1>",
        });

        _ = await first.CallAsync(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the first client is finished with it",
        });

        await first.EndAsync();

        await WaitUntilAsync(() => rig.Host.Sessions.Find(directory) is null, "the closed session was never let go after its client went");

        var second = await rig.ConnectAsync(clientName: "agent-two");

        var refused = await second.CallAsync("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the second client arriving at the session",
            ["url"] = "data:text/html,<h1>two</h1>",
        });

        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(text).Contains("Its last close: This session was closed at");
        await Assert.That(text).Contains($"by a {SessionToolSurface.Close} call from a conversation (agent-one)");
        await Assert.That(text).DoesNotContain("pid");
        await Assert.That(text).Contains("which gave the reason \"the first client is finished with it\"");
    }

    /// <summary>
    /// The background says why it ends through <see cref="SessionManager.ShuttingDownBecause"/>. When it says nothing,
    /// the close is recorded as that of a client that went away.
    /// </summary>
    [Test]
    public async Task AShutdownRecordsItsCauseAndTheNextResumeSaysIt()
    {
        var causes = new (SessionCloseCause? Declared, SessionCloseCause Recorded, string Said)[]
        {
            (null, SessionCloseCause.ServerShutDown, "because the BrowserAI holding it shut down when its client, agent-one, went away"),
            (SessionCloseCause.Updating, SessionCloseCause.Updating, "to install an update."),
            (SessionCloseCause.Stopped, SessionCloseCause.Stopped, "because it was asked to stop."),
            (SessionCloseCause.Failed, SessionCloseCause.Failed, "because it ended on a failure, which its log names."),
        };

        foreach (var (declared, recorded, said) in causes)
        {
            var directory = Path.Combine(await ScratchRoot.PathAsync(), $"shut-down-{Guid.NewGuid():N}");

            await using (var sessions = await SessionsAsync())
            {
                await using var rig = await SessionHostRig.StartAsync(sessions);

                var client = await rig.ConnectAsync(clientName: "agent-one");

                await OpenWithABrowserAsync(client, directory);

                if (declared is { } cause)
                {
                    rig.Host.Sessions.ShuttingDownBecause(cause);
                }

                await rig.Host.DisposeAsync();
            }

            var record = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;
            var close = record.ClosedHistory[^1].Value;

            await Assert.That(Closes(record)).IsEquivalentTo(AskedAndConfirmed(recorded));

#pragma warning disable CA2000 // Disposed on every path by the await using; the rule does not follow an awaited factory inside a loop.
            await using (var sessions = await SessionsAsync())
#pragma warning restore CA2000
            {
                await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

                var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
                {
                    ["directory"] = directory,
                    ["why"] = "the suite resuming after the BrowserAI that held it ended",
                    ["headed"] = false,
                    ["transcript"] = false,
                    ["captureNetwork"] = false,
                    ["idleMinutes"] = 10,
                });

                await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
                await Assert.That(TextOf(resumed)).Contains("why this session was last closed: BrowserAI closed this session");
                await Assert.That(TextOf(resumed)).Contains(said).Because($"a shutdown told {declared?.ToString() ?? "nothing"} says so");
            }
        }
    }

    [Test]
    public async Task TheUpdatesCloseOfEverySessionRecordsTheUpdateAsItsReason()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync(clientName: "agent-one");
        var directory = Path.Combine(sessions.Root, "closed-for-an-update");

        await OpenWithABrowserAsync(client, directory);

        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        await new Background.BackgroundSessions(rig.Host).CloseAllAsync(hang.Token);

        var close = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.LastClose!;

        await Assert.That(close.Value.Cause).IsEqualTo(SessionCloseCause.Updating);
        await Assert.That(CloseReasons.Of(close)).IsEqualTo($"BrowserAI closed this session at {SessionErrors.When(close.At)} to install an update.");
    }

    /// <summary>
    /// The background serves on when an update cannot be handed over. A session opened after that still has to be
    /// closed at the background's end, or its browser's last writes are lost with the process.
    /// </summary>
    [Test]
    public async Task ASessionOpenedAfterAnUpdateThatCameToNothingIsClosedCleanlyAtTheBackgroundsEnd()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync(clientName: "agent-one");
        var directory = Path.Combine(sessions.Root, "opened-after-the-update");

        await OpenWithABrowserAsync(client, Path.Combine(sessions.Root, "open-as-the-update-began"));

        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        var background = new Background.BackgroundSessions(rig.Host);

        await background.CloseAllAsync(hang.Token);

        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(0).Because("the update closes every session");

        // The hand-over failed here, so the background serves on.
        background.OpenAgain();
        await OpenWithABrowserAsync(client, directory);

        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(1);

        // It ends for a stop, as Program.RunTheBackgroundAsync does.
        rig.Host.Sessions.ShuttingDownBecause(SessionCloseCause.Stopped);
        await rig.Host.DisposeAsync();

        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(0).Because("the background's end closes every session it holds");

        var close = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.LastClose;

        await Assert.That(close).IsNotNull().Because("a session closed cleanly records its close");
        await Assert.That(close!.Value.Cause).IsEqualTo(SessionCloseCause.Stopped);
    }

    [Test]
    public async Task TheBackgroundsEndClosesEverySessionForTheStateItEndsIn()
    {
        await Assert.That(Program.WhySessionsClose(Background.BackgroundState.Updating)).IsEqualTo(SessionCloseCause.Updating);
        await Assert.That(Program.WhySessionsClose(Background.BackgroundState.Stopping)).IsEqualTo(SessionCloseCause.Stopped);
        await Assert.That(Program.WhySessionsClose(Background.BackgroundState.Serving)).IsEqualTo(SessionCloseCause.Failed);
    }

    /// <summary>
    /// What a killed BrowserAI leaves is written by hand, an opening with no close after it, because a test cannot
    /// kill the process it runs in.
    /// </summary>
    [Test]
    public async Task AnOpeningNoCloseFollowedIsReadAsAKillOrACrash()
    {
        var directory = Path.Combine(await ScratchRoot.PathAsync(), $"killed-holder-{Guid.NewGuid():N}");

        await using (var sessions = await SessionsAsync())
        {
            await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

            await InitAsync(rig, directory, headed: false);
        }

        var location = SessionPath.For(directory);
        var taken = await SessionLock.TryAcquireAsync(location, new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a holder the suite plays dead" }, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        await using (var held = taken.Acquired!)
        {
            await held.AppendLifecycleAsync(RecordFields.Opened, SessionToolSurface.Resume);
        }

        await using (var sessions = await SessionsAsync())
        {
            await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

            var refused = await NavigateAsync(rig, directory, "a call to a session nobody drives here");

            await Assert.That(TextOf(refused)).Contains("Its last close: No close was recorded after this session was last opened, at");
            await Assert.That(TextOf(refused)).Contains("the BrowserAI holding it ended without closing it, which a kill, a crash, a sign-out or the machine stopping does.");

            var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
            {
                ["directory"] = directory,
                ["why"] = "the suite resuming after a holder that died",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            await Assert.That(TextOf(resumed)).Contains("why this session was last closed: No close was recorded after this session was last opened");
        }

        // The resume that found it writes it down, so it no longer has to be inferred.
        await Assert.That((await SessionLock.ReadRecordAsync(location))!.ClosedHistory.Any(close => close.Value.Cause is SessionCloseCause.Unrecorded)).IsTrue();
    }

    [Test]
    public async Task AKeptWindowAPersonClosesIsRecordedAsTheirsAndLetGo()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = Path.Combine(sessions.Root, "kept-window-closed");

        _ = await client.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a headed session kept while its client is away",
            ["headed"] = true,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 60,
        });

        _ = await client.CallAsync("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "bringing the window up",
            ["url"] = "data:text/html,<h1>kept</h1>",
        });

        var child = sessions.SessionChildren.Single();

        await client.EndAsync();

        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull().Because("a headed session is kept while its window is open");

        child.CloseTheWindow();

        await WaitUntilAsync(() => rig.Host.Sessions.Find(directory) is null, "a kept session whose window was closed was never let go");

        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.ClosedHistory.Single().Value.Cause).IsEqualTo(SessionCloseCause.WindowClosed);

        var back = await rig.ConnectAsync();

        var resumed = await back.CallAsync(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the client coming back to its session",

            // The last run's own settings: a resume that changes them is held back once first.
            ["headed"] = true,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 60,
        });

        await Assert.That(TextOf(resumed)).Contains("why this session was last closed: A person closed this session's browser window at");
    }

    /// <summary>
    /// The conversation that made the close is told "this conversation", another one gets its client and folder, and
    /// the record says "a conversation". No process id appears in any of them.
    /// </summary>
    [Test]
    public async Task AnotherConversationsCloseNamesItsClientAndFolderAndNeverAPid()
    {
        var closer = new CallerConnection(clientProcessId: 4242) { Folder = @"C:\Source\BrowserAI" };
        var reader = new CallerConnection(clientProcessId: 4343) { Folder = @"C:\Source\Elsewhere" };

        closer.Introduced("claude-code");
        reader.Introduced("codex-mcp-client");

        // An app with one connection for all its conversations is named by the app, because its folder is the
        // app's own.
        var whole = new CallerConnection(clientProcessId: 4444) { Folder = @"C:\someone\.dsh\profiles\desktop" };

        whole.Introduced("dsh-mcp-client");
        await Assert.That(whole.Conversation()).IsEqualTo("DeepSeek Harness");

        foreach (var cause in new[] { SessionCloseCause.Caller, SessionCloseCause.SettingsChanged })
        {
            var closure = new SessionClosure(cause, DateTimeOffset.UnixEpoch, IdlePeriod: null)
            {
                ClosedBy = closer,
                By = closer.Conversation(),
                Why = "the suite closing it",
            };

            var toAnother = CloseReasons.Of(closure, reader);
            var toItsOwn = CloseReasons.Of(closure, closer);
            var forTheRecord = CloseReasons.Of(closure, asking: null);

            await Assert.That(toAnother).Contains("call from another conversation (Claude Code in BrowserAI), which gave the reason \"the suite closing it\".").Because(toAnother);
            await Assert.That(toItsOwn).Contains("call from this conversation, which gave the reason \"the suite closing it\".").Because(toItsOwn);
            await Assert.That(forTheRecord).Contains("call from a conversation (Claude Code in BrowserAI), which gave the reason \"the suite closing it\".").Because(forTheRecord);

            foreach (var said in new[] { toAnother, toItsOwn, forTheRecord })
            {
                await Assert.That(said).DoesNotContain("pid").Because(said);
                await Assert.That(said).DoesNotContain("4242").Because(said);
            }
        }
    }

    /// <summary>
    /// <c>@playwright/mcp</c> would answer the call after the kill by starting a new browser, so that call must not
    /// reach it.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealChromiumAKilledBrowserClosesTheSessionWithItsExitCode()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "real-killed");

        await InitAsync(rig, directory, headed: false);

        var navigated = await NavigateAsync(rig, directory, "the call that starts the real browser");

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

        var child = sessions.RealSessionChildren.Single();
        var executable = Path.Combine(BrowserAiPaths.BrowsersDirectory, $"chromium-{BrowserAiPaths.ChromiumRevision}", ProvisionedBrowsers.ExecutableWithin(ProvisionedBrowsers.Chromium)!);

        int processId;
        long created;

        using (var browser = BrowserProcesses.HoldStartedBy(child.Job!, child.ProcessId!.Value, executable)
            ?? throw new InvalidOperationException($"No process in the session's job runs '{executable}'."))
        {
            (processId, created) = (browser.ProcessId, browser.CreatedFileTime);
        }

        ProcessIdentity.Terminate(processId, created);

        await WaitUntilAsync(
            async () => (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.ClosedHistory.Count is not 0,
            "the session never recorded its killed browser",
            TestDefaults.ProcessHang);

        var close = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.ClosedHistory.Single().Value;

        await Assert.That(close.Cause).IsEqualTo(SessionCloseCause.BrowserCrashed);
        await Assert.That(close.ExitCode).IsEqualTo(ProcessIdentity.TerminationExitCode);

        var refused = await NavigateAsync(rig, directory, "the call after the browser was killed");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains("which a crash or a kill leaves");
    }

    /// <summary>
    /// Sessions whose doubles answer a navigation and a close, and hold a call of <see cref="HeldTool"/> or
    /// <see cref="TabsTool"/> open until the task given for it completes.
    /// </summary>
    /// <remarks>
    /// Their clock stands still, so no call turns into one that is <c>still_running</c> and no close runs out of its time,
    /// however late the PC gets to them.
    /// </remarks>
    private static async Task<RigSessionEnvironment> SessionsAsync(Task? holdUntil = null, Task? holdTheTabsUntil = null) =>
        await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();

                if (holdUntil is not null)
                {
                    child.Tools[HeldTool] = new FakeToolBehaviour { HoldUntil = holdUntil };
                }

                if (holdTheTabsUntil is not null)
                {
                    child.Tools[TabsTool] = new FakeToolBehaviour { HoldUntil = holdTheTabsUntil };
                }
            },
            opensDefaultSession: false,
            clock: new ManualClock());

    /// <summary>The tool whose call the double holds open while its browser ends.</summary>
    private const string HeldTool = "browser_snapshot";

    /// <summary>Playwright's tab tool, whose <c>close</c> ends Firefox when it closes the last tab.</summary>
    private const string TabsTool = "browser_tabs";

    /// <summary>The code of an access violation.</summary>
    private const int CrashCode = unchecked((int)0xC0000005);

    /// <summary>The event id of <c>SessionLog.BrowserEndedDuringACall</c>.</summary>
    private const int EndedDuringACallEvent = 14;

    /// <summary>Sends the call the double holds open. Its answer may be a JSON-RPC error.</summary>
    private static Task<RawResponse> HeldCallAsync(McpTestHarness rig, string directory) =>
        rig.Client.SendAsync("tools/call", HeldCall(directory));

    /// <summary>The parameters of a call of <see cref="HeldTool"/> on a session.</summary>
    private static JsonObject HeldCall(string directory) => new()
    {
        ["name"] = HeldTool,
        ["arguments"] = new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the call the browser ends under",
        },
    };

    /// <summary>The answer the client has read to one request, or <see langword="null"/> before it has one.</summary>
    private static JsonObject? AnswerTo(McpTestHarness rig, int id) =>
        rig.Client.FramesReceived
            .Where(static frame => frame.Length is not 0)
            .Select(static frame => JsonNode.Parse(FrameChannel.TextOf(frame)) as JsonObject)
            .FirstOrDefault(envelope => envelope?["id"] is JsonValue answered && answered.TryGetValue<int>(out var number) && number == id);

    /// <summary>
    /// Waits until a held call's row in the session's record is settled. That happens after the call's scope has
    /// ended, so whatever the scope writes is written by then.
    /// </summary>
    private static Task WaitUntilSettledAsync(string directory, string tool = HeldTool) =>
        WaitUntilAsync(
            async () => (await RecordedSession.LogOfAsync(directory)).Any(row => row.Tool == tool && row.Outcome != SessionStore.InFlight),
            $"the row of the held '{tool}' call in the session's record was never settled");

    /// <summary>Every close in a record, with whether nothing had confirmed it when it was written.</summary>
    private static IEnumerable<(SessionCloseCause Cause, bool Unconfirmed)> Closes(SessionRecord record) =>
        record.ClosedHistory.Select(static close => (close.Value.Cause, close.Value.Unconfirmed));

    /// <summary>The two statements of one close by BrowserAI: from before the browser is asked, and from its answer.</summary>
    private static (SessionCloseCause Cause, bool Unconfirmed)[] AskedAndConfirmed(SessionCloseCause cause) => [(cause, true), (cause, false)];

    /// <summary>Every line the sessions wrote that says a browser ended during a call.</summary>
    private static List<LogRecord> EndsDuringACall(McpTestHarness rig) =>
        [.. rig.Logs.Records.Where(record => record.EventId.Id is EndedDuringACallEvent && record.Category == typeof(LiveSession).FullName)];

    private static async Task InitAsync(McpTestHarness rig, string directory, bool headed)
    {
        var answer = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose closes the suite reads",
            ["headed"] = headed,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = headed ? 60 : 10,
        });

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The arm could not open '{directory}': {TextOf(answer)}");
        }
    }

    /// <summary>Opens a session through a connection to the background and brings its browser up.</summary>
    private static async Task OpenWithABrowserAsync(HostConnection client, string directory)
    {
        var opened = await client.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose closes the suite reads",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        if ((bool?)opened["isError"] is true)
        {
            throw new InvalidOperationException($"The arm could not open '{directory}': {TextOf(opened)}");
        }

        _ = await client.CallAsync("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the call that brings the browser up",
            ["url"] = "data:text/html,<h1>ok</h1>",
        });
    }
}
