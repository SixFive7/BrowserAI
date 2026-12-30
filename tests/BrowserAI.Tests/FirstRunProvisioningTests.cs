// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The first run: an empty browsers folder, a real install, and the same child navigating
/// afterwards.
/// </summary>
/// <remarks>
/// <para>
/// This is the only test that downloads. Every other provisioning test uses a double, which cannot
/// say whether upstream's installer works, the mirror answers, the pinned revision resolves and the
/// marker lands where BrowserAI looks. It goes through the published binary, because it is about
/// what a caller sees: <c>init</c> answers at once, and a browser call waits for the download.
/// </para>
/// <para>
/// It downloads at most once an hour, so that a day of runs does not hammer Playwright's servers.
/// <see cref="FirstRunCache"/> keeps the tree of the last download,
/// <see cref="FirstRunCache.PlanAsync"/> decides, and <see cref="FirstRunCache.Record"/> puts the
/// decision in the coverage block. A release run always downloads.
/// </para>
/// <para>
/// A cached run proves everything BrowserAI does with the result, through the path of a process
/// that lost the machine-wide provisioning mutex. It does not prove that the CDN is up, that the
/// revision resolves, or that <c>install-browser --no-shell</c> leaves the headless shell out.
/// </para>
/// </remarks>
internal sealed class FirstRunProvisioningTests
{
    /// <summary>
    /// How long the whole first run gets, and the call that waits for it. At 1 Mbps the download takes 27 minutes, and a deadline
    /// that fires on a slow link would look like a defect.
    /// </summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(45);

    [Test]
    public async Task TheWaitForTheMarkerEndsWhenTheLogReportsAFailedInstall()
    {
        using var root = await ScratchDirectory.CreateAsync("first-run-failed-wait");

        var logs = Directory.CreateDirectory(Path.Combine(root.Path, "logs"));
        var never = Path.Combine(root.Path, "browsers", "chromium-0");

        await Assert.That(await ProvisioningFailureInAsync(root.Path)).IsNull();

        // The shape of a real log record, with its category and event id.
        await File.WriteAllTextAsync(
            Path.Combine(logs.FullName, "browserai-20261008-000.log"),
            "2026-10-08T15:48:40.2443340Z  made=2026-10-08T15:48:40.2442817Z  ERROR  pid=1@2  BrowserAI.Runtime.BrowserProvisioner[64]  The installer for chromium exited 1 without completing.\n");

        var failure = await ProvisioningFailureInAsync(root.Path);

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure!).Contains("BrowserProvisioner[64]");

        var (landed, reported) = await WaitForMarkerAsync(never, TestDefaults.InProcessHang, () => ProvisioningFailureInAsync(root.Path));

