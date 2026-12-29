// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Firefox as a browser a caller asks for: the front door, the download sizes a refusal quotes, and
/// the family argument of <c>browserai_reinstall_browser</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="FirefoxTests"/> proves the locking and starts the child itself, so nothing there goes
/// through <c>browserai_init</c>.
/// </para>
/// <para>
/// The end-to-end test checks by full image path that the browser is Firefox, because a session
/// that ran Chromium would pass everything else. Never by image name: the user's own Firefox may be
/// running too.
/// </para>
/// <para>
/// Not in the <c>stray-sweep</c> group: it runs no sweep, and its Firefox is a grandchild of the
/// test host, which the machine-wide reading in <see cref="FirefoxTests"/> does not count.
/// </para>
/// </remarks>
internal sealed partial class FirefoxSessionTests
{
    private static readonly string[] RequiredOnReinstall = ["browser"];

    /// <summary>A PNG's eight-byte signature, so a truncated screenshot cannot pass for one.</summary>
    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// How long a profile that Firefox is done with gets to become deletable. A hang detector: how
    /// long it really takes does not matter.
    /// </summary>
    private static readonly TimeSpan TeardownPatience = TestDefaults.ProcessHang;

    /// <summary>
    /// The file in the kept rig that holds the relay's standard error after a failure.
    /// </summary>
    private const string RelayStandardErrorFile = "relay-stderr.txt";

    /// <summary>
    /// The file in the kept rig that holds the background's standard error after a failure.
    /// </summary>
    private const string BackgroundStandardErrorFile = "background-stderr.txt";

    /// <summary>
    /// The file in the kept rig that holds the background's lines of the shared log. The session's
    /// own lines are among them, because the tests open it with <c>debug</c> on.
    /// </summary>
    private const string BackgroundLogFile = "background-log.txt";

    /// <summary>
    /// The whole way against a real Firefox: create, navigate, take an artifact, destroy.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Destroy does not promise that the folder is gone: Windows does not unlink a file that a
    /// browser still maps, and the release comes some time after the process ends. It promises that
    /// its answer and the disk agree, so that is what is checked, and then that whatever stayed is
    /// released in the end. Checking only the second would pass a destroy that did nothing, because
    /// the test's own loop would remove the folder.
    /// </para>
    /// <para>
    /// A failure quotes the answers and keeps the scratch folder under
    /// <see cref="KeptOnRed.Root"/>, with what the relay and the background wrote to standard
    /// error.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AFirefoxSessionRunsFromInitThroughAnArtifactToDestroy()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();

        using var scratch = await ScratchDirectory.CreateAsync("firefox-front-door");

