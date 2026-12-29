// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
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
    /// The row of an opening whose browser server did not start says why in words, with the cause that Windows gave. An
    /// agent reads it back, so a .NET exception with its stack stands in the log and not here.
    /// </summary>
    /// <param name="message">What the exception says itself. Its cause is that Windows refused.</param>
    /// <param name="recorded">What the row has.</param>
    [Test]
    [Arguments("Could not start 'node.exe' in 'output'.", "Could not start 'node.exe' in 'output'. Access is denied.")]
    [Arguments("Could not start 'node.exe': Access is denied.", "Could not start 'node.exe': Access is denied.")]
    public async Task AnOpeningThatFailedIsARowInWordsAndItsExceptionIsInTheLog(string message, string recorded)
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
        await Assert.That(row.Failure).IsEqualTo(recorded);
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

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
