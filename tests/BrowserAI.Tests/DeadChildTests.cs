// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// What BrowserAI does when a session's browser server has died: a call to it is refused where it would
/// otherwise wait forever, and a resume starts a new one. The child here is a double over a pipe;
/// <see cref="DirectStdioClientTransportTests"/> holds the same against a real process.
/// </summary>
internal sealed class DeadChildTests
{
    /// <summary>What the double answers a navigation with, so that a new child can be seen to work.</summary>
    private const string NavigateResult =
        """{"content":[{"type":"text","text":"Page URL: data:text/html,<h1>ok</h1>"}]}""";

    /// <summary>
    /// That this BrowserAI holds the session says nothing about whether the child behind it is alive, so the
    /// resume has to ask that too.
    /// </summary>
    [Test]
    public async Task AResumeRelaunchesAChildThatHasDiedAndSaysSo()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "relaunch");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose browser server is about to die",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // The child dies as a killed node process does: its end of the pipe closes with no answer. It counts as
        // dead only once the transport is disconnected, so a resume before that may answer that nothing changed.
        await sessions.SessionChildren[0].DisposeAsync();
        await WaitUntilTheServerCountsAsGoneAsync(rig, directory);

        var resumed = TextOf(await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite exercising a resume against a session whose child has gone",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        await Assert.That(resumed).Contains(SessionAnswers.ChildWasRelaunched);
        await Assert.That(resumed).DoesNotContain("nothing was changed");

        // The next call reaches the second child, which is what makes the advice in the refusal true.
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);

        var after = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite proving the relaunched child answers",
            ["url"] = "data:text/html,<h1>ok</h1>",
        });

        await Assert.That((bool?)after["isError"]).IsNotEqualTo(true);
        await Assert.That(sessions.SessionChildren[1].ToolCallsReceived).Contains("browser_navigate");
    }

    /// <summary>
    /// A browser server can end between its list of tools and the end of the opening. A session without one serves no
    /// call, so the init or the resume that opened it says that it did not come about.
    /// </summary>
    [Test]
    public async Task AnOpeningWhoseBrowserServerEndsBeforeItIsDoneSaysSo()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);

        var ending = new EndsTheBrowserServer(sessions);

        await using var rig = await SessionHostRig.StartAsync(sessions, environment => environment with
        {
            InstallHealth = ending,
            ConnectChild = async (options, loggers, prefix, relay, cancellationToken) =>
            {
                var server = await environment.ConnectChild(options, loggers, prefix, relay, cancellationToken);

                ending.HasNoticed = () => server.ChildHasGone;
                return server;
            },
        });

        var directory = Path.Combine(sessions.Root, "ends-while-it-opens");
        var client = await rig.ConnectAsync("a client whose browser server ends");

        foreach (var tool in new[] { SessionToolSurface.Init, SessionToolSurface.Resume })
        {
            var refused = await client.CallAsync(tool, OpeningOf(tool, directory));

            await Assert.That(TextOf(refused)).IsEqualTo(
                SessionErrors.BrowserRuntimeDidNotStart(SessionPath.For(directory).FullPath, "The browser server ended before the session was open."));
            await Assert.That((bool?)refused["isError"]).IsTrue();
            await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(0);
            await Assert.That((await RecordedSession.SettledRowAsync(directory, tool)).Outcome).IsEqualTo(SessionStore.Failed);
        }

        // The control: with a browser server that stays, the same resume opens it.
        ending.Ends = false;

        var opened = await client.CallAsync(SessionToolSurface.Resume, OpeningOf(SessionToolSurface.Resume, directory));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(1);
    }

    /// <summary>
    /// A resume writes the session into the list before it answers and reads what it says from the disk, and both can wait
    /// for another program. A browser server that ends in that time leaves nothing that is ready.
    /// </summary>
    [Test]
    public async Task AResumeWhoseChildEndsBeforeItIsAnsweredDoesNotSayThatTheSessionIsReady()
    {
        var made = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holds = false;

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);

        // Held by a signal, because no file that a test holds keeps an opening for as long as a busy PC may need to notice
        // the end of a server.
        await using var rig = await SessionHostRig.StartAsync(sessions, environment => environment with
        {
            BeforeAnOpeningIsAnswered = () =>
            {
                if (!Volatile.Read(ref holds))
                {
                    return Task.CompletedTask;
                }

                _ = made.TrySetResult();
                return goOn.Task;
            },
        });

        var client = await rig.ConnectAsync("a client whose browser server ends before the answer");
        var path = SessionPath.For(Path.Combine(sessions.Root, "ends-before-the-answer"));

        await Assert.That((bool?)(await client.CallAsync(SessionToolSurface.Init, OpeningOf(SessionToolSurface.Init, path.FullPath)))["isError"]).IsNotEqualTo(true);
        _ = await client.CallAsync(SessionToolSurface.Close, new JsonObject { ["session"] = path.FullPath, ["why"] = "the suite closing it, so that a resume starts a new server" });

        Volatile.Write(ref holds, true);

        var resuming = client.CallAsync(SessionToolSurface.Resume, OpeningOf(SessionToolSurface.Resume, path.FullPath));

        try
        {
            await made.Task.WaitAsync(TestDefaults.InProcessHang);

            // Everything that the opening asks before is over, and its server was there all that time.
            var server = rig.Host.Sessions.Find(path.FullPath)!.Child;

            await Assert.That(server.ChildHasGone).IsFalse();
            await sessions.SessionChildren[^1].DisposeAsync();
            await WaitUntilAsync(() => server.ChildHasGone, "the end of the browser server was never noticed");
            await Assert.That(resuming.IsCompleted).IsFalse();
        }
        finally
        {
            Volatile.Write(ref holds, false);
            goOn.SetResult();
        }

        var resumed = await resuming.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((bool?)resumed["isError"]).IsTrue().Because(TextOf(resumed));
        await Assert.That(TextOf(resumed)).StartsWith($"The session at '{path.FullPath}' was opened, and it was closed again before this call was answered, so no browser is open in it. ");
        await Assert.That(TextOf(resumed)).DoesNotContain("Session ready");

        // The control: with a browser server that stays, the same resume opens it.
        var opens = await client.CallAsync(SessionToolSurface.Resume, OpeningOf(SessionToolSurface.Resume, path.FullPath));

        await Assert.That((bool?)opens["isError"]).IsNotEqualTo(true).Because(TextOf(opens));
    }

    /// <summary>
    /// A resume of a session that is open waits with its row for the disk, after it saw that the browser server lives. One
    /// that ends in that time gets the resume that it would have got had it ended before.
    /// </summary>
    [Test]
    public async Task AResumeWhoseChildEndsWhileItsRowIsWrittenStartsANewOne()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "resume-waits");

        _ = await CallAsync(rig, SessionToolSurface.Init, OpeningOf(SessionToolSurface.Init, directory));

        var again = OpeningOf(SessionToolSurface.Resume, directory);

        again["why"] = "the suite holding the row of this resume back";
        again["purpose"] = "what the resume says it is for now";

        Task<JsonObject> resuming;

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(directory).DataFile))
        {
            writer.Execute("BEGIN IMMEDIATE;");

            resuming = CallAsync(rig, SessionToolSurface.Resume, again);

            await WaitUntilLoggedAsync(rig, "the suite holding the row of this resume back");

            await sessions.SessionChildren[0].DisposeAsync();
            await WaitUntilTheServerCountsAsGoneAsync(rig, directory);

            writer.Execute("COMMIT;");
        }

        var resumed = await resuming.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
        await Assert.That(TextOf(resumed)).Contains($"NOTE: {SessionAnswers.ChildWasRelaunched}");

        // The session is as ready as the answer says.
        var used = await CallAsync(rig, "browser_navigate", new JsonObject { ["session"] = directory, ["why"] = "the call after the resume", ["url"] = "data:text/html,<h1>ok</h1>" });

        await Assert.That((bool?)used["isError"]).IsNotEqualTo(true).Because(TextOf(used));

        // What the resume did to the first server's session is no success, and its purpose is written once.
        var rows = (await RecordedSession.LogOfAsync(directory)).Where(static row => row.Tool is SessionToolSurface.Resume).ToList();

        await Assert.That(string.Join(", ", rows.Select(static row => row.Outcome))).IsEqualTo($"{SessionStore.Failed}, {SessionStore.Successful}");
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.PurposeHistory.Count).IsEqualTo(2);
    }

    /// <summary>
    /// A resume of a session that is open writes it into the index again when its entry was lost, and that waits as long for
    /// another program as at the first time. A browser server that ends in that time is replaced as well.
    /// </summary>
    [Test]
    public async Task AResumeWhoseChildEndsWhileTheSessionIsListedAgainStartsANewOne()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var index = sessions.Environment.Paths.IndexDirectory;

        for (var attempt = 1; ; attempt++)
        {
            var path = SessionPath.For(Path.Combine(sessions.Root, $"listed-again-{attempt.ToString(CultureInfo.InvariantCulture)}"));

            _ = await CallAsync(rig, SessionToolSurface.Init, OpeningOf(SessionToolSurface.Init, path.FullPath));

            var children = sessions.SessionChildren.Count;
            var held = Stopwatch.StartNew();

            File.Delete(Path.Combine(index, path.IndexKey));

            var (resuming, waited) = await resumeWithoutItsServerAsync(path);
            var resumed = await resuming.WaitAsync(TestDefaults.InProcessHang);

            if (!waited)
            {
                // Only a PC that needed the whole wait to notice the end of the server may try once more.
                await Assert.That(held.Elapsed).IsGreaterThan(SessionTimes.RenameBudget).Because(TextOf(resumed));
                Patience.AskedAgain("a resume that writes its session into the index again", SessionTimes.RenameBudget);
                continue;
            }

            await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
            await Assert.That(TextOf(resumed)).Contains($"NOTE: {SessionAnswers.ChildWasRelaunched}");
            await Assert.That(sessions.SessionChildren.Count).IsEqualTo(children + 1);
            break;
        }

        // The resume, and whether it still waited to write the entry when its server had gone.
        async Task<(Task<JsonObject> Resuming, bool Waited)> resumeWithoutItsServerAsync(SessionPath path)
        {
            // Windows refuses the rename, as it does while another program has the new file open.
            using var ofTheFiles = DirectoryDenial.Apply(index, FileSystemRights.Delete, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly);
            using var ofTheFolder = DirectoryDenial.Apply(index, FileSystemRights.DeleteSubdirectoriesAndFiles, InheritanceFlags.None, PropagationFlags.None);

            var resuming = CallAsync(rig, SessionToolSurface.Resume, OpeningOf(SessionToolSurface.Resume, path.FullPath));

            await WaitUntilAsync(() => resuming.IsCompleted || Directory.EnumerateFiles(index, $"{path.IndexKey}.new-*").Any(), "the resume never wrote the entry again");
            await sessions.SessionChildren[^1].DisposeAsync();
            await WaitUntilTheServerCountsAsGoneAsync(rig, path.FullPath);

            return (resuming, !resuming.IsCompleted);
        }
    }

    /// <summary>
    /// The control for the tests above: a check that called a working child dead would throw away the browser, the
    /// page and the tab the caller was about to pick up.
    /// </summary>
    [Test]
    public async Task AResumeOfALiveSessionStillChangesNothing()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "healthy");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session nothing is wrong with",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var resumed = TextOf(await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite exercising a resume against a session that is fine",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        await Assert.That(resumed).StartsWith(SessionAnswers.AlreadyLive(browserUp: false, purposeChanged: false));
        await Assert.That(resumed).DoesNotContain(SessionAnswers.ChildWasRelaunched);
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);
    }

    /// <summary>
    /// The MCP SDK fails the requests in flight once, when the transport closes. A request sent after that is never
    /// failed and waits for its caller alone, so BrowserAI has to refuse it. A call that was in flight when the child
    /// died is <c>ErrorCatalogueTests.TheBrowserServerEndedDuringTheCallRowIsEmittedByAChildThatDiesUnderACall</c>.
    /// </summary>
    [Test]
    public async Task ACallForwardedAfterTheChildDiedComesBackRatherThanWaitingForever()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "refused");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose browser server dies before the next call",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await sessions.SessionChildren[0].DisposeAsync();
        await WaitUntilTheServerCountsAsGoneAsync(rig, directory);

        var answer = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite calling into a session whose browser server has gone",
            ["url"] = "data:text/html,<h1>ok</h1>",
        });

        await Assert.That((bool?)answer["isError"]).IsTrue();

        await Assert.That(TextOf(answer))
            .Contains(SessionErrors.BrowserServerHasGone("browser_navigate", SessionPath.For(directory).FullPath));
    }

    /// <summary>
    /// The row in the session's log is written between the look at the child and the call to it, which a slow disk
    /// makes long. A child that ends in that time must not leave a call that nothing ever ends, because such a call
    /// also holds every update back.
    /// </summary>
    [Test]
    public async Task ACallWhoseChildEndsWhileItsRowIsWrittenComesBack()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "row-waits");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose browser server ends while a call's row is written",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        const string Why = "the suite holding the row of this call back";

        Task<JsonObject> call;

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(directory).DataFile))
        {
            // Holds the store's write lock, so the call waits with its row and has already looked at the child.
            writer.Execute("BEGIN IMMEDIATE;");

            call = CallAsync(rig, "browser_navigate", new JsonObject
            {
                ["session"] = directory,
                ["why"] = Why,
                ["url"] = "data:text/html,<h1>ok</h1>",
            });

            await WaitUntilLoggedAsync(rig, Why);

            await sessions.SessionChildren[0].DisposeAsync();
            await WaitUntilTheServerCountsAsGoneAsync(rig, directory);

            writer.Execute("COMMIT;");
        }

        var answer = await call.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((bool?)answer["isError"]).IsTrue();
        await Assert.That(TextOf(answer)).Contains(SessionErrors.BrowserServerHasGone("browser_navigate", SessionPath.For(directory).FullPath));
        await Assert.That(sessions.SessionChildren[0].ToolCallsReceived).DoesNotContain("browser_navigate");
    }

    /// <summary>
    /// A read from the browser server can also fail outright, and that is not the end of its stream. The running call
    /// gets the same answer, the log keeps the reason, and a resume starts a new browser server.
    /// </summary>
    [Test]
    public async Task ACallWhoseBrowserServerCannotBeReadIsAnsweredAndTheLogKeepsTheReason()
    {
        var failure = new IOException("the suite's connection breaks under the read");

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "unreadable");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose browser server cannot be read any more",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // Only the first child. The one after the resume answers.
        sessions.SessionChildren[0].Tools["browser_navigate"] = new FakeToolBehaviour { BreaksTheConnectionWith = failure };

        var broken = await rig.Client.SendAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite calling while the connection to the browser server breaks",
                ["url"] = "data:text/html,<h1>ok</h1>",
            },
        });

        await Assert.That((string?)broken.Error?["message"])
            .IsEqualTo(SessionErrors.BrowserServerEndedDuringTheCall("browser_navigate", SessionPath.For(directory).FullPath))
            .Because(broken.Envelope.ToJsonString());

        // The transport writes its line before it hands the failure on, so both are there once the call is answered.
        await Assert.That(ReasonsLoggedFor(rig, "the read loop ended with an error")).IsEqualTo(failure.Message);
        await Assert.That(ReasonsLoggedFor(rig, "The child did not answer 'tools/call'")).IsEqualTo(failure.Message);

        var resumed = TextOf(await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming a session whose browser server could not be read",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        await Assert.That(resumed).Contains(SessionAnswers.ChildWasRelaunched);

        var after = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite calling the browser server that the resume started",
            ["url"] = "data:text/html,<h1>ok</h1>",
        });

        await Assert.That(TextOf(after)).IsEqualTo("Page URL: data:text/html,<h1>ok</h1>");
    }

    /// <summary>
    /// The control: a check that asked a busy child, or a clock, would turn every long page action into a refusal.
    /// </summary>
    [Test]
    public async Task ASlowCallOnAHealthySessionStillGetsTheChildsOwnAnswer()
    {
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawResult = NavigateResult,

                // Holds the call open without blocking the child's read loop, so the child is alive and listening all
                // that time.
                HoldUntil = holding.Task,
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "slow");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose page action takes a while",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var slow = CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite holding a call open against a healthy child",
            ["url"] = "data:text/html,<h1>ok</h1>",
        });

        // Let go only when the child has the request and has not answered it.
        await WaitUntilTheChildIsHoldingAsync(sessions);
        holding.SetResult();

        var answer = await slow;

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(answer)).IsEqualTo("Page URL: data:text/html,<h1>ok</h1>");
    }

    /// <summary>The arguments of an init or a resume that nothing holds back.</summary>
    private static JsonObject OpeningOf(string tool, string directory) => new()
    {
        ["directory"] = directory,
        [tool is SessionToolSurface.Init ? "purpose" : "why"] = "a session whose browser server ends while it opens",
        ["headed"] = false,
        ["transcript"] = false,
        ["captureNetwork"] = false,
        ["idleMinutes"] = 10,
    };

    /// <summary>
    /// Hears that a browser server listed the right tools, which is after the last thing an opening asks of it, and
    /// ends that server then.
    /// </summary>
    private sealed class EndsTheBrowserServer(RigSessionEnvironment sessions) : IInstallHealth
    {
        public bool Ends { get; set; } = true;

        /// <summary>Whether BrowserAI has seen the end of the newest server.</summary>
        public Func<bool> HasNoticed { get; set; } = static () => false;

        /// <inheritdoc />
        public Task BrokenAsync(string difference) => Task.CompletedTask;

        /// <inheritdoc />
        public async Task IntactAsync()
        {
            if (Ends)
            {
                await sessions.SessionChildren[^1].DisposeAsync();
                await WaitUntilAsync(HasNoticed, "nobody saw the browser server end");
            }
        }
    }

    /// <summary>
    /// Waits until the session's child has the held call. Let go any earlier, the test would be two round trips and
    /// not one outstanding call.
    /// </summary>
    private static async Task WaitUntilTheChildIsHoldingAsync(RigSessionEnvironment sessions)
    {
        using var patience = new CancellationTokenSource(TestDefaults.InProcessHang);

        while (!sessions.SessionChildren[0].ToolCallsReceived.Contains("browser_navigate"))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), patience.Token);
        }
    }

    /// <summary>Waits until BrowserAI counts the session's browser server as gone.</summary>
    /// <remarks>
    /// The transport writes its line about the end of the stream before it is disconnected, so a call that is sent at
    /// that line can still find the server there.
    /// </remarks>
    private static async Task WaitUntilTheServerCountsAsGoneAsync(McpTestHarness rig, string directory)
    {
        var server = rig.Host.Sessions.Find(directory)!.Child;

        await WaitUntilAsync(() => server.ChildHasGone, "the end of the browser server was never noticed");
    }

    private static async Task WaitUntilLoggedAsync(McpTestHarness rig, string text)
    {
        using var patience = new CancellationTokenSource(TestDefaults.InProcessHang);

        while (!rig.Logs.Logged(text))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), patience.Token);
        }
    }

    /// <summary>
    /// A child that did not shut down cleanly, killed or ended by itself, can lose the cookies and the
    /// <c>localStorage</c> of its last seconds, in Chromium and in Firefox. The note has to say so and must not blame
    /// a kill. This reads the words themselves, because every other test compares with the constant and stays green
    /// through any rewrite of it.
    /// </summary>
    [Test]
    public async Task TheRelaunchNoteDoesNotPromiseThatStoredStateSurvived()
    {
        var note = SessionAnswers.ChildWasRelaunched;

        await Assert.That(note)
            .DoesNotContain("stored state are still there")
            .Because("a relaunch follows a browser that did not shut down cleanly, and measurement says the cookie"
                + " and localStorage writes are exactly what it may not have flushed");

        // The folder itself is intact. A caller that concluded otherwise would destroy a session it can still use.
        await Assert.That(note).Contains("profile");

        // The caller has to be told to look, because which store is lost differs per browser. Any wording of
        // that instruction will do.
        var tellsTheCallerToLook =
            (note.Contains("read", StringComparison.OrdinalIgnoreCase)
                && note.Contains("back", StringComparison.OrdinalIgnoreCase))
            || note.Contains("verify", StringComparison.OrdinalIgnoreCase)
            || note.Contains("check", StringComparison.OrdinalIgnoreCase);

        await Assert.That(tellsTheCallerToLook)
            .IsTrue()
            .Because("the note names a risk; without an instruction the model has no action to take from it");

        // Not "killed": a child that ends by itself loses the same stores.
        await Assert.That(note)
            .DoesNotContain("was killed")
            .Because("a child that ends by itself loses the same stores; scoping the warning to a kill would understate it");
    }

    /// <summary>The messages of the exceptions that were logged under this line, or nothing when the line is not there.</summary>
    private static string ReasonsLoggedFor(McpTestHarness rig, string line) =>
        string.Join(" | ", rig.Logs.Records
            .Where(record => record.Message.Contains(line, StringComparison.Ordinal))
            .Select(static record => record.Exception?.Message ?? "no exception"));
}