        await Assert.That(landed).IsFalse();
        await Assert.That(reported).IsEqualTo(failure);
    }

    [Test]
    [Property("Ring", "Browser")]
    public async Task AnEmptyBrowsersRootIsProvisionedAndTheSameChildThenNavigates()
    {
        // It makes its own browser, so it asks for none that is there.
        SuiteRings.HoldABrowser();

        await SuiteEnvironment.RequirePublishedSliceAsync();

        // Decided before anything starts, because it decides what has to be held before BrowserAI's
        // first init.
        var plan = await FirstRunCache.PlanAsync();

        using var scratch = await ScratchDirectory.CreateAsync("first-run");

        // Inside the user's profile, because BrowserAI refuses to start with an app root outside it
        // (`Hosting.InstallRootScope`). The app root is new, so nothing was ever installed there.
        // The session folder stays in the repository's scratch.
        using var appRootScratch = await ScratchDirectory.CreateUnderProfileAsync("first-run");

        var appRoot = Path.Combine(appRootScratch.Path, "app-root");
        var browsers = Path.Combine(appRoot, "browsers");
        var session = Path.Combine(scratch.Path, "first-run-session");

        _ = Directory.CreateDirectory(appRoot);

        await Assert.That(Directory.Exists(browsers)).IsFalse();

        // On a cached run this test takes the machine-wide provisioning mutex first. BrowserAI then
        // finds it held, starts no download of its own, and watches for the marker that the holder
        // will write.
        await using var elsewhere = plan.Source is FirstRunSource.Cache
            ? await ProvisioningClaim.TakeAsync(browsers, SessionManager.DefaultBrowser)
            : null;

        if (elsewhere is not null)
        {
            // If the claim failed in silence, BrowserAI would download while the run says that it
            // read a cache.
            await Assert.That(elsewhere.Held).IsTrue();
        }

        // The harness hands the data root on to the background it starts beside the relay.
        var environment = PublishedSlice.InheritedEnvironment();

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            [.. PublishedSlice.Mcp, BrowserAiPaths.DataRootArgument, appRoot],
            scratch.Path,
            environment,
            perCall: Patience);

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var startedUtc = DateTimeOffset.UtcNow;

        // For the coverage block only; nothing is asserted on it.
        var clock = Stopwatch.StartNew();

        var init = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the first-run session, created before any browser exists",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // The word proves that init did not wait: after the download it would be `ready`.
        await Assert.That((bool?)init["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(init)).Contains("browserProvisioning: provisioning");

        // What needs no browser keeps working meanwhile.
        var listed = await CallAsync(client, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = scratch.Path,
        });

        await Assert.That((bool?)listed["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(listed)).Contains(session);

        // A browser call waits for the download. It is sent before the browser exists and not
        // awaited yet.
        var navigating = CallAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite exercising this call",
        });

        // On a cached run the tree arrives here, markers last, as a real install's would. On a CDN
        // run upstream's installer is already downloading.
        if (plan.Entry is { } cached)
        {
            await FirstRunCache.SeedIntoAsync(browsers, cached);
        }

        // The marker that upstream writes last, in the folder that the payload's browsers.json
        // names.
        var installed = Path.Combine(browsers, $"chromium-{BrowserAiPaths.ChromiumRevision}");

        // The wait reads BrowserAI's log too, so that an install that failed ends it at once and
        // not after 45 minutes.
        var (landed, failure) = await WaitForMarkerAsync(installed, Patience, () => ProvisioningFailureInAsync(appRoot));

        await Assert.That(landed).IsTrue().Because(failure ?? "the marker did not land within the patience, and BrowserAI's log reported no failure");

        // The same session and the same child, without a restart: the call that was made before
        // there was a browser now runs. After 45 seconds its answer so far is `still_running`, which
        // says what it waits for, and the client fetches the result with the value in it.
        var navigate = await navigating;

        // Only while it downloads by itself does BrowserAI set a size against what it has. A fast
        // download is being unpacked by then, and a cached tree is brought by somebody else.
        string[] saysHowFarItIs =
        [
            BrowserProvisioner.DownloadSizeFor(SessionManager.DefaultBrowser),
            plan.Source is FirstRunSource.Cdn ? "the download has landed and is being unpacked" : "another BrowserAI process is installing",
        ];

        foreach (var still in client.StillRunningAnswers)
        {
            if ((string?)JsonNode.Parse(TextOf(still["result"]!.AsObject()))!["waitingFor"] is { } waitsFor)
            {
                await Assert.That(saysHowFarItIs.Any(words => waitsFor.Contains(words, StringComparison.Ordinal))).IsTrue().Because(waitsFor);
            }
        }

        await Assert.That((bool?)navigate["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(navigate)).Contains("Page URL: data:text/html");

        // ffmpeg gets its own wait: upstream installs one component at a time, and Chromium's
        // marker lands when ffmpeg's download begins. The headless shell stands before ffmpeg in
        // browsers.json, so one that was coming would be there by now. A cached run keeps that
        // order, because every byte is copied before the first marker.
        var ffmpeg = await WaitForAnyMarkerAsync(browsers, "ffmpeg-*", Patience);

        await Assert.That(ffmpeg).IsNotNull();

        // The session is open, so a reinstall is refused. It is asked for here and nowhere else over the published program,
        // because a session can close before the call arrives, and these are browsers that nobody else uses.
        var reinstall = await CallAsync(client, SessionToolSurface.ReinstallBrowser, new JsonObject
        {
            ["browser"] = SessionManager.DefaultBrowser,
        });

        await Assert.That((bool?)reinstall["isError"]).IsTrue();
        await Assert.That(TextOf(reinstall)).Contains(session);
        await Assert.That(TextOf(reinstall)).Contains("no force option");

        // What landed is what the payload pins, without the headless shell.
        await Assert.That(File.Exists(Path.Combine(installed, "chrome-win64", "chrome.exe"))).IsTrue();
        await Assert.That(Directory.EnumerateDirectories(browsers, "chromium_headless_shell-*").Any()).IsFalse();

        _ = await client.CloseAndWaitForExitAsync(TestDefaults.ProcessHang);

        // The close ends the relay. The background keeps the session, whose browser runs from this
        // tree, until the client's job closes.
        await client.DisposeAsync();

        // Only a run that downloaded publishes, once nothing holds a file in the tree. A cached run
        // touches nothing: the hour counts from the download, and a cache that is refreshed by use
        // would never expire.
        var note = plan.Source is FirstRunSource.Cdn
            ? await FirstRunCache.PublishAsync(browsers, startedUtc, FirstRunCache.Root)
            : "The cached tree is untouched, so its hour still runs from the download that produced it.";

        FirstRunCache.Record(plan, clock.Elapsed, note);
    }

    /// <summary>
    /// Waits for any folder that matches <paramref name="pattern"/> to carry the marker upstream
    /// writes last, and returns that folder. The folder alone says nothing: it exists from the
    /// moment its archive starts to unpack.
    /// </summary>
    private static async Task<string?> WaitForAnyMarkerAsync(string root, string pattern, TimeSpan patience)
    {
        var waited = Stopwatch.StartNew();

        while (waited.Elapsed < patience)
        {
            var landed = Directory.Exists(root)
                ? Directory.EnumerateDirectories(root, pattern)
                    .FirstOrDefault(directory => File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker)))
                : null;

            if (landed is not null)
            {
                return landed;
            }

            await Task.Delay(250);
        }

        return null;
    }

    /// <summary>
    /// Waits for the marker in one folder, or for BrowserAI to report that the install failed.
    /// </summary>
    internal static async Task<(bool Landed, string? Failure)> WaitForMarkerAsync(string directory, TimeSpan patience, Func<Task<string?>> failed)
    {
        var marker = Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker);
        var waited = Stopwatch.StartNew();

        while (waited.Elapsed < patience)
        {
            if (File.Exists(marker))
            {
                return (true, null);
            }

            if (await failed() is { } failure)
            {
                return (false, failure);
            }

            await Task.Delay(250);
        }

        return (false, null);
    }

    /// <summary>
    /// The first record in an app root's logs that says provisioning gave up. The log is opened
    /// with full sharing, because the process that writes it holds it open.
    /// </summary>
    internal static async Task<string?> ProvisioningFailureInAsync(string appRoot)
    {
        var logs = Path.Combine(appRoot, "logs");

        if (!Directory.Exists(logs))
        {
            return null;
        }

        foreach (var log in Directory.EnumerateFiles(logs, "*.log"))
        {
            string text;

            try
            {
                await using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
                using var reader = new StreamReader(stream);
                text = await reader.ReadToEndAsync();
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var line in text.Split('\n'))
            {
                if (ProvisioningFailureEvents.Any(name => line.Contains(name, StringComparison.Ordinal)))
                {
                    return line.TrimEnd('\r');
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The provisioner's records of an install that gave up: 64, the installer exited without
    /// completing; 65, a time limit fired; 70, provisioning failed.
    /// </summary>
    private static readonly string[] ProvisioningFailureEvents =
    [
        "BrowserAI.Runtime.BrowserProvisioner[64]",
        "BrowserAI.Runtime.BrowserProvisioner[65]",
        "BrowserAI.Runtime.BrowserProvisioner[70]",
    ];
}
