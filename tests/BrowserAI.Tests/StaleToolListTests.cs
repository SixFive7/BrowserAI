// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A client whose tool list came from a BrowserAI that has gone. The first call of a connection that never
/// asked for the list is refused once, with a notification that the list changed. A session last used by
/// another version says so when it is opened again or read.
/// </summary>
/// <remarks>
/// <para>
/// Claude Code 2.1.353 starts a server that has exited again at the next tool call, and sends
/// <c>initialize</c> and <c>tools/call</c> without a <c>tools/list</c>. After the refusal and the notification
/// it asks for the list. Codex, checked at codex-cli 0.155.0-alpha.9.2, takes the list once for each thread and
/// ignores the notification. How to check both is in <c>internals/facts/ai-apps.md</c>.
/// </para>
/// <para>
/// The client here is a stand-in, so this shows what BrowserAI sends. What a real client does with it is in
/// <c>ClientReconnectTests</c>.
/// </para>
/// </remarks>
internal sealed class StaleToolListTests
{
    /// <summary>A version that no build of this repository can have.</summary>
    private const string AnOlderBuild = "1.0.0-planted.older";

    /// <summary>
    /// The refusal comes once for each connection, because a client that never asks for the list would otherwise be
    /// locked out.
    /// </summary>
    [Test]
    public async Task ACallBeforeAnyToolsListIsRefusedOnceWithTheNotificationAndThenForwarded()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            sessions: sessions,
            listsBeforeCalling: false);

        var directory = Path.Combine(sessions.Root, "stale-list-refused-once");

        var arguments = new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session a refused first call did not open",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        };

        var first = await CallAsync(rig, SessionToolSurface.Init, arguments.DeepClone().AsObject());

        await Assert.That((bool?)first["isError"]).IsTrue();

        // The tool list follows these sentences; ToolListInRefusalsTests checks it. Asking for the list here would
        // end the situation that this test is about.
        await Assert.That(TextOf(first)).StartsWith(
            SessionErrors.ToolListPredatesThisServer(SessionToolSurface.Init, BuildVersion.Current, "BrowserAI.RawPipeClient"));
        await Assert.That(TextOf(first)).Contains("\n\nThe tools this BrowserAI has now:\n- " + SessionToolSurface.Init + ": ");

        // The notification is written before the answer, so the client has read it by now.
        await Assert.That(Notifications(rig, "notifications/tools/list_changed")).IsEqualTo(1);

        // Nothing was opened. Otherwise the retry below would be refused because the session already exists.
        await Assert.That(Directory.Exists(directory)).IsFalse();

        // The same call, still without a `tools/list` before it, goes through.
        var second = await CallAsync(rig, SessionToolSurface.Init, arguments);

        await Assert.That((bool?)second["isError"]).IsFalse();
        await Assert.That(TextOf(second)).Contains("Session ready.");

        // One notification for the whole connection.
        await Assert.That(Notifications(rig, "notifications/tools/list_changed")).IsEqualTo(1);
    }

    /// <summary>The usual path: a client asks for the list right after the handshake.</summary>
    [Test]
    public async Task AConnectionThatListsFirstIsNeverRefusedAndIsSentNoNotification()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawResult = """{"content":[{"type":"text","text":"navigated"}]}""",
            });

        // The rig lists first and then opens its session with a tools/call, so having a session already shows that
        // nothing was refused.
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        await Assert.That(rig.Session).IsNotNull();

        var navigate = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = rig.Session!,
            ["why"] = "the suite checking that a listed connection is not refused",
            ["url"] = "data:text/html,stale",
        });

        await Assert.That((bool?)navigate["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(navigate)).DoesNotContain("has never asked BrowserAI for its tool list");
        await Assert.That(Notifications(rig, "notifications/tools/list_changed")).IsEqualTo(0);
    }

    /// <summary>
    /// The version has to be read before the session is opened, because opening it writes this build's version into
    /// the record. The record is written here through the store, as an older BrowserAI would have left it.
    /// </summary>
    [Test]
    public async Task ResumeSaysWhenTheRecordWasWrittenByAnotherBuildAndSaysNothingWhenItWasNot()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var older = await PlantASessionWrittenByAsync(sessions, "stale-list-resume-older", AnOlderBuild);
        var same = await PlantASessionWrittenByAsync(sessions, "stale-list-resume-same", BuildVersion.Current);

        var resumedOlder = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = older,
            [SessionToolSurface.WhyParameter] = "the suite reading the courtesy line back",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)resumedOlder["isError"]).IsFalse();
        await Assert.That(TextOf(resumedOlder)).Contains(SessionAnswers.ServedByADifferentVersion(AnOlderBuild));

        // The resume added this build beside the old one, and the history shows both.
        await Assert.That(TextOf(resumedOlder)).Contains(AnOlderBuild);
        await Assert.That(TextOf(resumedOlder)).Contains(BuildVersion.Current);

        var resumedSame = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = same,
            [SessionToolSurface.WhyParameter] = "the suite checking the note stays silent",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)resumedSame["isError"]).IsFalse();
        await Assert.That(TextOf(resumedSame)).DoesNotContain("the BrowserAI serving you now is");
    }

    /// <summary>
    /// This tool only reads, also while another BrowserAI drives the session, so it may not write its own version
    /// into the record.
    /// </summary>
    [Test]
    public async Task CatchUpCarriesTheSameLineOnPageOneAndStampsNothing()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var older = await PlantASessionWrittenByAsync(sessions, "stale-list-catchup-older", AnOlderBuild);
        var same = await PlantASessionWrittenByAsync(sessions, "stale-list-catchup-same", BuildVersion.Current);

        var read = await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject { ["why"] = "the suite reading back what this session did", [SessionToolSurface.SessionParameter] = older });

        await Assert.That((bool?)read["isError"]).IsFalse();
        await Assert.That(TextOf(read)).Contains(SessionAnswers.ServedByADifferentVersion(AnOlderBuild));

        // The record still names only the build that wrote it.
        var after = (await SessionLock.ReadRecordAsync(SessionPath.For(older)))!;

        await Assert.That(after.BrowserAiVersion).IsEqualTo(AnOlderBuild);
        await Assert.That(after.BrowserAiVersionHistory.Count).IsEqualTo(1);

        var quiet = await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject { ["why"] = "the suite reading back what this session did", [SessionToolSurface.SessionParameter] = same });

        await Assert.That(TextOf(quiet)).DoesNotContain("the BrowserAI serving you now is");
    }

    /// <summary>A session as another version of BrowserAI would have left it: a record, and nobody driving it.</summary>
    private static async Task<string> PlantASessionWrittenByAsync(RigSessionEnvironment sessions, string name, string version)
    {
        var directory = Path.Combine(sessions.Root, name);

        _ = Directory.CreateDirectory(directory);

        var location = SessionPath.For(directory);

        // Yesterday, so that these rows come before the ones that a resume adds.
        var at = SessionRecordReader.Stamp(DateTimeOffset.Now.AddDays(-1));

        await using var store = await SessionStore.OpenForWritingAsync(location.DataFile);

        await store.RecordAcquisitionAsync(
        [
            new StoredStatement(RecordFields.Directory, at, location.FullPath),
            new StoredStatement(RecordFields.Browser, at, SessionManager.DefaultBrowser),
            new StoredStatement(RecordFields.Purpose, at, $"planted as a session a BrowserAI {version} left behind"),
            new StoredStatement(RecordFields.BrowserAiVersion, at, version),
        ]);

        return directory;
    }

    /// <summary>How many notifications of one method this client has read.</summary>
    private static int Notifications(McpTestHarness rig, string method) =>
        rig.Client.FramesReceived
            .Select(frame => JsonNode.Parse(FrameChannel.TextOf(frame)) as JsonObject)
            .Count(envelope => envelope is not null
                && envelope["id"] is null
                && (string?)envelope["method"] == method);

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
