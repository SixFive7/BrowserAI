// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What a session does once its browser has been closed, what a resume applies and when, and what a
/// shutdown does to every browser at once.
/// </summary>
/// <remarks>
/// After a close every browser call is refused until <c>browserai_resume</c>. Without that refusal
/// Playwright would start a new browser on a blank page, and the AI would work on as though nothing
/// had happened. Most tests use a double for Playwright, which says itself whether its browser is
/// open (<see cref="FakePlaywrightChild.BrowserIsOpen"/>).
/// </remarks>
internal sealed class SessionCloseTests
{
    /// <summary>What the double answers a navigation with.</summary>
    private const string NavigateResult = """{"content":[{"type":"text","text":"Page URL: data:text/html,<h1>ok</h1>"}]}""";

    /// <summary>The page Chromium opens when it restores nothing.</summary>
    private const string NewTabPage = "chrome://new-tab-page/";

    /// <summary>The idle period of the test that drives the timer; nothing waits for it.</summary>
    private static readonly TimeSpan ShortPeriod = TimeSpan.FromMilliseconds(800);

    /// <summary>
    /// After the idle close, the next call is refused with a sentence that names
    /// <c>browserai_resume</c> and the period, says nothing was run, and says what was kept and lost.
    /// The resume then starts a new child that answers.
    /// </summary>
    [Test]
    public async Task AfterTheIdleCloseEveryCallIsRefusedUntilResumeAndTheResumeStartsANewChild()
    {
        var clock = new ManualClock();

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false,
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "idle-closed");
        var location = SessionPath.For(directory).FullPath;

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session left to go idle",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await NavigateAsync(rig, directory, "the call that starts the browser and arms the timer");

        var first = sessions.SessionChildren[0];

        await WaitUntilAsync(
            () =>
            {
                clock.Advance(ShortPeriod);
                return first.HasStopped;
            },
            "the idle close never ended the session's child, however far the clock was moved");

        var refused = await NavigateAsync(rig, directory, "the call that meets a closed session");
        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(text).StartsWith("'browser_navigate' was not run: nothing was sent to the browser.");
        await Assert.That(text).Contains($"Call {SessionToolSurface.Resume} with directory='{location}' first");
        await Assert.That(text).Contains(SessionErrors.Duration(ShortPeriod));
        await Assert.That(text).Contains("Kept:");
        await Assert.That(text).Contains("Lost:");