        // This client's job contains the processes: when an assertion throws, closing the job ends
        // the browser.
        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        try
        {
            await FromInitThroughAnArtifactToDestroyAsync(client, Path.Combine(scratch.Path, "firefox-session"));
        }
        catch (Exception failure)
        {
            throw await KeepTheRigAsync(client, scratch.Path, failure);
        }
    }

    /// <summary>
    /// The steps of the test, against a client whose job holds the session's processes.
    /// </summary>
    private static async Task FromInitThroughAnArtifactToDestroyAsync(RawStdioClient client, string session)
    {
        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var created = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the first session anybody ever asked Firefox for",
            ["debug"] = true,
            ["browser"] = ProvisionedBrowsers.Firefox,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)created["isError"]).IsNotEqualTo(true).Because(TextOf(created));
        await Assert.That(TextOf(created)).Contains(ProvisionedBrowsers.Firefox);

        // Read from disk and not from the answer, because a resume takes the family from this
        // record.
        var record = await SessionLock.ReadRecordAsync(SessionPath.For(session));

        await Assert.That(record).IsNotNull();
        await Assert.That(record!.Browser).IsEqualTo(ProvisionedBrowsers.Firefox);

        var navigated = await CallAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite exercising this call",
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

        // Which browser really came up: only processes in this client's job, and by full image
        // path, so that neither another test's browser nor the user's own Firefox can answer for
        // it.
        var inTheJob = client.JobProcessIds().ToHashSet();
        var browsers = BrowserProcesses.RunningFrom(BrowserAiPaths.BrowsersDirectory)
            .Where(process => inTheJob.Contains(process.ProcessId))
            .ToList();

        await Assert.That(browsers.Count).IsGreaterThan(0);

        var wrongFamily = browsers
            .Where(process => !string.Equals(process.ImagePath, BrowserAiPaths.FirefoxExecutable, StringComparison.OrdinalIgnoreCase))
            .Select(process => process.ImagePath);

        await Assert.That(string.Join(Environment.NewLine, wrongFamily)).IsEmpty();

        // The profile is Firefox's own: `parent.lock` is the file the preflight opens.
        await Assert.That(File.Exists(FirefoxProfile.LockFileIn(Path.Combine(session, SessionLayout.ProfileFolderName)))).IsTrue();

        // Without `filename`, upstream returns the image in the answer as well as writing it.
        // Upstream gives a screenshot 5 seconds, which a busy machine can use up, so its own
        // timeout is asked again and any other answer counts.
        var asked = await AskedAgain.WhileUpstreamsTimeRunsOutAsync("browser_take_screenshot", () => client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_take_screenshot",
            ["arguments"] = new JsonObject { [SessionToolSurface.SessionParameter] = session, [SessionToolSurface.WhyParameter] = "the suite exercising this call" },
        }));
        var screenshot = asked.Envelope;

        await Assert.That((bool?)screenshot["result"]?["isError"]).IsNotEqualTo(true).Because(asked.Said);

        var artifact = SliceRun.ArtifactPathIn(screenshot, Path.Combine(session, SessionLayout.OutputFolderName));

        await Assert.That(artifact).IsNotEmpty();
        await Assert.That(artifact.StartsWith(session, StringComparison.OrdinalIgnoreCase)).IsTrue();
        await Assert.That(File.Exists(artifact)).IsTrue();

        // A PNG and not only a file: an empty or cut screenshot exists as well.
        var bytes = await File.ReadAllBytesAsync(artifact);

        await Assert.That(bytes.Length).IsGreaterThan(8);
        await Assert.That(bytes[..8]).IsEquivalentTo(PngSignature);

        var destroyed = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["why"] = "the suite exercising this call",
            ["directory"] = session,
        });

        // The answer, its flag and the disk must agree, in both directions. `isError` is not
        // checked on its own: a browser that is slow to let go of its profile makes it true, and
        // that is a correct answer.
        await DestroyAnswer.AccountsForWhatItLeftAsync(TextOf(destroyed), (bool?)destroyed["isError"], session);

        // Whatever stayed is released in the end, so nothing stays on the caller's disk for good.
        var neverReleased = await ScratchDirectory.RemoveTreeWhenReleasedAsync(session, TeardownPatience);

        await Assert.That(string.Join(Environment.NewLine, neverReleased)).IsEmpty();
    }

    /// <summary>
    /// Every process of the session's Firefox is suspended while the screenshot is asked for, so
    /// upstream's own timeout of 5 seconds answers on every run. That holds
    /// <see cref="AskedAgain.IsUpstreamsActionTimeout"/> to upstream's text.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AFirefoxScreenshotThatOutlastsUpstreamsActionTimeoutIsAnsweredWithItAndTheNextIsWhole()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();

        using var scratch = await ScratchDirectory.CreateAsync("firefox-shot-timeout");

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        try
        {
            await TimedOutThenWholeAsync(client, Path.Combine(scratch.Path, "firefox-session"));
        }
        catch (Exception failure)
        {
            throw await KeepTheRigAsync(client, scratch.Path, failure, "firefox-shot-timeout");
        }
    }

    /// <summary>
    /// The steps of the timeout test: a session, a page, a screenshot with the browser suspended,
    /// and one with it running again.
    /// </summary>
    private static async Task TimedOutThenWholeAsync(RawStdioClient client, string session)
    {
        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var created = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite's Firefox session whose screenshot meets a browser that does not run",
            ["debug"] = true,
            ["browser"] = ProvisionedBrowsers.Firefox,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)created["isError"]).IsNotEqualTo(true).Because(TextOf(created));

        var navigated = await CallAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite exercising this call",
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

        var screenshot = new JsonObject
        {
            ["name"] = "browser_take_screenshot",
            ["arguments"] = new JsonObject { [SessionToolSurface.SessionParameter] = session, [SessionToolSurface.WhyParameter] = "the suite exercising this call" },
        };

        // Suspended until the answer comes, which is upstream's own timeout or else the client's
        // hang detector.
        var asked = Stopwatch.StartNew();
        JsonObject timedOut;

        using (var held = SuspendedBrowser.Of(client.JobProcessIds, BrowserAiPaths.FirefoxExecutable))
        {
            await Assert.That(held.Count).IsGreaterThan(0).Because("the session's Firefox should be up, in the client's own job");

            timedOut = await client.EnvelopeAsync("tools/call", screenshot.DeepClone());
        }

        var heldFor = asked.Elapsed;

        await (TestContext.Current?.OutputWriter.WriteLineAsync($"browser_take_screenshot with the browser held answered in {heldFor.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms") ?? Task.CompletedTask);

        await Assert.That(AskedAgain.IsUpstreamsActionTimeout(timedOut)).IsTrue()
            .Because($"a screenshot of a browser that does not run should be answered with upstream's own action timeout, which the front-door arm asks again after; it was {AskedAgain.SaidIn(timedOut, heldFor)}");

        // Asked for again with the browser running: whole.
        var again = Stopwatch.StartNew();
        var whole = await client.EnvelopeAsync("tools/call", screenshot.DeepClone());
        var tookAgain = again.Elapsed;

        await Assert.That((bool?)whole["result"]?["isError"]).IsNotEqualTo(true).Because(AskedAgain.SaidIn(whole, tookAgain));

        var artifact = SliceRun.ArtifactPathIn(whole, Path.Combine(session, SessionLayout.OutputFolderName));

        await Assert.That(File.Exists(artifact)).IsTrue();

        var bytes = await File.ReadAllBytesAsync(artifact);

        await Assert.That(bytes.Length).IsGreaterThan(8);
        await Assert.That(bytes[..8]).IsEquivalentTo(PngSignature);

        var destroyed = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["why"] = "the suite exercising this call",
            ["directory"] = session,
        });

        await DestroyAnswer.AccountsForWhatItLeftAsync(TextOf(destroyed), (bool?)destroyed["isError"], session);

        var neverReleased = await ScratchDirectory.RemoveTreeWhenReleasedAsync(session, TeardownPatience);

        await Assert.That(string.Join(Environment.NewLine, neverReleased)).IsEmpty();
    }

    /// <summary>
    /// Ends the test's processes, writes what the relay and the background said on standard error
    /// into the scratch folder, and keeps that folder.
    /// </summary>
    /// <remarks>
    /// The client is disposed first. That closes its job, so the browser lets go of the session
    /// folder before it is moved, and both standard error pipes reach their end. A second disposal
    /// does nothing.
    /// </remarks>
    private static async Task<Exception> KeepTheRigAsync(RawStdioClient client, string rig, Exception failure, string arm = "firefox-front-door")
    {
        // Before the disposal: the shared log names a process by its pid and its creation
        // time, and both are asked of the process.
        var background = client.BackgroundProcessId!.Value;
        var created = ProcessIdentity.CreationTimeOf(background);

        await client.DisposeAsync();

        await File.WriteAllTextAsync(Path.Combine(rig, RelayStandardErrorFile), await client.DrainedStandardErrorAsync());
        await File.WriteAllTextAsync(Path.Combine(rig, BackgroundStandardErrorFile), await client.DrainedBackgroundStandardErrorAsync());
        await File.WriteAllTextAsync(Path.Combine(rig, BackgroundLogFile), await ProcessLogRecords.SinceItsCreationAsync(background, created));

        return await KeptOnRed.KeepAsync(rig, failure, arm);
    }

    /// <summary>
    /// A refusal quotes the size as a measurement, so a family without one would quote another
    /// browser's number.
    /// </summary>
    [Test]
    public async Task EveryFamilyThisBuildProvisionsHasAMeasuredDownloadSize()
    {
        var unmeasured = ProvisionedBrowsers.Families
            .Where(family => !BrowserProvisioner.FirstRunDownloadSizes.ContainsKey(family))
            .ToList();

        await Assert.That(string.Join(", ", unmeasured))
            .IsEmpty()
            .Because("a family with no measured download size quotes another browser's number in the refusal a caller reads. Measure it as internals/facts/playwright-files.md says, and never estimate it.");

        // The other direction: a figure for a family that is not provisioned.
        var orphaned = BrowserProvisioner.FirstRunDownloadSizes.Keys
            .Where(family => !ProvisionedBrowsers.Families.Contains(family, StringComparer.OrdinalIgnoreCase))
            .ToList();

        await Assert.That(string.Join(", ", orphaned)).IsEmpty();

        // Not vacuous: an empty list would pass both checks above.
        await Assert.That(ProvisionedBrowsers.Families.Count).IsEqualTo(2);

        // And the two differ: a copied figure would pass every check above.
        await Assert.That(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Firefox))
            .IsNotEqualTo(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Chromium));
    }

    /// <summary>
    /// The reinstall tool also takes <c>shared</c>, which is ffmpeg and winldd and no browser. The
    /// two lists must differ, because <c>browserai_init</c> must never offer it.
    /// </summary>
    [Test]
    public async Task TheAdvertisedSurfaceOffersBothFamiliesAndMakesReinstallNameOne()
    {
        // Read from the rewrite, because that is what a model receives.
        var rewritten = SessionToolSurface.Rewrite([], RepositoryVerdicts.Committed);
        var authored = (rewritten["tools"]?.AsArray() ?? [])
            .ToDictionary(tool => (string)tool!["name"]!, tool => tool!.AsObject(), StringComparer.Ordinal);

        var init = authored[SessionToolSurface.Init]["inputSchema"]!["properties"]!["browser"]!;
        var offered = init["enum"]!.AsArray().Select(value => (string)value!).ToList();

        await Assert.That(offered).IsEquivalentTo(ProvisionedBrowsers.Families);

        var reinstall = authored[SessionToolSurface.ReinstallBrowser]["inputSchema"]!;
        var required = reinstall["required"]!.AsArray().Select(value => (string)value!).ToList();

        await Assert.That(required).IsEquivalentTo(RequiredOnReinstall);
        await Assert.That(reinstall["properties"]!["browser"]!["enum"]!.AsArray().Select(value => (string)value!))
            .IsEquivalentTo(ProvisionedBrowsers.ReinstallTargets);

        await Assert.That(offered).DoesNotContain(ProvisionedBrowsers.Shared);
        await Assert.That(ProvisionedBrowsers.ReinstallTargets.Count).IsEqualTo(ProvisionedBrowsers.Families.Count + 1);
    }

    [Test]
    public async Task InitRefusesAFamilyThisBuildDoesNotProvisionAndNamesTheOnesItDoes()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var refused = await CallAsync(rig.Client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = Path.Combine(sessions.Root, "webkit-please"),
            ["purpose"] = "a browser nobody provisions",
            ["browser"] = "webkit",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();

        var text = TextOf(refused);

        foreach (var family in ProvisionedBrowsers.Families)
        {
            await Assert.That(text).Contains(family);
        }

        await Assert.That(text).Contains("Nothing was changed");

        // Case is normalised and not refused: the record holds the canonical spelling.
        var created = await CallAsync(rig.Client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = Path.Combine(sessions.Root, "shouty"),
            ["purpose"] = "a family named in the wrong case",
            ["browser"] = "ChRoMiUm",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)created["isError"]).IsFalse();

        var record = await SessionLock.ReadRecordAsync(SessionPath.For(Path.Combine(sessions.Root, "shouty")));

        await Assert.That(record!.Browser).IsEqualTo(ProvisionedBrowsers.Chromium);
    }

    /// <summary>
    /// A default here would delete and download a healthy browser and report success, while the
    /// broken one stays broken.
    /// </summary>
    [Test]
    public async Task ReinstallRefusesACallThatNamesNoFamily()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var refused = await CallAsync(rig.Client, SessionToolSurface.ReinstallBrowser, []);

        await Assert.That((bool?)refused["isError"]).IsTrue();

        var text = TextOf(refused);

        await Assert.That(text).Contains("browser");

        // And nothing was deleted: this is the rig's own seeded Chromium.
        await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    [Test]
    public async Task ReinstallRefusesAFamilyThisBuildDoesNotProvision()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var refused = await CallAsync(rig.Client, SessionToolSurface.ReinstallBrowser, new JsonObject
        {
            ["browser"] = "webkit",
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains("webkit");
        await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    private static async Task<JsonObject> CallAsync(RawStdioClient client, string tool, JsonObject arguments) =>
        await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static async Task<JsonObject> CallAsync(RawPipeClient client, string tool, JsonObject arguments) =>
        await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static string TextOf(JsonObject answer) =>
        string.Join(
            "\n",
            (answer["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));
}
