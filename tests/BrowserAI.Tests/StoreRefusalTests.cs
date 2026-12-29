// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What happens when SQLite refuses a write into a session's record after the work it is about was
/// done, as on a full disk: how a call ended, why a browser was closed, that a session was opened and
/// that a destroy began. The caller still gets its answer, the work goes on, and the log says what the
/// record lacks.
/// </summary>
/// <remarks>
/// A second connection puts a trigger in the live store that refuses one kind of write, so the refusal
/// comes from SQLite at that write and at no other. An access rule would not do, because Windows does
/// not check one again for a file that is open. A record is looked through when it is opened, and one
/// that holds a trigger is not opened, so the trigger comes in after that and goes before the next.
/// </remarks>
internal sealed class StoreRefusalTests
{
    /// <summary>What the trigger refuses with, which has to be the failure in the log.</summary>
    private const string Refusal = "this write is refused on purpose";

    /// <summary>The trigger's name, by which it is taken away again.</summary>
    private const string Trigger = "refuse_this_write";

    /// <summary>What the double answers a navigation with.</summary>
    private const string Navigated = "Page URL: data:text/html,<h1>ok</h1>";

    /// <summary>What the log says about a call's outcome that is not in the record.</summary>
    private const string OutcomeMissing = "could not be written; the call itself was answered";

    /// <summary>
    /// The outcome of a call cannot be written. The caller gets the browser's answer all the same, and so
    /// does a close, whose outcome is written before it answers. Both rows stay open in the record.
    /// </summary>
    [Test]
    public async Task ACallWhoseOutcomeCannotBeWrittenIsAnsweredAllTheSame()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(TheBrowserTools);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var session = rig.Session!;

        Execute(session, $"CREATE TRIGGER {Trigger} BEFORE UPDATE ON log BEGIN SELECT RAISE(ABORT, '{Refusal}'); END;");