        // Nothing reached a child: the closed one is gone and no other was started.
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);
        await Assert.That(first.ToolCallsReceived.Count(tool => tool == "browser_navigate")).IsEqualTo(1);

        // The refusal is in the record, as every refused call is.
        await Assert.That((await RecordedSession.LogOfAsync(directory)).Any(row =>
            row.Tool == "browser_navigate" && row.Outcome == SessionStore.Failed)).IsTrue();

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming a session the timer closed",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(resumed)).Contains("BrowserAI closed this session's browser at");
        await Assert.That(TextOf(resumed)).Contains(SessionAnswers.WhatTheFirstBrowserCallReopens);

        // This connection made the session, and a resume that opens it again must not say otherwise.
        await Assert.That(TextOf(resumed)).DoesNotContain("this connection did not create");

        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);

        var after = await NavigateAsync(rig, directory, "the call the new child answers");

        await Assert.That((bool?)after["isError"]).IsNotEqualTo(true);
        await Assert.That(sessions.SessionChildren[1].ToolCallsReceived).Contains("browser_navigate");
    }

    /// <summary>
    /// <c>browserai_close</c> ends the session's browser and keeps the session: the browser gets a
    /// clean close, the child is ended, the answer says what was kept, and every later call is refused
    /// until a resume, with a reason that names who closed it.
    /// </summary>
    [Test]
    public async Task BrowserAiCloseEndsTheBrowserKeepsTheSessionAndSaysWhoClosedIt()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour
                {
                    RawResult = """{"content":[{"type":"text","text":"### Result\nNo open tabs. Navigate to a URL to create one."}]}""",
                };
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "closed-by-the-agent");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose agent closes its browser",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await NavigateAsync(rig, directory, "the call that starts the browser");

        var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing the browser it opened",
        });

        // BrowserAI's own answer, and not Playwright's.
        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
        await Assert.That(TextOf(closed)).IsEqualTo(SessionAnswers.ClosedByTheAgent);

        var first = sessions.SessionChildren[0];

        await Assert.That(first.ToolCallsReceived.Count(tool => tool == LiveSession.BrowserCloseTool)).IsEqualTo(1);
        await WaitUntilAsync(() => first.HasStopped, "browserai_close never ended the session's child");

        // The close's own row is settled as answered.
        await Assert.That((await RecordedSession.LogOfAsync(directory)).Any(row =>
            row.Tool == SessionToolSurface.Close && row.Outcome == SessionStore.Successful)).IsTrue();

        var refused = await NavigateAsync(rig, directory, "the call after the agent's own close");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains($"by a {SessionToolSurface.Close} call from this conversation, which gave the reason \"the suite closing the browser it opened\"");
        await Assert.That(TextOf(refused)).Contains(SessionToolSurface.Resume);

        // The timer's sentence belongs to the timer's close and to nothing else.
        await Assert.That(TextOf(refused)).DoesNotContain("because no call had named the session for");

        // Nothing reached a child.
        await Assert.That(first.ToolCallsReceived.Count(tool => tool == "browser_navigate")).IsEqualTo(1);

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming after its own close",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(resumed)).Contains($"by a {SessionToolSurface.Close} call");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);

        var after = await NavigateAsync(rig, directory, "the call the new child answers");

        await Assert.That((bool?)after["isError"]).IsNotEqualTo(true);
    }

    /// <summary>
    /// When the browser server ends during the close, nobody can say that the browser finished. So the
    /// answer says what may be lost, also after a resume that closed the browser for other settings.
    /// </summary>
    /// <remarks>
    /// It runs with and without network capture, because the browser writes the capture as it closes,
    /// so then that file is lost too.
    /// </remarks>
    [Test]
    public async Task ABrowserServerThatEndsDuringACloseIsNotAnsweredAsACleanClose()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { DieWithoutAnswering = true };
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        foreach (var capture in new[] { false, true })
        {
            var directory = Path.Combine(sessions.Root, $"server-ended-in-the-close-{capture}");
            var switched = Path.Combine(sessions.Root, $"server-ended-in-the-switch-{capture}");

            // What a run that captures the network has lost as well, and any other has not.
            var lost = capture ? $" {SessionAnswers.TheCaptureIsLost}" : string.Empty;

            foreach (var opened in new[] { directory, switched })
            {
                _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
                {
                    ["directory"] = opened,
                    ["purpose"] = "the session whose browser server ends while it closes",
                    ["headed"] = false,
                    ["transcript"] = false,
                    ["captureNetwork"] = capture,
                    ["idleMinutes"] = 10,
                });

                _ = await NavigateAsync(rig, opened, "the call that starts the browser");
            }

            var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite closing a browser whose server ends meanwhile",
            });

            await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
            await Assert.That(TextOf(closed)).IsEqualTo(SessionAnswers.ClosedWhenTheServerEnded + lost);

            // The switch: held back once, and sent again it closes the browser itself.
            JsonObject withAWindow() => new()
            {
                ["directory"] = switched,
                ["why"] = "the suite asking for a window",
                ["headed"] = true,
                ["transcript"] = false,
                ["captureNetwork"] = capture,
                ["idleMinutes"] = 60,
            };

            var held = await CallAsync(rig, SessionToolSurface.Resume, withAWindow());

            await Assert.That((bool?)held["isError"]).IsTrue().Because(TextOf(held));

            var resumed = await CallAsync(rig, SessionToolSurface.Resume, withAWindow());

            await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
            await Assert.That(TextOf(resumed)).Contains(SessionAnswers.SwitchedWhenTheServerEnded + lost);
            await Assert.That(TextOf(resumed).Contains(SessionAnswers.TheCaptureIsLost, StringComparison.Ordinal)).IsEqualTo(capture);
        }
    }

    /// <summary>
    /// Whether the browser closed stands in its own answer. An error that comes before the close says that it did
    /// not, and the errors of a page beside the code that closed the browser say nothing against it. What was not
    /// confirmed is said to whoever uses the session next, here and in the record.
    /// </summary>
    [Test]
    [Arguments("closed", """{"content":[{"type":"text","text":"### Result\nNo open tabs."}]}""", true)]
    [Arguments("closed-with-page-errors", """{"isError":true,"content":[{"type":"text","text":"### Error\nReferenceError: x is not defined\n### Ran Playwright code\nawait browser.close();"}]}""", true)]
    [Arguments("failed-before-the-close", """{"isError":true,"content":[{"type":"text","text":"### Error\nError: the session file could not be written"}]}""", false)]
    [Arguments("server-ended", null, false)]
    public async Task ACloseSaysWhetherTheBrowserConfirmedIt(string name, string? answer, bool confirmed)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };
                child.Tools[LiveSession.BrowserCloseTool] = answer is null
                    ? new FakeToolBehaviour { DieWithoutAnswering = true }
                    : new FakeToolBehaviour { RawResult = answer };
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, name);

        JsonObject opening(string reason, bool headed) => new()
        {
            ["directory"] = directory,
            [reason] = "the suite reading what a close is said to have kept",
            ["headed"] = headed,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = headed ? 60 : 10,
        };

        _ = await CallAsync(rig, SessionToolSurface.Init, opening("purpose", headed: false));
        _ = await NavigateAsync(rig, directory, "the call that starts the browser");

        var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing the browser",
        });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
        await Assert.That(TextOf(closed)).IsEqualTo(
            confirmed ? SessionAnswers.ClosedByTheAgent
            : answer is null ? SessionAnswers.ClosedWhenTheServerEnded
            : SessionAnswers.ClosedWhenTheCloseFailed);

        var record = await SessionLock.ReadRecordAsync(SessionPath.For(directory));

        await Assert.That(record!.LastClose!.Value.Cause).IsEqualTo(SessionCloseCause.Caller);
        await Assert.That(record.LastClose.Value.Unconfirmed).IsEqualTo(!confirmed);

        var refused = await NavigateAsync(rig, directory, "the call after the close");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused).Contains(CloseReasons.NotConfirmed, StringComparison.Ordinal)).IsEqualTo(!confirmed);

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, opening("why", headed: false));

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(TextOf(resumed).Contains(CloseReasons.NotConfirmed, StringComparison.Ordinal)).IsEqualTo(!confirmed);

        // The close that a resume with other settings makes, which is held back once.
        _ = await NavigateAsync(rig, directory, "the call that starts the browser again");
        _ = await CallAsync(rig, SessionToolSurface.Resume, opening("why", headed: true));

        var switched = await CallAsync(rig, SessionToolSurface.Resume, opening("why", headed: true));

        await Assert.That((bool?)switched["isError"]).IsNotEqualTo(true).Because(TextOf(switched));
        await Assert.That(TextOf(switched).Contains(SessionAnswers.SwitchedWhenTheServerEnded, StringComparison.Ordinal)).IsEqualTo(answer is null);
        await Assert.That(TextOf(switched).Contains(SessionAnswers.SwitchedWhenTheCloseFailed, StringComparison.Ordinal)).IsEqualTo(!confirmed && answer is not null);
    }

    /// <summary>
    /// <c>browserai_close</c> with no browser up closes the session all the same, and sends no
    /// <c>browser_close</c>: Playwright would start a browser in order to close it.
    /// </summary>
    [Test]
    public async Task BrowserAiCloseWithNoBrowserUpClosesTheSessionWithoutStartingOne()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "nothing-to-close");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose browser never started",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing a browser that never started",
        });

        var first = sessions.SessionChildren[0];

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
        await Assert.That(TextOf(closed)).IsEqualTo(SessionAnswers.ClosedWithNoBrowserUp);
        await Assert.That(first.ToolCallsReceived).DoesNotContain(LiveSession.BrowserCloseTool);
        await WaitUntilAsync(() => first.HasStopped, "browserai_close left the child of a session with no browser running");

        // And the closed session does not stop a reinstall of the browsers.
        await Assert.That(await sessions.BrowsersAreFreeAsync()).IsTrue();

        // The row is written and settled like any call's.
        await Assert.That((await RecordedSession.LogOfAsync(directory)).Any(row =>
            row.Tool == SessionToolSurface.Close && row.Outcome == SessionStore.Successful)).IsTrue();

        // And the session is closed: the next call is refused, and nothing new starts.
        var after = await NavigateAsync(rig, directory, "the call after a close that found nothing up");

        await Assert.That((bool?)after["isError"]).IsTrue();
        await Assert.That(TextOf(after)).Contains(SessionToolSurface.Resume);
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);
        await Assert.That(first.ToolCallsReceived).DoesNotContain("browser_navigate");
    }

    /// <summary>
    /// <c>browserai_close</c> with nothing to close is an answer and no error, because the caller has
    /// what it asked for: a session that is closed already says why, one whose browser server has ended
    /// says so, and one that no BrowserAI holds says that it is not open.
    /// </summary>
    [Test]
    public async Task BrowserAiCloseWithNothingToCloseSaysSoAndChangesNothing()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // Closed already: the second close quotes the first.
        var closedTwice = Path.Combine(sessions.Root, "closed-twice");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = closedTwice,
            ["purpose"] = "the session closed twice",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await NavigateAsync(rig, closedTwice, "the call that starts the browser");

        _ = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = closedTwice,
            ["why"] = "the first close",
        });

        var again = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = closedTwice,
            ["why"] = "the second close",
        });

        await Assert.That((bool?)again["isError"]).IsNotEqualTo(true).Because(TextOf(again));
        await Assert.That(TextOf(again)).StartsWith("Nothing was done: this session was already closed.");
        await Assert.That(TextOf(again)).Contains($"by a {SessionToolSurface.Close} call from this conversation, which gave the reason \"the first close\"");
        await Assert.That(TextOf(again)).EndsWith($"{SessionToolSurface.Resume} opens it again.");
        await Assert.That(sessions.SessionChildren[0].ToolCallsReceived.Count(tool => tool == LiveSession.BrowserCloseTool)).IsEqualTo(1);

        // A browser server that ended on its own.
        var ended = Path.Combine(sessions.Root, "server-ended");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = ended,
            ["purpose"] = "the session whose browser server dies",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var gone = rig.Host.Sessions.Find(ended)!;

        await sessions.SessionChildren[^1].DisposeAsync();

        // The state itself and not the transport's line in the log, which is written a moment before it.
        await WaitUntilAsync(() => gone.Child.ChildHasGone, "the end of the browser server was never noticed");

        var nothingLeft = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = ended,
            ["why"] = "closing a session whose browser server has gone",
        });

        await Assert.That((bool?)nothingLeft["isError"]).IsNotEqualTo(true).Because(TextOf(nothingLeft));
        await Assert.That(TextOf(nothingLeft)).IsEqualTo(SessionAnswers.ServerHadAlreadyEnded);

        // Closed as well, so neither session stops a reinstall of the browsers.
        await Assert.That(await sessions.BrowsersAreFreeAsync()).IsTrue();

        // A session no BrowserAI holds: its record says it exists, and nothing is open.
        var nobody = Path.Combine(sessions.Root, "held-by-nobody");

        _ = Directory.CreateDirectory(nobody);

        await (await SessionLock.TryAcquireAsync(
            SessionPath.For(nobody),
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a session nobody holds" },
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)).Acquired!.DisposeAsync();

        var notOpen = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = nobody,
            ["why"] = "closing a session nobody has open",
        });

        await Assert.That((bool?)notOpen["isError"]).IsNotEqualTo(true).Because(TextOf(notOpen));
        await Assert.That(TextOf(notOpen)).IsEqualTo(SessionAnswers.NotOpenSoNothingToClose(SessionPath.For(nobody).FullPath, lastClose: null));

        // Nothing was started for any of the three.
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
    }

    /// <summary>
    /// A close that never answers still leaves a session that refuses the next call with the way back,
    /// and the resume ends the stuck child and starts one that answers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This happens for real: with a debugger pause armed, <c>browser_close</c> of
    /// <c>@playwright/mcp</c> 0.0.83 never answers, and every page tool fails after it. So the session is
    /// marked closed before the close is sent.
    /// </para>
    /// <para>
    /// Nothing may cut a clean close short, so the resume waits for it up to
    /// <see cref="SessionTimes.BrowserCloseCap"/>. Both calls say after
    /// <see cref="RelayConstants.AnswerWithin"/> that they are still running, and their results are
    /// fetched with <c>browserai_wait_for_result</c>.
    /// </para>
    /// <para>
    /// Only the first child holds its close, and the hold is always let go at the end. The rig's
    /// teardown waits for open closes on this test's own clock, which nothing moves any more by then, so
    /// a close that is still held would keep it waiting for ever.
    /// </para>
    /// </remarks>
    [Test]
    public Task ACloseThatNeverAnswersLeavesASessionTheResumeRecovers() => ACloseThatNeverAnswersAsync(capture: false);

    /// <summary>
    /// The same for a run that captures the network: the browser writes that file as it closes, so the
    /// close's answer and the log say that it is lost.
    /// </summary>
    [Test]
    public Task ACloseThatNeverAnswersSaysThatTheRunsCaptureIsLost() => ACloseThatNeverAnswersAsync(capture: true);

    /// <summary>The body of the two tests about a close that never answers.</summary>
    private static async Task ACloseThatNeverAnswersAsync(bool capture)
    {
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new ManualClock();
        var children = 0;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };

                if (Interlocked.Increment(ref children) is 1)
                {
                    child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = never.Task };
                }
            },
            opensDefaultSession: false,
            clock: clock);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        try
        {
            await TheResumeRecoversAWedgedSessionAsync(sessions, rig, clock, capture);
        }
        finally
        {
            _ = never.TrySetResult();
        }
    }

    /// <summary>What those two tests do while the first child's close is held.</summary>
    private static async Task TheResumeRecoversAWedgedSessionAsync(RigSessionEnvironment sessions, McpTestHarness rig, ManualClock clock, bool capture)
    {
        var directory = Path.Combine(sessions.Root, "wedged-close");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose close never answers",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = capture,
            ["idleMinutes"] = 10,
        });

        _ = await NavigateAsync(rig, directory, "the call that starts the browser");

        var parked = await rig.Client.BeginAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Close,
            ["arguments"] = new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite sending a close that will never answer",
            },
        });

        var first = sessions.SessionChildren[0];

        await WaitUntilAsync(
            () => first.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool),
            "the close never reached the child, so nothing was wedged");

        var refused = await NavigateAsync(rig, directory, "the call that meets the wedge");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains(SessionToolSurface.Resume);
        await Assert.That(first.ToolCallsReceived.Count(tool => tool == "browser_navigate")).IsEqualTo(1);

        var resumeId = await rig.Client.BeginAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Resume,
            ["arguments"] = new JsonObject
            {
                ["directory"] = directory,
                ["why"] = "the suite getting a wedged session back",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = capture,
                ["idleMinutes"] = 10,
            },
        });

        var resuming = rig.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        await WaitUntilAsync(
            () => resuming.IsCompleted || rig.Logs.Logged("opens the session again once it has"),
            "the resume neither answered nor said it was waiting for the close");

        await Assert.That(resuming.IsCompleted).IsFalse()
            .Because("the resume ended the close before the cap had moved at all");

        // Nothing is answered one tick short of the bound every call has.
        clock.AdvanceTicks(RelayConstants.AnswerWithin.Ticks - ManualClock.OneTick);

        await Assert.That(resuming.IsCompleted).IsFalse();
        await Assert.That(AnswerTo(rig, parked)).IsNull()
            .Because("browserai_close answered while the browser was still closing, before a call has to be answered");

        // At the bound both say that they are still running, and nothing else has changed.
        clock.AdvanceTicks(ManualClock.OneTick);

        var resumeValue = StillRunningValueOf((await resuming).Result!, SessionToolSurface.Resume);

        // Read off every frame the client has had: the resume's own round trip may already have read
        // this answer, because a round trip skips answers to anything else.
        await rig.Client.ReadUntilAsync(() => AnswerTo(rig, parked) is not null);

        var closeValue = StillRunningValueOf(AnswerTo(rig, parked)!["result"]!.AsObject(), SessionToolSurface.Close);

        // The clock had not moved between the close and the resume, so the cap is this much away.
        // One tick short of it, the child still has its time.
        clock.AdvanceTicks((SessionTimes.BrowserCloseCap - RelayConstants.AnswerWithin).Ticks - ManualClock.OneTick);

        await Assert.That(first.HasStopped).IsFalse();
        await Assert.That(rig.Logs.Logged("did not answer the agent's close within")).IsFalse();

        // The cap runs out, and the resume goes ahead.
        clock.AdvanceTicks(ManualClock.OneTick);

        var resumed = await CallAsync(rig, SessionToolSurface.WaitForResult, new JsonObject { [SessionToolSurface.CallParameter] = resumeValue });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(TextOf(resumed)).Contains(directory);
        await WaitUntilAsync(() => first.HasStopped, "the resume did not end the child whose close never answered");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
        await Assert.That(rig.Logs.Logged("did not answer the agent's close within")).IsTrue();

        // The close has its result too, from BrowserAI itself: the browser did not finish closing.
        var closed = await CallAsync(rig, SessionToolSurface.WaitForResult, new JsonObject { [SessionToolSurface.CallParameter] = closeValue });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(closed)).IsEqualTo(SessionAnswers.ClosedWhenTheCapRanOut + (capture ? $" {SessionAnswers.TheCaptureIsLost}" : string.Empty));
        await Assert.That(rig.Logs.Logged(SessionAnswers.TheCaptureIsLost)).IsEqualTo(capture);

        var after = await NavigateAsync(rig, directory, "the call the new child answers");

        await Assert.That((bool?)after["isError"]).IsNotEqualTo(true);
        await Assert.That(sessions.SessionChildren[1].ToolCallsReceived).Contains("browser_navigate");
    }

    /// <summary>
    /// A resume of a session whose browser is up that asks for other settings is held back once and
    /// changes nothing, and one that asks for what the session runs with is answered that the session
    /// is already live.
    /// </summary>
    /// <remarks>
    /// The switch itself, when the same call is sent again, is <c>SettingsHoldBackTests</c>' to prove.
    /// The texts are also compared with literals: against the method that writes them alone, a wrong
    /// sentence would pass.
    /// </remarks>
    [Test]
    public async Task AResumeWithTheBrowserUpThatAsksForOtherSettingsIsHeldBackAndChangesNothing()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "browser-up");
        var location = SessionPath.For(directory);

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose browser is up when it is resumed",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await NavigateAsync(rig, directory, "the call that starts the browser");

        var held = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite asking for a window on a browser that is up",
            ["purpose"] = "a purpose a held-back resume must not record",
            ["headed"] = true,
            ["transcript"] = true,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
            ["viewport"] = "1280x720",
        });

        var lastRun = new SessionRunSettings(false, false, false, RunOptions.Default, IdleSetting.Of(10));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).IsEqualTo(SessionErrors.SettingsHeldBack(
            [
                new SettingDifference("headed", "false", "true", LeftOut: false),
                new SettingDifference("transcript", "false", "true", LeftOut: false),
                new SettingDifference("viewport", $"'{BrowserConfiguration.DefaultViewport}'", "'1280x720'", LeftOut: false),
            ],
            lastRun,
            lastRun with { Headed = true, Transcript = true, Run = RunOptions.Default with { Viewport = new ViewportSize(1280, 720) } },
            ResumeFinds.LiveWithItsBrowserUp));

        // What the text has to say, each part on its own: that the call did not go through and
        // nothing in it is wrong, every setting that differs with both values, what the same call does
        // when it comes again, and the last run's settings.
        var text = TextOf(held);

        await Assert.That(text).StartsWith("Held back once, and the call is valid:");
        await Assert.That(text).Contains("- headed: the last run had false, this call asks for true\n");
        await Assert.That(text).Contains("- transcript: the last run had false, this call asks for true\n");
        await Assert.That(text).Contains($"- viewport: the last run had '{BrowserConfiguration.DefaultViewport}', this call asks for '1280x720'\n");
        await Assert.That(text).Contains("The call closes the session's browser and opens it again with these settings, and a clean close keeps its logins, cookies, storage, tabs and history.\n");
        await Assert.That(text).EndsWith("If you meant it, send exactly the same call again and it will go through.");
        await Assert.That(text).Contains("To keep the last run's settings, send them instead: headed: false, transcript: false, captureNetwork: false, idleMinutes: 10.");

        // Nothing changed: no new child, and the purpose the held call carried is not in the record.
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);
        await Assert.That((await SessionLock.ReadRecordAsync(location))!.Purpose).IsEqualTo("the session whose browser is up when it is resumed");

        // Resumed with what it runs with, the same session is answered and left alone. A setting that
        // names what is already in use is no difference, and neither is an optional one left out at its
        // default.
        JsonObject[] cases =
        [
            [],
            new() { ["viewport"] = BrowserConfiguration.DefaultViewport.ToString() },
        ];

        foreach (var asked in cases)
        {
            asked["directory"] = directory;
            asked["why"] = "the suite asking for what the browser already has";
            asked["headed"] = false;
            asked["transcript"] = false;
            asked["captureNetwork"] = false;
            asked["idleMinutes"] = 10;

            var same = await CallAsync(rig, SessionToolSurface.Resume, asked);

            await Assert.That((bool?)same["isError"]).IsNotEqualTo(true);
            await Assert.That(TextOf(same)).StartsWith(SessionAnswers.AlreadyLive(browserUp: true, purposeChanged: false));
            await Assert.That(TextOf(same)).StartsWith("The session is already live");
            await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);
        }
    }

    /// <summary>
    /// A resume that leaves out an optional setting its last run set is held back once and starts
    /// nothing, because a setting that is left out means its default. The same resume with the setting
    /// changes nothing and is answered.
    /// </summary>
    [Test]
    public async Task AResumeThatLeavesOutASettingItsLastRunSetIsHeldBackAndStartsNothing()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "left-out-before-the-browser");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session resumed before its browser started",
            ["headed"] = false,
            ["transcript"] = true,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
            ["viewport"] = "1280x720",
        });

        var stated = new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming with the four it states and nothing else",
            ["headed"] = false,
            ["transcript"] = true,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        };

        var held = await CallAsync(rig, SessionToolSurface.Resume, stated);

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).Contains($"- viewport: the last run had '1280x720', this call asks for '{BrowserConfiguration.DefaultViewport}' (the default, because the call left it out)\n");
        await Assert.That(TextOf(held)).Contains("The session's browser has not started yet, so it starts with these settings: at the call that goes through in a Firefox session or one that acts as a phone or a tablet, and at the first browser call after it in any other.");

        // Nothing was started, and the one child keeps the config it was launched with.
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);

        var config = await ConfigOfAsync(sessions.Launches[^1]);

        await Assert.That((int?)config["browser"]?["contextOptions"]?["viewport"]?["width"]).IsEqualTo(1280);
        await Assert.That((bool?)config["saveSession"]).IsTrue();

        // With the setting stated there is nothing to change.
        var withTheViewport = (JsonObject)stated.DeepClone();

        withTheViewport["viewport"] = "1280x720";

        var same = await CallAsync(rig, SessionToolSurface.Resume, withTheViewport);

        await Assert.That((bool?)same["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(same)).StartsWith(SessionAnswers.AlreadyLive(browserUp: false, purposeChanged: false));
        await Assert.That(TextOf(same)).Contains("viewport: 1280x720");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A resume of a session with no browser up that asks for other settings is held back once too, and
    /// sent again it applies them by starting a new child.
    /// </summary>
    [Test]
    public async Task AResumeWithNoBrowserUpAppliesItsSettingsByStartingANewChildWhenSentAgain()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "no-browser-up");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session resumed before its browser ever started",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var unchanged = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming with what the session already has",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That(TextOf(unchanged)).StartsWith("The session is already live");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);

        // A window and a smaller viewport for a session created headless.
        var asked = new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite asking for a window and a smaller viewport",
            ["headed"] = true,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
            ["viewport"] = "1280x720",
        };

        var held = await CallAsync(rig, SessionToolSurface.Resume, (JsonObject)asked.DeepClone());

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);

        var applied = await CallAsync(rig, SessionToolSurface.Resume, asked);

        await Assert.That((bool?)applied["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(applied)).Contains(SessionAnswers.AppliedWithNoBrowserUp);
        await Assert.That(TextOf(applied)).Contains("viewport: 1280x720");
        await Assert.That(TextOf(applied)).Contains("headed: true");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
        await WaitUntilAsync(() => sessions.SessionChildren[0].HasStopped, "the resume that applied its settings did not end the old child");

        // The first opening has its close, or it would read as one that a crash ended.
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.ClosedHistory.Select(static close => (close.Value.Cause, close.Value.Why)))
            .IsEquivalentTo([(SessionCloseCause.SettingsChanged, (string?)"the suite asking for a window and a smaller viewport")]);

        // The new child's config has the window and the new viewport.
        var config = await ConfigOfAsync(sessions.Launches[^1]);

        await Assert.That((bool?)config["browser"]?["launchOptions"]?["headless"]).IsFalse();
        await Assert.That((int?)config["browser"]?["contextOptions"]?["viewport"]?["width"]).IsEqualTo(1280);
        await Assert.That((int?)config["browser"]?["contextOptions"]?["viewport"]?["height"]).IsEqualTo(720);
    }

    /// <summary>
    /// A network capture gets a file of its own at the resume after a close. Playwright truncates the
    /// file each time a browser context starts, so one name would lose the capture from before the
    /// close.
    /// </summary>
    [Test]
    public async Task ACaptureAcrossACloseIsGivenAnArchiveOfItsOwnAtTheResume()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "capture-across-a-close");

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session capturing across a close",
            ["captureNetwork"] = true,
            ["headed"] = false,
            ["transcript"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await NavigateAsync(rig, directory, "the call that starts the browser");

        _ = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing a browser that is capturing",
        });

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite capturing again after the close",
            ["captureNetwork"] = true,
            ["headed"] = false,
            ["transcript"] = false,
            ["idleMinutes"] = 10,
        });

        // Read off each answer, which names the file its launch writes: the config file has one name
        // per session, and the second launch rewrote it.
        var before = ArchiveNamedIn(TextOf(opened));
        var after = ArchiveNamedIn(TextOf(resumed));

        await Assert.That(sessions.Launches.Count).IsEqualTo(2);
        await Assert.That(before).IsNotNull();
        await Assert.That(after).IsNotNull();
        await Assert.That(after).IsNotEqualTo(before);
    }

    /// <summary>
    /// The capture file an init or resume answer names, or <see langword="null"/> when it names none.
    /// </summary>
    private static string? ArchiveNamedIn(string answer)
    {
        const string Lead = "NETWORK CAPTURE IS ON for this run: '";

        var at = answer.IndexOf(Lead, StringComparison.Ordinal);

        if (at < 0)
        {
            return null;
        }

        var start = at + Lead.Length;
        var end = answer.IndexOf('\'', start, StringComparison.Ordinal);

        return end < 0 ? null : answer[start..end];
    }

    /// <summary>
    /// A shutdown asks every open browser to close itself, all at once, and one that never answers
    /// holds it no longer than <see cref="SessionTimes.BrowserCloseCap"/>.
    /// </summary>
    /// <remarks>
    /// One after another, each stuck browser would cost the whole cap. "At once" is shown by both
    /// closes being open at the same moment, not by a time.
    /// </remarks>
    [Test]
    public async Task AShutdownAsksEveryOpenBrowserToCloseAtOnceAndOneThatNeverAnswersCannotHoldIt()
    {
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new ManualClock();
        var opened = 0;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult };

                // The first session's close never answers. The second's answers when this test says so.
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour
                {
                    HoldUntil = Interlocked.Increment(ref opened) is 1 ? never.Task : release.Task,
                };
            },
            opensDefaultSession: false,
            clock: clock);

        var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        try
        {
            var wedged = Path.Combine(sessions.Root, "shutdown-wedged");
            var healthy = Path.Combine(sessions.Root, "shutdown-healthy");

            foreach (var directory in new[] { wedged, healthy })
            {
                _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
                {
                    ["directory"] = directory,
                    ["purpose"] = "a session open when the server shuts down",
                    ["headed"] = false,
                    ["transcript"] = false,
                    ["captureNetwork"] = false,
                    ["idleMinutes"] = 10,
                });

                _ = await NavigateAsync(rig, directory, "the call that starts the browser");
            }

            var children = sessions.SessionChildren;

            await Assert.That(children.Count).IsEqualTo(2);

            // The shutdown, started and not awaited.
            var shuttingDown = rig.Host.DisposeAsync().AsTask();

            await WaitUntilAsync(
                () => children.All(child => child.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool)),
                "a shutdown never asked every open browser to close");

            // Both closes are open at once: neither child has been ended.
            await Assert.That(children.Any(child => child.HasStopped)).IsFalse();

            // Both caps were armed together as the shutdown began, and the clock has not moved since.
            var left = clock.UntilTheNewestTimerFires();

            await Assert.That(left).IsEqualTo(SessionTimes.BrowserCloseCap);

            release.SetResult();

            await WaitUntilAsync(() => children.Count(child => child.HasStopped) is 1, "the shutdown did not end the child whose close was answered");

            // One tick short of the cap, the stuck close is still waited for.
            clock.AdvanceTicks(left!.Value.Ticks - ManualClock.OneTick);

            await Assert.That(shuttingDown.IsCompleted).IsFalse();
            await Assert.That(children.Count(child => child.HasStopped)).IsEqualTo(1);

            // And at it, the shutdown ends the stuck child too.
            clock.AdvanceTicks(ManualClock.OneTick);

            await shuttingDown.WaitAsync(TestDefaults.InProcessHang);

            await WaitUntilAsync(() => children.All(child => child.HasStopped), "a shutdown left a session's child running");
        }
        finally
        {
            await rig.DisposeAsync();
        }
    }

    /// <summary>
    /// A session's child is given a visible temporary folder inside its own session folder, and never
    /// the user's.
    /// </summary>
    /// <remarks>
    /// A browser that is killed leaves a <c>playwright-artifacts-*</c> folder there, and it can hold a
    /// picture from a page. In the user's <c>%TEMP%</c> nothing would ever remove it, and in the
    /// session's folder <c>browserai_destroy</c> does.
    /// </remarks>
    [Test]
    public async Task ASessionChildsTemporaryFolderIsAVisibleFolderOfItsSession()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var launch = sessions.Launches[^1];

        // The child is started in the session's output folder, so the session is the folder above it.
        var session = Path.GetDirectoryName(launch.WorkingDirectory)!;
        var expected = Path.Combine(session, SessionLayout.TemporaryFolderName);

        await Assert.That(string.Equals(session, rig.Session, StringComparison.OrdinalIgnoreCase)).IsTrue().Because($"{session} against {rig.Session}");
        await Assert.That(launch.Environment["TEMP"]).IsEqualTo(expected);
        await Assert.That(launch.Environment["TMP"]).IsEqualTo(expected);
        await Assert.That(Directory.Exists(expected)).IsTrue();

        // Visible: no hidden or system attribute on it.
        await Assert.That(new DirectoryInfo(expected).Attributes & (FileAttributes.Hidden | FileAttributes.System)).IsEqualTo((FileAttributes)0);

        // It is not the user's own TEMP, or the equality above would hold by inheritance, and the run's
        // instance directory has no such folder.
        await Assert.That(Environment.GetEnvironmentVariable("TEMP")).IsNotEqualTo(expected);
        await Assert.That(Directory.Exists(Path.Combine(sessions.Environment.InstanceDirectory, SessionLayout.TemporaryFolderName))).IsFalse();
    }

    /// <summary>
    /// A real child that has opened no browser reads as having none, and one with a page open reads as
    /// having one.
    /// </summary>
    /// <remarks>
    /// Windows puts a console host in the child's job beside node, so a job with two processes does not
    /// mean that a browser is up. The answer shows in the close: with nothing up none is sent.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task ARealChildWithNoBrowserReadsAsNoneAndOneWithAPageReadsAsOne()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "real-child");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose child is asked whether a browser is up",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // No browser call yet, so no close is sent to the child.
        var nothing = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing a browser that never started",
        });

        await Assert.That(TextOf(nothing)).IsEqualTo(SessionAnswers.ClosedWithNoBrowserUp);

        var reopened = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite reopening the session it closed with nothing up",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)reopened["isError"]).IsNotEqualTo(true).Because(TextOf(reopened));

        var opened = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite opening a page so that a browser is up",
            ["url"] = SliceRun.TargetUrl,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        // A page is up: BrowserAI's own close goes to the browser, and it closes the session.
        var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing the browser it opened",
        });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
        await Assert.That(TextOf(closed)).IsEqualTo(SessionAnswers.ClosedByTheAgent);

        var refused = await NavigateAsync(rig, directory, "the suite calling after its own close");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains(SessionToolSurface.Resume);
    }

    /// <summary>
    /// With a real browser, a resume after the caller's own close reopens the tabs that were open.
    /// </summary>
    /// <remarks>
    /// The restore is the browser's own, so only a real browser can show it. There are two tabs on two
    /// pages, because one restored or blank tab would look right with a single page.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task AResumeReopensTheTabsThatWereOpenWhenTheBrowserWasClosed(string browser)
    {
        if (BrowserConfiguration.IsFirefox(browser))
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        using var site = LoopbackSite.Start();

        // Firefox's tabs are waited for by the resume itself, for a time that a Firefox on a busy PC can pass.
        var clock = BrowserConfiguration.IsFirefox(browser) ? new ManualClock() : null;

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, clock: clock, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, $"restore-{browser}");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose tabs a resume brings back",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)(await NavigateToAsync(rig, directory, site.Url("first")))["isError"]).IsNotEqualTo(true);

        var opened = await CallAsync(rig, "browser_tabs", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite opening a second page in a second tab",
            ["action"] = "new",
            ["url"] = site.Url("second"),
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true);

        var before = TextOf(await TabsAsync(rig, directory));

        // Both pages are open before anything is closed.
        await Assert.That(before).Contains(site.Url("first"));
        await Assert.That(before).Contains(site.Url("second"));

        // The browser's own artifacts folder is in the temporary folder of the session.
        var temporary = Path.Combine(directory, SessionLayout.TemporaryFolderName);

        await Assert.That(Directory.EnumerateDirectories(temporary, "playwright-artifacts-*").Any()).IsTrue();

        var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing the browser so a resume can reopen it",
        });

        // A close that ran out of its time ended the browser hard, and then its tabs can be lost.
        await Assert.That(TextOf(closed)).IsEqualTo(SessionAnswers.ClosedByTheAgent);

        var resumed = await ResumeWithTabsAsync(sessions, rig, clock, directory, "the suite resuming so the browser restores its tabs", [site.Url("first"), site.Url("second")]);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true);

        // The first browser call starts the browser, and the restored tabs come as they load, so it is
        // asked again until both are there.
        var after = string.Empty;
        var waited = Stopwatch.StartNew();

        while (!(after.Contains(site.Url("first"), StringComparison.Ordinal) && after.Contains(site.Url("second"), StringComparison.Ordinal)))
        {
            if (waited.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"the resumed browser never listed both tabs it had; the last listing was:{Environment.NewLine}{after}");
            }

            after = TextOf(await TabsAsync(rig, directory));
        }

        await Assert.That(after).Contains(site.Url("first"));
        await Assert.That(after).Contains(site.Url("second"));

        // And nothing beside them, also after a second close and resume. A Firefox launch keeps
        // Playwright's blank page and the resume closes it once a reopened tab is up. A blank page that
        // stayed would be one more tab after every close.
        await Assert.That(UpstreamTab.ParseList(after).Count).IsEqualTo(2).Because(after);
        await Assert.That(after).DoesNotContain(BrowserConfiguration.DefaultPageArgument);

        var closedAgain = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing the browser a second time",
        });

        await Assert.That(TextOf(closedAgain)).IsEqualTo(SessionAnswers.ClosedByTheAgent);

        var resumedAgain = await ResumeWithTabsAsync(sessions, rig, clock, directory, "the suite resuming a second time to see the tabs do not grow", [site.Url("first"), site.Url("second")]);

        await Assert.That((bool?)resumedAgain["isError"]).IsNotEqualTo(true).Because(TextOf(resumedAgain));

        var again = string.Empty;
        waited.Restart();

        while (!(again.Contains(site.Url("first"), StringComparison.Ordinal) && again.Contains(site.Url("second"), StringComparison.Ordinal)))
        {
            if (waited.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"the browser resumed a second time never listed both tabs it had; the last listing was:{Environment.NewLine}{again}");
            }

            again = TextOf(await TabsAsync(rig, directory));
        }

        await Assert.That(UpstreamTab.ParseList(again).Count).IsEqualTo(2).Because(again);
        await Assert.That(again).DoesNotContain(BrowserConfiguration.DefaultPageArgument);
    }

    /// <summary>
    /// After a real Chromium was killed and not closed, a resume reopens the tabs it had on disk.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A kill leaves the profile marked as crashed, and then Chromium 1247 restores nothing with
    /// <c>--restore-last-session</c> alone. It does with <c>--hide-crash-restore-bubble</c> added.
    /// Firefox restores after a kill with no switch, so it is not tested here.
    /// </para>
    /// <para>
    /// The kill takes every process of the session's job, the browser before <c>node</c>, so nothing
    /// closes the browser cleanly.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AResumeAfterTheBrowserWasKilledReopensTheTabsItHadOnDisk()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var site = LoopbackSite.Start();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "restore-after-a-kill");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose browser is killed and then resumed",
            ["browser"] = ProvisionedBrowsers.Chromium,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)(await NavigateToAsync(rig, directory, site.Url("first")))["isError"]).IsNotEqualTo(true);

        var opened = await CallAsync(rig, "browser_tabs", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite opening a second page in a second tab",
            ["action"] = "new",
            ["url"] = site.Url("second"),
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true);

        // Chromium holds its session file for exclusive reading while it runs, so only the file's write
        // time can be read. A save writes everything changed before it, and a slow disk can write one after
        // this moment that was made before it. So two writes are waited for, and the second one holds both
        // pages. The third tab and its next page are there to cause them: Chromium saves 2.5 s after a
        // change, and the save for the second tab may already have happened.
        var sessionFiles = Path.Combine(directory, SessionLayout.ProfileFolderName, "Default", "Sessions");
        var bothOpen = DateTime.UtcNow;

        var third = await CallAsync(rig, "browser_tabs", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite opening a third tab, a change Chromium saves 2.5 s later",
            ["action"] = "new",
            ["url"] = site.Url("third"),
        });

        await Assert.That((bool?)third["isError"]).IsNotEqualTo(true);

        await WaitUntilAsync(
            () => SessionFolderWrittenSince(sessionFiles, bothOpen),
            "the browser never wrote its session folder after both pages were open, so a kill now would test nothing");

        var firstWrite = DateTime.UtcNow;
        var moved = await NavigateToAsync(rig, directory, site.Url("fourth"));

        await Assert.That((bool?)moved["isError"]).IsNotEqualTo(true).Because(TextOf(moved));
        await WaitUntilAsync(
            () => SessionFolderWrittenSince(sessionFiles, firstWrite),
            "the browser wrote its session folder only once after both pages were open, and that save can be from before");

        // And the profile's Preferences file, which Chromium writes 10 s after a change. A relaunch
        // that finds none takes the profile for a new one, and restores nothing whatever the switch
        // says.
        var preferences = Path.Combine(directory, SessionLayout.ProfileFolderName, "Default", "Preferences");

        await WaitUntilAsync(
            () => File.Exists(preferences),
            "the browser never wrote its Preferences file, so the relaunch would take the profile for a new one and restore nothing whatever the switch says");

        var child = sessions.RealSessionChildren.Single();
        var node = child.ProcessId!.Value;

        var members = child.JobProcessIds()
            .Select(pid => (Pid: pid, Created: TryCreationTimeOf(pid)))
            .Where(member => member.Created is not null)
            .Select(member => (member.Pid, Created: member.Created!.Value))
            .OrderBy(member => member.Pid == node ? 1 : 0)
            .ToList();

        await Assert.That(members.Count(member => member.Pid != node)).IsGreaterThan(0)
            .Because("a browser has to be up in the job for a kill to take it");

        foreach (var (pid, created) in members)
        {
            try
            {
                ProcessIdentity.Terminate(pid, created);
            }
            catch (Exception failure) when (failure is Win32Exception or InvalidOperationException)
            {
                // Gone already: a browser's child processes end with the browser.
            }
        }

        await WaitUntilAsync(
            () => members.All(member => !ProcessIdentity.IsAlive(member.Pid, member.Created)) && child.ChildHasGone,
            "a process the suite terminated in the session's job was still running");

        // Asked again for as long as a file can be held: one that cannot be read is passed over.
        await Assert.That(await WaitForAsync(async () => await SessionFilesNameAsync(sessionFiles, site.Url("first")) && await SessionFilesNameAsync(sessionFiles, site.Url("second")))).IsTrue()
            .Because("the killed browser's session file names both pages, or the resume has nothing on disk to restore and the arm tests nothing");

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming a session whose browser was killed",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));

        // The first browser call starts the browser. A relaunch that does not restore opens the new
        // tab page and nothing else, so that page with neither of ours is the failure.
        var after = string.Empty;
        var waited = Stopwatch.StartNew();

        while (!(after.Contains(site.Url("first"), StringComparison.Ordinal) && after.Contains(site.Url("second"), StringComparison.Ordinal)))
        {
            if (after.Contains(NewTabPage, StringComparison.Ordinal)
                && !after.Contains(site.Url("first"), StringComparison.Ordinal)
                && !after.Contains(site.Url("second"), StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"the relaunched browser opened its new tab page and restored nothing; the listing was:{Environment.NewLine}{after}");
            }

            if (waited.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"the resumed browser never listed both tabs it had; the last listing was:{Environment.NewLine}{after}");
            }

            after = TextOf(await TabsAsync(rig, directory));
        }

        await Assert.That(after).Contains(site.Url("first"));
        await Assert.That(after).Contains(site.Url("second"));
    }

    /// <summary>
    /// Whether any file in a Chromium profile's session folder was written at or after a moment. Each
    /// time is read by the file's path, which works while the browser holds the file open.
    /// </summary>
    private static bool SessionFolderWrittenSince(string folder, DateTime since) =>
        Directory.Exists(folder)
        && Directory.EnumerateFiles(folder).Any(file => new FileInfo(file).LastWriteTimeUtc >= since);

    /// <summary>
    /// Whether any file in a Chromium profile's session folder holds an address, as UTF-8 or as UTF-16.
    /// Only for a browser that has gone: a running one lets nobody read the file, and that reads as no.
    /// </summary>
    private static async Task<bool> SessionFilesNameAsync(string folder, string url)
    {
        if (!Directory.Exists(folder))
        {
            return false;
        }

        var narrow = Encoding.UTF8.GetBytes(url);
        var wide = Encoding.Unicode.GetBytes(url);

        foreach (var file in Directory.EnumerateFiles(folder))
        {
            byte[] bytes;

            try
            {
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
                using var copy = new MemoryStream();

                await stream.CopyToAsync(copy);
                bytes = copy.ToArray();
            }
            catch (IOException)
            {
                continue;
            }

            if (bytes.AsSpan().IndexOf(narrow) >= 0 || bytes.AsSpan().IndexOf(wide) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A resume starts the browser of a Firefox session itself, and so it does for a Chromium that acts as a phone or a
    /// tablet. Whoever closes a session is told of both, because those pages load at the resume.
    /// </summary>
    [Test]
    public async Task EveryTextAboutAClosedSessionsTabsNamesTheOnesThatOpenAtTheResume()
    {
        const string Rest = " in a Firefox session or one that acts as a phone or a tablet, at the first browser call after it in any other.";

        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        var listed = await rig.Client.RoundTripAsync("tools/list");
        var close = (string)listed["tools"]!.AsArray().Single(tool => (string?)tool!["name"] is SessionToolSurface.Close)!["description"]!;

        await Assert.That(DeviceTabs.Concern(ProvisionedBrowsers.Chromium, RunOptions.Default with { Device = "Pixel 7" })).IsTrue();
        await Assert.That(DeviceTabs.Concern(ProvisionedBrowsers.Chromium, RunOptions.Default)).IsFalse();

        await Assert.That(close).Contains($"The tabs reopen when the browser starts again: at that browserai_resume{Rest}");
        await Assert.That(SessionAnswers.ClosedByTheAgent).Contains($"The tabs reopen when the browser starts again: at that resume{Rest}");
        await Assert.That(SessionErrors.SessionWasClosed("browser_snapshot", @"C:\a", new SessionClosure(SessionCloseCause.Idle, DateTimeOffset.Now, null)))
            .Contains($"The tabs reopen when the browser starts again: at the resume{Rest}");
    }

    /// <summary>A process's creation time, or <see langword="null"/> once it has gone.</summary>
    private static long? TryCreationTimeOf(int processId)
    {
        try
        {
            return ProcessIdentity.CreationTimeOf(processId);
        }
        catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The answer to one request among every frame the client has read, or <see langword="null"/>.
    /// </summary>
    private static JsonObject? AnswerTo(McpTestHarness rig, int id) =>
        rig.Client.FramesReceived
            .Where(frame => frame.Length is not 0)
            .Select(frame => JsonNode.Parse(Encoding.UTF8.GetString(frame)) as JsonObject)
            .FirstOrDefault(envelope => envelope?["id"] is { } received && (int?)received == id);

    /// <summary>The generated config a launch was given, read back off disk.</summary>
    private static async Task<JsonObject> ConfigOfAsync(BrowserAI.Protocol.ChildProcessOptions launch)
    {
        var file = launch.Arguments[launch.Arguments.ToList().IndexOf("--config") + 1];

        return JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
    }

    private static Task<JsonObject> NavigateToAsync(McpTestHarness rig, string directory, string url) =>
        CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite opening a page the restore has to bring back",
            ["url"] = url,
        });

    /// <summary>
    /// Resumes a session whose browser has these tabs to reopen. The clock of the session, where the test has one, stands
    /// until the browser lists them and nothing else.
    /// </summary>
    private static async Task<JsonObject> ResumeWithTabsAsync(RigSessionEnvironment sessions, McpTestHarness rig, ManualClock? clock, string directory, string why, IReadOnlyList<string> tabs)
    {
        var resuming = CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = why,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        if (clock is null)
        {
            return await resuming;
        }

        var theBrowserIsUp = false;

        try
        {
            await WaitUntilAsync(
                async () =>
                {
                    if (resuming.IsCompleted)
                    {
                        return true;
                    }

                    // The resume pauses between two looks only after the browser's first answer. A list before that would
                    // start the browser.
                    theBrowserIsUp |= clock.UntilTheNewestTimerFires() <= SessionTimes.TabRestorePoll;
                    clock.FireEarly(SessionTimes.TabRestorePoll);

                    return theBrowserIsUp && (await ListedByTheChildAsync(sessions.RealSessionChildren[^1])).Order(StringComparer.Ordinal).SequenceEqual(tabs.Order(StringComparer.Ordinal));
                },
                "the resumed browser never listed the tabs it had and nothing else",
                TestDefaults.BrowserHang);

            await clock.AdvanceUntilAsync(resuming, SessionTimes.TabRestorePoll);

            return await resuming;
        }
        catch
        {
            // The end of the session waits on this clock for the resume. A clock that stands still for good would hide this
            // failure behind a hang.
            clock.Advance(SessionTimes.BrowserStartCap);
            throw;
        }
    }

    /// <summary>The addresses of the tabs that a session's child lists, asked beside BrowserAI.</summary>
    private static async Task<IEnumerable<string>> ListedByTheChildAsync(ChildConnection child)
    {
        // A child that answers nothing any more has to end the wait that this is asked in.
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        var answer = await child.AskAsync(
            "tools/call",
            new JsonObject
            {
                ["name"] = "browser_tabs",
                ["arguments"] = new JsonObject { ["action"] = "list" },
            },
            hang.Token);

        return answer.Response?.Result is JsonObject listed ? UpstreamTab.ParseList(TextOf(listed)).Select(static tab => tab.Url) : [];
    }

    private static Task<JsonObject> TabsAsync(McpTestHarness rig, string directory) =>
        CallAsync(rig, "browser_tabs", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite reading which tabs are open",
            ["action"] = "list",
        });

    /// <summary>The value under which the result of a call that is still running is fetched.</summary>
    private static string StillRunningValueOf(JsonObject result, string tool)
    {
        var said = TextOf(result);

        return said.StartsWith('{', StringComparison.Ordinal) && JsonNode.Parse(said) is JsonObject still && (string?)still["status"] is "still_running" && (string?)still["tool"] == tool
            ? (string)still["call"]!
            : throw new InvalidOperationException($"{tool} did not say that it is still running: {said}");
    }
}
