// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A session's <c>output\</c> holds what the child left in it, and BrowserAI adds no structure to
/// it.
/// </summary>
/// <remarks>
/// Also held here: the child's working directory, upstream's eviction staying off, and the line
/// about other sessions in an <c>init</c> answer.
/// </remarks>
internal sealed class FlatOutputTests
{
    /// <summary>
    /// BrowserAI makes these four folders and no others, whatever a call writes. A <c>filename</c>
    /// reaches the child as the caller spelled it, and upstream resolves it against its working
    /// directory, which is <c>output\</c>.
    /// </summary>
    [Test]
    public async Task NoTypedFolderEverAppearsAndTheOutputRootStaysFlat()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools["browser_take_screenshot"] = new FakeToolBehaviour { WritesArtifactBytes = 8 });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var expected = string.Join(
            ", ",
            new[]
            {
                SessionLayout.DownloadsFolderName,
                SessionLayout.OutputFolderName,
                SessionLayout.ProfileFolderName,
                SessionLayout.TemporaryFolderName,
            }.Order(StringComparer.Ordinal));

        await Assert.That(DirectoriesUnder(rig.Session!)).IsEqualTo(expected);

        _ = await ScreenshotAsync(rig, "login.png");

        // Still four, and the file is at the top of the output folder under the name the caller
        // chose.
        await Assert.That(DirectoriesUnder(rig.Session!)).IsEqualTo(expected);

        await Assert.That(File.Exists(Path.Combine(rig.Session!, SessionLayout.OutputFolderName, "login.png"))).IsTrue();

        // BrowserAI keeps no index of the files.
        await Assert.That(File.Exists(Path.Combine(rig.Session!, "session.json"))).IsFalse();

        // The lock, the store, and the two WAL files that SQLite keeps beside it while a connection
        // is open. Each is named, so that any other file at the top fails this.
        await Assert.That(FilesAtTheRootOf(rig.Session!))
            .IsEqualTo(string.Join(
                ", ",
                new[]
                {
                    SessionLayout.DataFileName,
                    SessionLayout.DataFileName + "-shm",
                    SessionLayout.DataFileName + "-wal",
                    SessionLayout.LockFileName,
                }.Order(StringComparer.Ordinal)));
    }

    /// <summary>
    /// This is a loss, held so that it is known: upstream's <c>writeFile</c> truncates, and
    /// BrowserAI does not touch names. The <c>init</c> answer says that a reused name is
    /// overwritten.
    /// </summary>
    [Test]
    public async Task ASecondFileWithTheSameNameOverwritesTheFirstAndNothingSuffixesIt()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools["browser_take_screenshot"] = new FakeToolBehaviour
            {
                WritesArtifactContent = Encoding.UTF8.GetBytes("the first screenshot"),
            });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        _ = await ScreenshotAsync(rig, "login.png");

        sessions.SessionChildren[0].Tools["browser_take_screenshot"] = new FakeToolBehaviour
        {
            WritesArtifactContent = Encoding.UTF8.GetBytes("the second"),
        };

        _ = await ScreenshotAsync(rig, "login.png");

        var output = Path.Combine(rig.Session!, SessionLayout.OutputFolderName);

        // One file, and it is the second one's bytes.
        await Assert.That(Directory.EnumerateFiles(output, "login*").Count()).IsEqualTo(1);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(output, "login.png"))).IsEqualTo("the second");

        await Assert.That(File.Exists(Path.Combine(output, "login-2.png"))).IsFalse();

        // The caller is told so at `init`.
        var opened = TextOf(await InitAsync(rig, Path.Combine(sessions.Root, "told-about-overwriting")));

        await Assert.That(opened).Contains("OVERWRITTEN");
    }

    [Test]
    public async Task NothingBrowserAiGeneratesCanTurnEvictionOn()
    {
        // Upstream's `_enforceOutputBudget()` runs on every tool answer and deletes the oldest
        // files of the whole output folder, downloads included. It stays off as long as nobody sets
        // a maximum. This holds the config, and `ChildEnvironmentTests` the environment.
        var config = BrowserConfiguration.ForSession(
            SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), "eviction-check")),
            headed: false,
            SessionManager.DefaultBrowser,
            transcript: false,
            RunOptions.Default);

        await Assert.That(config.Opinions.Any(opinion => opinion.Path.Contains("outputMaxSize", StringComparison.OrdinalIgnoreCase))).IsFalse();
        await Assert.That(Encoding.UTF8.GetString(config.Json)).DoesNotContain("outputMaxSize");
    }

    [Test]
    public async Task TheChildsWorkingDirectoryIsTheOutputRoot()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // Upstream refuses a `filename` that resolves outside its working directory and
        // `outputDir`. BrowserAI sets both to this folder and has no check of its own, so the
        // containment rests on this and on `allowUnrestrictedFileAccess: false`.
        await Assert.That(sessions.Launches).IsNotEmpty();

        foreach (var launch in sessions.Launches)
        {
            await Assert.That(launch.WorkingDirectory)
                .IsEqualTo(Path.Combine(Path.GetDirectoryName(launch.WorkingDirectory!)!, SessionLayout.OutputFolderName));
        }
    }

    [Test]
    public async Task TheSiblingSessionsLineCoversOnlyTheRootInPlay()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var left = Path.Combine(sessions.Root, "project-left");
        var right = Path.Combine(sessions.Root, "project-right");

        _ = await InitAsync(rig, Path.Combine(left, "alpha"));
        var second = TextOf(await InitAsync(rig, Path.Combine(right, "gamma")));
        var third = TextOf(await InitAsync(rig, Path.Combine(left, "beta")));

        // BrowserAI serves every project on the PC, so a line about all of them would pull other
        // projects into this one. Neither root's line knows the other, and neither reaches up to
        // the rig's own session a level above.
        await Assert.That(second).Contains("other sessions under " + right + ": 0");
        await Assert.That(second).DoesNotContain("alpha");
        await Assert.That(second).DoesNotContain("rig-session");

        await Assert.That(third).Contains("other sessions under " + left + ": 1 -- alpha");
        await Assert.That(third).DoesNotContain("gamma");
        await Assert.That(third).DoesNotContain("rig-session");
    }

    private static string DirectoriesUnder(string session) =>
        string.Join(
            ", ",
            Directory.EnumerateDirectories(session, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(session, path))
                .Order(StringComparer.Ordinal));

    private static string FilesAtTheRootOf(string session) =>
        string.Join(
            ", ",
            Directory.EnumerateFiles(session).Select(Path.GetFileName).Order(StringComparer.Ordinal));

    private static async Task<JsonObject> ScreenshotAsync(McpTestHarness rig, string filename) =>
        await CallAsync(rig, "browser_take_screenshot", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = rig.Session!,
            [SessionToolSurface.WhyParameter] = "the suite exercising this call",
            ["filename"] = filename,
        });

    private static async Task<JsonObject> InitAsync(McpTestHarness rig, string directory) =>
        await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "one of several sessions under one root",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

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
