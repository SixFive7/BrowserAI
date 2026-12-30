// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The one time-ordered log inside <c>browserai.data</c>: what goes in it, in what order, which outcome each
/// row carries, and what a failed row keeps.
/// </summary>
internal sealed class SessionLogTests
{
    [Test]
    public async Task ThePurposeChangeLandsBetweenTheCallsItExplains()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour(),
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "one-stream");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "reproducing the checkout 500 on staging",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,before",
            ["session"] = directory,
            ["why"] = "establishing that the page loads at all",
        });

        _ = await CallAsync(rig, SessionToolSurface.ChangePurpose, new JsonObject
        {
            ["session"] = directory,
            ["purpose"] = "tracking the checkout redirect loop on staging",
            ["why"] = "the 500 turned out to be a redirect loop",
        });

        _ = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,after",
            ["session"] = directory,
            ["why"] = "watching where the redirect goes now that the cause is known",
        });

        var log = await SettledLogOf(directory);

        // One list, in the order things happened. Two lists that a reader has to merge by time would pass
        // every other test here.
        await Assert.That(log.Select(entry => entry.Tool).ToArray())
            .IsEquivalentTo([
                SessionToolSurface.Init,
                "browser_navigate",
                SessionToolSurface.ChangePurpose,
                "browser_navigate",
            ]);

        // init has no `why`. Its row carries the purpose, which is why the session exists.
        await Assert.That(log[0].Why).IsEqualTo("reproducing the checkout 500 on staging");

        await Assert.That(log[1].Why).IsEqualTo("establishing that the page loads at all");
        await Assert.That(log[2].Why).IsEqualTo("the 500 turned out to be a redirect loop");
        await Assert.That(log[3].Why).IsEqualTo("watching where the redirect goes now that the cause is known");

        foreach (var (earlier, later) in log.Zip(log.Skip(1)))
        {
            await Assert.That(earlier.At).IsLessThanOrEqualTo(later.At);
        }

        // The ids only go up, so an entry keeps its number and a new one changes only the last page.
        foreach (var (earlier, later) in log.Zip(log.Skip(1)))
        {
            await Assert.That(earlier.Id).IsLessThan(later.Id);
        }

        // A row stores an answer only when the call failed.
        foreach (var entry in log)
        {
            await Assert.That(entry.Outcome).IsEqualTo(SessionStore.Successful);
            await Assert.That(entry.SettledAt).IsNotNull();
            await Assert.That(entry.Failure).IsNull();
        }

        var record = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;

        // The purpose moved and the previous one is kept, with a date that places it between the calls.
        await Assert.That(record.Purpose).IsEqualTo("tracking the checkout redirect loop on staging");
        await Assert.That(record.PurposeHistory.Select(statement => statement.Value).ToArray())
            .IsEquivalentTo(["reproducing the checkout 500 on staging", "tracking the checkout redirect loop on staging"]);

        var moved = record.PurposeHistory[^1].At;

        await Assert.That(moved).IsGreaterThanOrEqualTo(log[1].At);
        await Assert.That(moved).IsLessThanOrEqualTo(log[3].At);
    }

    /// <summary>
    /// A call is a row and no statement, and the record in memory is read again at a statement. The answer about an open
    /// session tells of its last use all the same.
    /// </summary>
    [Test]
    public async Task AResumeOfAnOpenSessionKnowsOfTheCallsSinceItsOpening()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour(),
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "used-since");

        _ = await CallAsync(rig, SessionToolSurface.Init, Opening(directory, "purpose", "a session that is used after it was opened"));
        _ = await CallAsync(rig, "browser_navigate", new JsonObject { ["url"] = "data:text/html,used", ["session"] = directory, ["why"] = "using it" });

        var used = await RecordedSession.SettledRowAsync(directory, "browser_navigate");
        var resumed = TextOf(await CallAsync(rig, SessionToolSurface.Resume, Opening(directory, "why", "the suite asking when it was last used")));
        var said = DateTimeOffset.Parse(resumed.Split("last used: ")[1].Split('\n')[0], CultureInfo.InvariantCulture);

        await Assert.That(resumed).StartsWith(SessionAnswers.AlreadyLive(browserUp: true, purposeChanged: false));
        await Assert.That(said).IsGreaterThanOrEqualTo(used.SettledAt!.Value);
    }

    /// <summary>
    /// The resume of an open session reads the record once more for the time of its last use. When that fails, the call is
    /// written down and the session as it was, so the answer is that of any other.
    /// </summary>
    [Test]
    public async Task AResumeOfAnOpenSessionWhoseRecordCannotBeReadOnceMoreIsAnsweredLikeAnyOther()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "not-read-once-more");

        _ = await CallAsync(rig, SessionToolSurface.Init, Opening(directory, "purpose", "a session whose record cannot be read for a moment"));

        using var beside = SqliteDatabase.OpenForWriting(SessionPath.For(directory).DataFile);

        beside.SetBusyTimeout(TestDefaults.InProcessHang);

        // Every read of the record needs this column, and no row of a call does.
        beside.Execute("ALTER TABLE statements RENAME COLUMN value TO kept;");

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, Opening(directory, "why", "the suite resuming a session that is open"));

        beside.Execute("ALTER TABLE statements RENAME COLUMN kept TO value;");

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(TextOf(resumed)).StartsWith(SessionAnswers.AlreadyLive(browserUp: false, purposeChanged: false));
        await Assert.That((await RecordedSession.SettledRowAsync(directory, SessionToolSurface.Resume)).Outcome).IsEqualTo(SessionStore.Successful);
    }

    /// <summary>
    /// Two changes of the purpose can be under way at once, and both have looked at it before either is written. Each says
    /// which purpose it took the place of.
    /// </summary>
    [Test]
    public async Task TwoChangesOfThePurposeAtOnceEachNameTheOneTheyReplaced()
    {
        const string First = "what it was made for";

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "changed-twice");

        _ = await CallAsync(rig, SessionToolSurface.Init, Opening(directory, "purpose", First));

        var changes = new Dictionary<int, string>();

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(directory).DataFile))
        {
            // Holds the store's write lock, so neither is written before both were taken in.
            writer.Execute("BEGIN IMMEDIATE;");

            foreach (var purpose in new[] { "the one purpose", "the other purpose" })
            {
                changes.Add(
                    await rig.Client.BeginAsync("tools/call", new JsonObject
                    {
                        ["name"] = SessionToolSurface.ChangePurpose,
                        ["arguments"] = new JsonObject { ["session"] = directory, ["purpose"] = purpose, ["why"] = "the suite changing it twice at once" },
                    }),
                    purpose);
            }

            // Answered without a write, and sent after both.
            await rig.Client.ReadUntilAsync(await ListingIsAnsweredAsync(rig, Directory.CreateDirectory(Path.Combine(sessions.Root, "nothing-in-it")).FullName));

            writer.Execute("COMMIT;");
        }

        var answers = await rig.Client.AwaitManyAsync(changes.Keys);
        var history = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.PurposeHistory.Select(static statement => statement.Value).ToList();

        await Assert.That(history.Count).IsEqualTo(3);

        foreach (var (id, envelope) in answers)
        {
            var before = history[history.IndexOf(changes[id]) - 1];

            await Assert.That(TextOf(envelope["result"]!.AsObject())).IsEqualTo($"Purpose of '{directory}' is now: {changes[id]}\nIt was: {before}");
        }
    }

    /// <summary>Asks for the sessions of an empty folder, and gives what tells that this was answered.</summary>
    private static async Task<Func<bool>> ListingIsAnsweredAsync(McpTestHarness rig, string empty)
    {
        var listing = await rig.Client.BeginAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.List,
            ["arguments"] = new JsonObject { ["directory"] = empty },
        });

        return () => rig.Client.FramesReceived.Any(frame => frame.Length is not 0 && (int?)(JsonNode.Parse(frame) as JsonObject)?["id"] == listing);
    }

    /// <summary>The arguments of an init or a resume that nothing holds back.</summary>
    private static JsonObject Opening(string directory, string reason, string text) => new()
    {
        ["directory"] = directory,
        [reason] = text,
        ["headed"] = false,
        ["transcript"] = false,
        ["captureNetwork"] = false,
        ["idleMinutes"] = 10,
    };

    [Test]
    public async Task AResumeWritesItsOwnArrivalIntoTheSameStream()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "arrival");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session somebody else will pick up",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // Already open in this BrowserAI, which is the path that returns early.
        _ = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "picking this up after the overnight run stopped",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var log = await SettledLogOf(directory);

        await Assert.That(log.Select(entry => entry.Tool).ToArray())
            .IsEquivalentTo([SessionToolSurface.Init, SessionToolSurface.Resume]);

        await Assert.That(log[^1].Why).IsEqualTo("picking this up after the overnight run stopped");
        await Assert.That(log[^1].Outcome).IsEqualTo(SessionStore.Successful);
    }

    /// <summary>
    /// The record is the only place where a refusal survives, and a reader needs it most when a session did
    /// nothing. The row is written settled: nothing was forwarded, so the answer was never unknown.
    /// </summary>
    [Test]
    public async Task ARefusedCallIsRecordedAsAFailedRowCarryingTheRefusal()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools[RepositoryVerdicts.ADenial.Name] = new FakeToolBehaviour());

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var before = (await RecordedSession.LogOfAsync(rig.Session!)).Count;

        var refused = await CallAsync(rig, RepositoryVerdicts.ADenial.Name, new JsonObject
        {
            ["session"] = rig.Session!,
            ["why"] = "reaching for a tool this server does not advertise",
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();

        var after = await RecordedSession.LogOfAsync(rig.Session!);
        var row = after.Single(entry => entry.Tool == RepositoryVerdicts.ADenial.Name);

        await Assert.That(after.Count).IsEqualTo(before + 1);
        await Assert.That(row.Why).IsEqualTo("reaching for a tool this server does not advertise");

        // What the caller was told, and not a summary of it.
        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
        await Assert.That(row.SettledAt).IsNotNull();
        await Assert.That(row.Failure).IsEqualTo(TextOf(refused));
    }

    /// <summary>
    /// The browser's server reports a tool error inside an ordinary JSON-RPC result, so a call that timed out and
    /// one that worked look the same to the transport.
    /// </summary>
    [Test]
    public async Task AChildErrorIsAFailedRowAndItsPayloadIsWhatTheChildSaid()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                // As the server sends it: a result that carries `isError`.
                RawResult = """{"content":[{"type":"text","text":"TimeoutError: page.goto: Timeout 30000ms exceeded."}],"isError":true}""",
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "child-error");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose navigation fails",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,never",
            ["session"] = directory,
            ["why"] = "loading a page that will not load",
        });

        var settledLog = await SettledLogOf(directory);
        var row = settledLog.Single(entry => entry.Tool is "browser_navigate");

        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
        await Assert.That(row.SettledAt).IsNotNull();
        await Assert.That(row.Failure).IsNotNull();
        await Assert.That(row.Failure!).Contains("Timeout 30000ms exceeded");

        // The control: a call that worked stores no answer.
        var init = settledLog.Single(entry => entry.Tool == SessionToolSurface.Init);

        await Assert.That(init.Outcome).IsEqualTo(SessionStore.Successful);
        await Assert.That(init.Failure).IsNull();
    }

    /// <summary>
    /// The answer and the row of an opening whose browser server did not start say why in the same words, with the cause
    /// that Windows gave. Agents read both, so a .NET exception with its stack stands in the log alone.
    /// </summary>
    /// <param name="message">What the exception says itself. Its cause is that Windows refused.</param>
    /// <param name="said">What the answer and the row say of it.</param>
    [Test]
    [Arguments("Could not start 'node.exe' in 'output'.", "Could not start 'node.exe' in 'output'. Access is denied.")]
    [Arguments("Could not start 'node.exe': Access is denied.", "Could not start 'node.exe': Access is denied.")]
    public async Task AnOpeningThatFailedSaysWhyInWordsAndItsExceptionIsInTheLog(string message, string said)
    {
        var failure = new IOException(message, new Win32Exception(5, "Access is denied."));

        await using var sessions = await RigSessionEnvironment.FailingAsync(failure);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "does-not-start");

        var refused = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose browser server does not start",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var row = (await RecordedSession.LogOfAsync(directory)).Single();

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That((row.Tool, row.Outcome)).IsEqualTo((SessionToolSurface.Init, SessionStore.Failed));

        // Together, so that a fault in the one does not hide one in the other.
        using (Assert.Multiple())
        {
            await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.BrowserRuntimeDidNotStart(SessionPath.For(directory).FullPath, said));
            await Assert.That(row.Failure).IsEqualTo(said);
        }

        await Assert.That(rig.Logs.Records.Count(record => ReferenceEquals(record.Exception, failure))).IsEqualTo(1);
    }

    /// <summary>
    /// The row is written before the call is forwarded, or it would be missing for a call that hangs, a child
    /// that dies and a process that is killed. It is read here through a second connection, as
    /// <c>browserai_catch_up</c> reads a live session.
    /// </summary>
    [Test]
    public async Task ARowIsOnDiskAndInFlightWhileTheCallIsStillOutstanding()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour { HoldUntil = release.Task },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "in-flight-before-forward");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose call is watched while it is outstanding",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var call = CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,held",
            ["session"] = directory,
            ["why"] = "a call that is watched while it is still outstanding",
        });

        try
        {
            // The child has the call, so it really is outstanding.
            var arrived = Stopwatch.StartNew();

            while (!sessions.SessionChildren.Any(child => child.ToolCallsReceived.Contains("browser_navigate")))
            {
                await Assert.That(arrived.Elapsed).IsLessThan(TestDefaults.InProcessHang)
                    .Because("the held call never reached the child, so nothing below is about an outstanding call");

                await Task.Delay(10);
            }

            var pending = (await RecordedSession.LogOfAsync(directory)).Single(row => row.Tool is "browser_navigate");

            await Assert.That(pending.Outcome).IsEqualTo(SessionStore.InFlight);
            await Assert.That(pending.Why).IsEqualTo("a call that is watched while it is still outstanding");
            await Assert.That(pending.SettledAt).IsNull();
            await Assert.That(pending.Failure).IsNull();
        }
        finally
        {
            release.SetResult();
        }

        _ = await call;

        // It settles when the answer arrives, with the time, which gives the call its duration.
        var settled = (await SettledLogOf(directory)).Single(row => row.Tool is "browser_navigate");

        await Assert.That(settled.Outcome).IsEqualTo(SessionStore.Successful);
        await Assert.That(settled.SettledAt).IsNotNull();
        await Assert.That(settled.SettledAt!.Value).IsGreaterThanOrEqualTo(settled.At);
        await Assert.That(settled.Failure).IsNull();
    }

    /// <summary>One session's log, once every row in it has settled.</summary>
    /// <remarks>
    /// A row settles after the answer has gone back to the caller, so a row that is read as soon as a call returns
    /// can still be in flight.
    /// </remarks>
    private static async Task<IReadOnlyList<SessionLogRow>> SettledLogOf(string directory)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var log = await RecordedSession.LogOfAsync(directory);

            if (log.Count > 0 && log.All(row => row.Outcome is not SessionStore.InFlight))
            {
                return log;
            }

            await Assert.That(waited.Elapsed).IsLessThan(TestDefaults.InProcessHang)
                .Because($"a row this session logged never settled, so every outcome below would be about a call that never came back ({log.Count} rows)");

            await Task.Delay(10);
        }
    }
}