        var navigated = await NavigateAsync(rig);

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(navigated));
        await Assert.That(HostConnection.TextOf(navigated)).Contains(Navigated);

        var closed = await CloseAsync(rig);

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(closed));
        await Assert.That(HostConnection.TextOf(closed)).IsEqualTo(SessionAnswers.ClosedByTheAgent);

        // The navigation's outcome is written after its answer has gone out, so its record is waited for.
        await BackgroundServerRig.WaitUntilAsync(
            () => rig.Logs.Records.Count(static record => record.Message.Contains(OutcomeMissing, StringComparison.Ordinal)) >= 2,
            "the log never said of both calls that their outcome is not in the record");

        await Assert.That(TheRefusalLoggedAs(rig, OutcomeMissing)).Contains(Refusal);

        Execute(session, $"DROP TRIGGER {Trigger};");

        var rows = await RecordedSession.LogOfAsync(session);

        await Assert.That(rows.Single(static row => row.Tool == "browser_navigate").Outcome).IsEqualTo(SessionStore.InFlight);
        await Assert.That(rows.Single(static row => row.Tool == SessionToolSurface.Close).Outcome).IsEqualTo(SessionStore.InFlight);

        // The control: without the trigger the next call's outcome is in the record again.
        _ = await CloseAsync(rig);

        await Assert.That((await RecordedSession.LogOfAsync(session))[^1].Outcome).IsEqualTo(SessionStore.Successful);
    }

    /// <summary>
    /// The reason of a close cannot be written. The close is done and says so, the session stays closed for
    /// every call, and a resume opens it again.
    /// </summary>
    [Test]
    public async Task ACloseWhoseReasonCannotBeWrittenIsDoneAllTheSame()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(TheBrowserTools);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var session = rig.Session!;

        _ = await NavigateAsync(rig);

        RefuseTheField(session, RecordFields.Closed);

        var closed = await CloseAsync(rig);

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(closed));
        await Assert.That(HostConnection.TextOf(closed)).IsEqualTo(SessionAnswers.ClosedByTheAgent);

        // The browser really was closed, and the session's child ended with it.
        var first = sessions.SessionChildren[0];

        await Assert.That(first.ToolCallsReceived.Count(static tool => tool == LiveSession.BrowserCloseTool)).IsEqualTo(1);
        await BackgroundServerRig.WaitUntilAsync(() => first.HasStopped, "the close never ended the session's browser server");

        await Assert.That(TheRefusalLoggedAs(rig, $"was closed ({nameof(SessionCloseCause.Caller)}) could not be recorded")).Contains(Refusal);

        // The reason is not in the record, and the session still knows it.
        var refused = await NavigateAsync(rig);

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(HostConnection.TextOf(refused)).Contains(SessionToolSurface.Resume);

        Execute(session, $"DROP TRIGGER {Trigger};");

        var resumed = await ResumeAsync(rig);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(resumed));
        await Assert.That(HostConnection.TextOf(await NavigateAsync(rig))).Contains(Navigated);
    }

    /// <summary>The opening of a session cannot be written. The session is open, and its calls are answered.</summary>
    [Test]
    public async Task AResumeWhoseOpeningCannotBeWrittenOpensTheSessionAllTheSame()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(TheBrowserTools);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        _ = await CloseAsync(rig);

        RefuseTheFieldOnceTheFolderIsTaken(rig, RecordFields.Opened);

        var resumed = await ResumeAsync(rig);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(resumed));
        await Assert.That(TheRefusalLoggedAs(rig, "was closed (opening) could not be recorded")).Contains(Refusal);
        await Assert.That(HostConnection.TextOf(await NavigateAsync(rig))).Contains(Navigated);
    }

    /// <summary>The start of a destroy cannot be written. The destroy goes on, and the folder is gone.</summary>
    [Test]
    public async Task ADestroyWhoseStartCannotBeWrittenDeletesTheSessionAllTheSame()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(TheBrowserTools);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var session = rig.Session!;

        RefuseTheFieldOnceTheFolderIsTaken(rig, RecordFields.DestroyBegun);

        var destroyed = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = session,
            ["why"] = "the suite destroying a session whose record takes no word of it",
        });

        await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(destroyed));
        await Assert.That(HostConnection.TextOf(destroyed)).Contains("Destroyed the session");
        await Assert.That(Directory.Exists(session)).IsFalse();
        await Assert.That(TheRefusalLoggedAs(rig, "The start of the destroy of")).Contains(Refusal);
    }

    /// <summary>Programs each session's double with the two tools these tests call.</summary>
    private static void TheBrowserTools(FakePlaywrightChild child)
    {
        child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = $$"""{"content":[{"type":"text","text":"{{Navigated}}"}]}""" };
        child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { RawResult = """{"content":[{"type":"text","text":"No open tabs."}]}""" };
    }

    /// <summary>Makes the live store refuse every statement about one field.</summary>
    private static void RefuseTheField(string session, string field) =>
        Execute(session, $"CREATE TRIGGER {Trigger} BEFORE INSERT ON statements WHEN NEW.field = '{field}' BEGIN SELECT RAISE(ABORT, '{Refusal}'); END;");

    /// <summary>
    /// Makes the store refuse every statement about one field, from the moment the next call has taken the
    /// session's folder again.
    /// </summary>
    /// <remarks>
    /// The call writes a log line once it has the folder and its record is open, and this runs inside that
    /// line, so the trigger is there before the call goes on to its next statement.
    /// </remarks>
    private static void RefuseTheFieldOnceTheFolderIsTaken(McpTestHarness rig, string field)
    {
        var planted = 0;

        rig.Logs.Written = record =>
        {
            if (record.Message.StartsWith("Session lock re-acquired for ", StringComparison.Ordinal) && Interlocked.Exchange(ref planted, 1) is 0)
            {
                RefuseTheField(rig.Session!, field);
            }
        };
    }

    /// <summary>Runs one statement in a session's store over a connection of the test's own.</summary>
    private static void Execute(string session, string statement)
    {
        using var saboteur = SqliteDatabase.OpenForWriting(Path.Combine(session, SessionLayout.DataFileName));

        saboteur.SetBusyTimeout(TestDefaults.InProcessHang);
        saboteur.Execute(statement);
    }

    /// <summary>The failure beside the log record with this text, or a sentence that says there is no such record.</summary>
    private static string TheRefusalLoggedAs(McpTestHarness rig, string text) =>
        rig.Logs.Records.FirstOrDefault(record => record.Message.Contains(text, StringComparison.Ordinal)) is { } logged
            ? logged.Exception?.Message ?? $"The record '{logged.Message}' carries no failure."
            : $"No log record says '{text}'.";

    private static Task<JsonObject> NavigateAsync(McpTestHarness rig) =>
        CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = rig.Session!,
            ["why"] = "the suite calling a session whose record refuses a write",
            ["url"] = "data:text/html,<h1>ok</h1>",
        });

    private static Task<JsonObject> CloseAsync(McpTestHarness rig) =>
        CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = rig.Session!,
            ["why"] = "the suite closing a session whose record refuses a write",
        });

    private static Task<JsonObject> ResumeAsync(McpTestHarness rig) =>
        CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = rig.Session!,
            ["why"] = "the suite resuming a session whose record refused a write",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

    private static Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });
}
