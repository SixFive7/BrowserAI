// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A session last used by another version of BrowserAI says so when it is opened again or read.
/// </summary>
internal sealed class WrittenByAnotherVersionTests
{
    /// <summary>A version that no build of this repository can have.</summary>
    private const string AnOlderBuild = "1.0.0-planted.older";

    /// <summary>
    /// The version has to be read before the session is opened, because opening it writes this build's version into
    /// the record. The record is written here through the store, as an older BrowserAI would have left it.
    /// </summary>
    [Test]
    public async Task ResumeSaysWhenTheRecordWasWrittenByAnotherBuildAndSaysNothingWhenItWasNot()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var older = await PlantASessionWrittenByAsync(sessions, "resume-older", AnOlderBuild);
        var same = await PlantASessionWrittenByAsync(sessions, "resume-same", BuildVersion.Current);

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

        var older = await PlantASessionWrittenByAsync(sessions, "catchup-older", AnOlderBuild);
        var same = await PlantASessionWrittenByAsync(sessions, "catchup-same", BuildVersion.Current);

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
