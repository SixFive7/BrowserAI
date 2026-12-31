// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The first download of a browser: <c>init</c> does not wait for it, a browser call does and then
/// runs on the same child, and what happens when it stalls, fails or is shared with another process.
/// </summary>
/// <remarks>
/// The installer is a double here. <see cref="FirstRunProvisioningTests"/> downloads for real through
/// the published program, and what a waiting caller is told is in <see cref="DownloadWaitTests"/>.
/// </remarks>
internal sealed partial class ProvisioningTests
{
    /// <summary>What every sentence about a browser on its way ends with.</summary>
    private const string OneThatIsCalledNowWaits = "Use the browser tools as usual: one that is called now waits until the browser is there and then runs.";

    /// <summary>Nearly every test here reads from the payload which browsers there are, so each of them asks for it.</summary>
    [Before(Test)]
    public async Task AskForThePayloadAsync() => await SuiteEnvironment.RequireRepositoryPayloadAsync();

    /// <summary><c>init</c> answers while the install still runs, with the state <c>provisioning</c>.</summary>
    [Test]
    public async Task InitReturnsImmediatelyAndSaysTheBrowserIsDownloading()
    {
        // Never released, so the install certainly still runs when the assertions are made. A slow
        // install in its place would make this a race against a clock, and it could pass because the
        // install had finished.
        var stillDownloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            installer: (browser, root) => FakeInstaller.SucceedingWhenReleased(
                Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName),
                stillDownloading.Task));

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var answer = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "downloading"));

        await Assert.That((bool?)answer["isError"]).IsFalse();

        await Assert.That(TextOf(answer)).Contains("browserProvisioning: provisioning");

        // The state word alone does not tell a model what to do, so the sentence beside it does.
        await Assert.That(TextOf(answer)).Contains("is being downloaded into");
        await Assert.That(TextOf(answer)).Contains(OneThatIsCalledNowWaits);
        await Assert.That(TextOf(answer)).DoesNotContain("call the same tool again");
    }

    [Test]
    public async Task TheSameChildNavigatesOnceTheInstallLandsWithNoRestart()
    {
        // The install lands when the test says so. With a duration, a fast PC finishes it before the first
        // call arrives, and nothing waited.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            Answering,
            installer: (browser, root) => FakeInstaller.SucceedingWhenReleased(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), release.Task),
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        var directory = Init(sessions, "recovers-in-session")["directory"]!.GetValue<string>();

        _ = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "recovers-in-session"));

        var childrenAfterInit = sessions.SessionChildren.Count;
        var waiting = CallAsync(rig, "browser_navigate", Navigate(directory));

        // Nothing is restarted and no tool is called: the call that was already made runs.
        release.SetResult();

        var accepted = await waiting;

        await Assert.That((bool?)accepted["isError"]).IsNotEqualTo(true);

        // "It works afterwards" is also true of a design that replaces the child, which would lose the
        // session's browser state. So no child was added, and one call reached one of them.
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(childrenAfterInit);
        await Assert.That(sessions.SessionChildren.Sum(child => child.MethodsReceived.Count(method => method is "tools/call"))).IsEqualTo(1);
    }

    [Test]
    public async Task AnInstallerThatExitsCleanWithoutTheMarkerIsAFailureAndLeavesNothingBehind()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-no-marker");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.ExitingCleanWithoutTheMarker(directory)),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        // Exit code 0 and a folder full of files is no install. Upstream does not check this at a launch,
        // so such a tree fails with `spawn EFTYPE` for ever and is never downloaded again.
        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains(BrowsersManifest.InstallationCompleteMarker);

        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    /// <summary>
    /// The whole error line of an installer that fails is in BrowserAI's log and in the answer, however
    /// long the stack after it.
    /// </summary>
    /// <remarks>
    /// Node prints the error first and a stack with two long paths per frame after it, so the last
    /// 800 characters alone hold no error.
    /// </remarks>
    [Test]
    public async Task AFailedInstallRecordsTheInstallersWholeErrorLine()
    {
        using var records = new CapturingLoggerProvider();
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(records));
        using var scratch = await ScratchDirectory.CreateAsync("provision-error-line");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var payload = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch\real-install-0123456789abcdef0123456789abcdef\current\payload";
        var bundle = payload + @"\mcp\node_modules\playwright-core\lib\coreBundle.js";
        var utils = payload + @"\mcp\node_modules\playwright-core\lib\utilsBundle.js";
        var dirlock = Path.Combine(root, "__dirlock");
        var error = $"Error: ENOENT: no such file or directory, stat '{dirlock}' Path: {dirlock}";
        var stack = string.Join(
            "\n",
            $"    at Object.onCompromised ({bundle}:34787:21)",
            $"    at setLockAsCompromised ({bundle}:11220:17)",
            $"    at {bundle}:11178:18",
            $"    at callback ({utils}:31971:24)",
            "    at FSReqCallback.oncomplete (node:fs:197:21)",
            string.Empty,
            "Node.js v24.21.0");
        var said = string.Join(
            "\n",
            "Downloading Chrome for Testing 155.0.8059.12 (playwright chromium v1247) from https://cdn.playwright.dev/builds/cft/155.0.8059.12/win64/chrome-win64.zip",
            $"{bundle}:34787",
            "              throw new Error(`${err.message} Path: ${lockfilePath}`);",
            "              ^",
            string.Empty,
            error,
            stack);

        // The control: what follows the error line is long enough to push it out of a tail.
        await Assert.That(said[(said.IndexOf(error, StringComparison.Ordinal) + error.Length)..].Length).IsGreaterThan(800);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Failing(directory, said)),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);

        var refused = records.Records.Where(record => record.EventId.Id is 64).ToList();

        await Assert.That(refused.Count).IsEqualTo(1);
        await Assert.That(refused[0].Message).Contains(error).Because(refused[0].Message);
        await Assert.That(status.Detail).Contains(error).Because(status.Detail);

        // The end of what it said is still there.
        await Assert.That(refused[0].Message).Contains("Node.js v24.21.0");

        // Node's line ends with no full stop, so without a line break it reads as one sentence with what
        // follows.
        await Assert.That(status.Detail).Contains($"{error}\nThe end of what it said: ").Because(status.Detail);
        await Assert.That(refused[0].Message).Contains($"{error}\nThe end of what it said: ").Because(refused[0].Message);
    }

    /// <summary>
    /// An install that cannot be started is told in the failure's own words, with no name of a .NET
    /// type: a model reads that sentence.
    /// </summary>
    [Test]
    public async Task AProvisioningThatThrowsIsToldInItsOwnWordsWithNoTypeName()
    {
        const string Said = "the suite's installer would not start";

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-throws");

        var root = Path.Combine(scratch.Path, "browsers");

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = (_, _) => throw new InvalidOperationException(Said),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).IsEqualTo($"Installing {SessionManager.DefaultBrowser} failed: {Said}").Because(status.Detail);
    }

    [Test]
    public async Task TheStallCapStopsADownloadThatNeverProgresses()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-stall-cap");

        var root = Path.Combine(scratch.Path, "browsers");
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                StallCap = TimeSpan.FromMilliseconds(200),
                Poll = TimeSpan.FromMilliseconds(20),
            })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.Hanging()),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);

        // It says what it measured and not how long it waited.
        await Assert.That(status.Detail).Contains("wrote nothing at all under");

        // Stopped and not only left alone: otherwise the download goes on with nobody to receive it.
        await Assert.That(started!.WasStopped).IsTrue();
    }

    /// <summary>How many polls the next test drives, which is almost seven days of simulated time.</summary>
    private const int UnboundedPolls = 1_000;

    /// <summary>An install that keeps writing is never stopped by the stall cap, however long it takes.</summary>
    /// <remarks>
    /// The detector judges by a clock and by the bytes under the browsers root, and both are the
    /// test's: <see cref="ProvisioningTimers.Clock"/> and
    /// <see cref="BrowserProvisioner.WeighBrowsersRoot"/>. The clock moves only when the product asks
    /// for the bytes, so no load on the PC can change the outcome.
    /// </remarks>
    [Test]
    public async Task ASlowInstallThatKeepsWritingIsNotStoppedHoweverLongItTakes()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-slow-but-working");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var clock = new ManualClock();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var cap = TimeSpan.FromMinutes(10);
        var polls = 0;
        var bytes = 0L;
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                StallCap = cap,

                // Out of the way: this test is about the stall cap, and the clock moves ten minutes a poll.
                ExtractionCap = TimeSpan.FromDays(3_650),

                // A tenth of the cap, so that one move of the clock fires the ticker ten times and no more.
                Poll = TimeSpan.FromMinutes(1),

                // Every look here is one tick short of ten minutes, and all of it has to count. The product's
                // own limit of a minute a look, meant for a PC that slept, would leave the cap nothing to judge.
                LongestLook = cap * 2,
                Clock = clock,
            })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.SucceedingWhenReleased(directory, release.Task)),

            // The clock moves here: one byte more each time, one tick short of the whole cap later.
            WeighBrowsersRoot = (_, _) =>
            {
                if (Interlocked.Increment(ref polls) == UnboundedPolls)
                {
                    // Almost seven simulated days in: let the install land.
                    _ = release.TrySetResult();
                }

                clock.Advance(cap - TimeSpan.FromTicks(ManualClock.OneTick));

                return Interlocked.Increment(ref bytes);
            },
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That(started!.WasStopped).IsFalse();

        // The control: the run really was that long. Whether the provisioner polls once more before it
        // sees the install is the scheduler's choice, so the bound is exactly what those polls give.
        await Assert.That(Volatile.Read(ref polls)).IsGreaterThanOrEqualTo(UnboundedPolls);
        await Assert.That(clock.GetElapsedTime(0)).IsGreaterThanOrEqualTo((cap - TimeSpan.FromTicks(ManualClock.OneTick)) * UnboundedPolls);
    }

    /// <summary>
    /// An install that stops writing is stopped at the first poll after ten minutes, and at no other. The program's own cap
    /// decides here: with a longer one a person would look at a download that stands still for all that time.
    /// </summary>
    [Test]
    public async Task TheStallCapFiresOnTheFirstPollAfterTheBudgetPassesWithNoBytes()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-stall-instant");

        var root = Path.Combine(scratch.Path, "browsers");
        var clock = new ManualClock();
        var cap = TimeSpan.FromMinutes(10);
        var polls = 0;
        FakeInstaller? started = null;

        // Three polls with progress first, so that the silence is a change, as with a connection that dies.
        const int Moving = 3;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                ExtractionCap = TimeSpan.FromDays(3_650),
                Poll = TimeSpan.FromMinutes(1),

                // As in the test above: a whole look counts.
                LongestLook = cap * 2,
                Clock = clock,
            })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.Hanging()),

            WeighBrowsersRoot = (_, previous) =>
            {
                var poll = Interlocked.Increment(ref polls);

                // One tick short of the cap while it works, and also at the first silent poll, at which nothing may happen
                // yet. The second silent poll is one tick past the cap, and any after that comes too late.
                clock.Advance(poll is Moving + 2
                    ? TimeSpan.FromTicks(ManualClock.OneTick * 2)
                    : cap - TimeSpan.FromTicks(ManualClock.OneTick));

                return poll <= Moving ? poll : previous;
            },
        };

        var waiting = provisioner.WaitAsync(SessionManager.DefaultBrowser);
        var waited = Stopwatch.StartNew();

        // Only a look moves the clock, and with a longer cap the provisioner would wait for its next one for ever.
        while (!waiting.IsCompleted && waited.Elapsed < TestDefaults.InProcessHang)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100));

            if (Volatile.Read(ref polls) >= Moving + 2)
            {
                clock.Advance(TimeSpan.FromMinutes(1));
            }
        }

        var status = await waiting.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains("wrote nothing at all under");
        await Assert.That(started!.WasStopped).IsTrue();

        await Assert.That(Volatile.Read(ref polls)).IsEqualTo(Moving + 2);
    }

    /// <summary>What a waiting browser call says meanwhile gives the bytes, the measured total and a rate.</summary>
    /// <remarks>
    /// The installer writes a known number of bytes and then holds. The rate itself is not asserted: it
    /// is the speed of the PC.
    /// </remarks>
    [Test]
    public async Task TheWaitForADownloadReportsBytesAgainstTheMeasuredTotal()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            installer: (browser, root) => FakeInstaller.WritingThenWaiting(
                Path.Combine(root, BrowserProvisioner.DownloadDirectoryName, browser, "chrome-win64.zip"),
                bytes: 4_096,
                held.Task),
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        _ = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "reads-a-progress-report"));

        // The sentence is made from the watcher's last look, so wait until there is one.
        var text = await Eventually(
            async () => SessionErrors.WaitsForTheDownload("browser_navigate", await sessions.Provisioner.EnsureAsync(SessionManager.DefaultBrowser)),
            said => said.Contains("Progress:", StringComparison.Ordinal));

        try
        {
            // The total is read from the product, so that a new browser revision does not fail this.
            await Assert.That(text).Contains(
                $"0.0 MB of {BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Chromium)} downloaded (0%)");
            await Assert.That(text).Contains("Mbps observed");

            // A fixed waiting time says the same after 8 seconds and after 25 minutes.
            await Assert.That(text).DoesNotContain("Wait about ten seconds");
        }
        finally
        {
            held.SetResult();
        }
    }

    /// <summary>
    /// An unpacking that goes on writing for 42 minutes, the worst reckoned for a busy disk, is not
    /// stopped by the product's own caps.
    /// </summary>
    /// <remarks>
    /// The installer runs at low disk priority, and Windows serves such a request once in 500 ms while
    /// other programs keep the disk busy: 331 MB at an assumed 64 KiB a request. The clock stands still
    /// from the 42nd look until the installer has ended, so how long that takes decides nothing.
    /// </remarks>
    [Test]
    public async Task AnUnpackingAsSlowAsABusyDiskMakesItIsNotStopped()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-slow-unpacking");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var clock = new ManualClock();
        var unpacked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var minutes = 0;
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers { Poll = TimeSpan.FromMinutes(1), Clock = clock })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.SucceedingWhenReleased(directory, release.Task)),

            // The unpacking starts when the browser's folder appears.
            WeighBrowsersRoot = (weighed, previous) =>
            {
                var look = Interlocked.Increment(ref minutes);

                if (look is 1)
                {
                    _ = Directory.CreateDirectory(directory);
                }

                if (look < 42)
                {
                    clock.Advance(TimeSpan.FromMinutes(1));
                }
                else
                {
                    _ = unpacked.TrySetResult();
                }

                return previous + 1;
            },
        };

        var provisioning = provisioner.WaitAsync(SessionManager.DefaultBrowser);

        // A cap that fires ends the provisioning before the 42nd look.
        if (await Task.WhenAny(provisioning, unpacked.Task) == unpacked.Task)
        {
            release.SetResult();

            await WaitUntilAsync(() => started!.HasExited, "the installer never ended");

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        var status = await provisioning;

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail ?? "it says nothing about why");
        await Assert.That(started!.WasStopped).IsFalse();
        await Assert.That(Volatile.Read(ref minutes)).IsGreaterThanOrEqualTo(42);
    }

    /// <summary>
    /// A folder that the installer would empty first, and that has a session of an older version in it, stops
    /// the download, for a browser and for a program both browsers use.
    /// </summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Recorder)]
    public async Task NothingIsInstalledIntoAFolderWithASessionInIt(string component)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-over-a-session");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, (await BrowsersManifest.ReadAsync(RepositoryPayload.Layout)).For(component).DirectoryName);
        var session = Path.Combine(directory, "mine", SessionLayout.LockFileName);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(session)!);
        await File.WriteAllTextAsync(session, "somebody's session");

        var installs = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) })
        {
            StartInstaller = (_, _) =>
            {
                installs++;
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), TimeSpan.Zero));
            },
        };

        var status = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains($"was not downloaded: there is a BrowserAI session in '{directory}'");
        await Assert.That(installs).IsEqualTo(0);
        await Assert.That(File.Exists(session)).IsTrue();
    }

    /// <summary>
    /// A browser that runs and whose folder lost the file that marks it complete keeps its files. Nothing is deleted or
    /// downloaded until it has ended, and the next call downloads it then.
    /// </summary>
    [Test]
    public async Task ABrowserThatStillRunsKeepsItsFilesUntilItHasEnded()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-under-a-running-browser");
        using var scope = new JobObjectScope();

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var resource = Path.Combine(directory, "opened-later.pak");
        var installs = 0;

        await InstallationMarker.WriteHelpersAsync(root);

        var (running, _) = await PlantedProcess.StartInAsync(scope, Path.Combine(directory, "chrome-win64"), directory);

        await File.WriteAllTextAsync(resource, "what a browser reads when it needs it");

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick() with { RetryPause = TimeSpan.Zero })
        {
            StartInstaller = (_, _) =>
            {
                installs++;
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero));
            },
            PruneRevisions = static _ => Task.CompletedTask,
        };

        var refused = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(refused.State).IsEqualTo(ProvisioningState.Failed).Because(refused.Detail);
        await Assert.That(refused.Detail).Contains($"was not downloaded: something still runs from '{directory}' (pid {running.Id})");
        await Assert.That(File.Exists(resource)).IsTrue();
        await Assert.That(installs).IsEqualTo(0);

        ProcessIdentity.Terminate(running.Id, ProcessIdentity.CreationTimeOf(running.Id));
        await Assert.That(await running.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();

        // The next install empties the folder with one try for each file.
        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);

        // Tells the failure, after which the next call may start again.
        _ = await provisioner.EnsureAsync(ProvisionedBrowsers.Chromium);

        var after = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(after.State).IsEqualTo(ProvisioningState.Installed).Because(after.Detail);
        await Assert.That(File.Exists(resource)).IsFalse();
        await Assert.That(installs).IsEqualTo(1);
    }

    /// <summary>
    /// An install that ends without the file that marks its browser complete leaves the files of a browser that runs by
    /// then alone, and says what runs, however it ends. A browser comes before its helpers, so a call can have started it.
    /// </summary>
    /// <param name="end">How the install ends.</param>
    [Test]
    [Arguments("with exit code 0")]
    [Arguments("with a failure")]
    [Arguments("stopped by a limit")]
    public async Task AnInstallThatEndsUnderARunningBrowserLeavesItsFilesAlone(string end)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-end-under-a-running-browser");
        using var scope = new JobObjectScope();

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var resource = Path.Combine(directory, "opened-later.pak");
        var pid = 0;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            end is "stopped by a limit" ? new ProvisioningTimers { StallCap = TimeSpan.FromMilliseconds(200), Poll = TimeSpan.FromMilliseconds(20) } : Quick())
        {
            StartInstaller = async (_, _) =>
            {
                // The installer runs from here on: the look before the download has been.
                pid = (await PlantedProcess.StartInAsync(scope, Path.Combine(directory, "chrome-win64"), directory)).Process.Id;
                await File.WriteAllTextAsync(resource, "what a browser reads when it needs it");

                return end switch
                {
                    "with exit code 0" => FakeInstaller.ExitingCleanWithoutTheMarker(directory),
                    "with a failure" => FakeInstaller.Failing(directory, "Error: The suite's installer failed."),
                    _ => FakeInstaller.StallingInExtraction(directory),
                };
            },
        };

        var status = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed).Because(status.Detail);
        await Assert.That(File.Exists(resource)).IsTrue().Because(status.Detail);
        await Assert.That(status.Detail).Contains($"Before the next download: something still runs from '{directory}' (pid {pid})");
        await Assert.That(status.Detail).DoesNotContain("Nothing usable was left on disk");
        await Assert.That(status.Detail).DoesNotContain("itself is complete");
    }

    /// <summary>
    /// A process that Windows does not name, or a list that it does not give, keeps no browser from being downloaded: it
    /// could stay like that for as long as the PC runs.
    /// </summary>
    [Test]
    public async Task WhatWindowsDoesNotSayAboutAProcessStopsNoDownload()
    {
        const string Folder = @"C:\browsers\chromium-1";

        var unknown = new RunningImage(4, 0, RunningImage.UnknownProgram);
        var known = new RunningImage(1234, 1, Folder + @"\chrome-win64\chrome.exe");

        await Assert.That(BrowserProvisioner.WhoRunsFrom(Folder, _ => [unknown])).IsNull();
        await Assert.That(BrowserProvisioner.WhoRunsFrom(Folder, static _ => throw new System.ComponentModel.Win32Exception(5))).IsNull();
        await Assert.That(BrowserProvisioner.WhoRunsFrom(Folder, _ => [unknown, known])!).Contains("(pid 1234)");
    }

    /// <summary>
    /// A session of an older version in the folder that the installer downloads into is there after the
    /// install. What an earlier download left there goes first, also with such a session beside it.
    /// </summary>
    /// <remarks>The preparation is the product's own, with a script in the place of Playwright's.</remarks>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium, true)]
    [Arguments(ProvisionedBrowsers.Chromium, false)]
    [Arguments(ProvisionedBrowsers.Shared, true)]
    [Arguments(ProvisionedBrowsers.Shared, false)]
    public async Task ASessionInTheFolderForDownloadsIsThereAfterAnInstall(string target, bool withASession)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-session-in-downloads");

        var root = Path.Combine(scratch.Path, "browsers");
        var helpers = BrowserAiPaths.SharedComponentDirectoriesIn(root);
        var installed = target is ProvisionedBrowsers.Shared ? ProvisionedBrowsers.SharedInstallTarget : target;
        var downloads = BrowserProvisioner.DownloadDirectoryOf(root, installed);
        var session = Path.Combine(downloads, "mine");
        var guard = Path.Combine(session, SessionLayout.LockFileName);
        var saved = Path.Combine(session, SessionLayout.OutputFolderName, "saved.txt");
        var residue = Path.Combine(downloads, "playwright-download-1", "half.zip");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(residue)!);
        await File.WriteAllTextAsync(residue, "half an archive");
        await InstallationMarker.WriteHelpersAsync(root);

        if (withASession)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            await File.WriteAllTextAsync(guard, "somebody's session");
            await File.WriteAllTextAsync(saved, "somebody's work");
        }

        // What an earlier download left goes with one try for each file, and so do the helpers.
        await KeptOnRed.WaitUntilOthersLetGoAsync(root);

        var payload = await ScriptedPayload.CreateAsync(
            Path.Combine(scratch.Path, "payload"),
            ScriptedPayload.Bringing(helpers.Select(static helper => Path.GetFileName(helper)).Append(RigSessionEnvironment.ChromiumDirectoryName)));

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (browser, into) => NodeInstallerRun.StartAsync(payload, browser, into, NullLogger.Instance, static _ => null),
            PruneRevisions = static _ => Task.CompletedTask,
        };

        var status = target is ProvisionedBrowsers.Shared
            ? (await provisioner.ReinstallSharedAsync()).Status
            : await provisioner.WaitAsync(target);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        await Assert.That(File.Exists(guard)).IsEqualTo(withASession);
        await Assert.That(File.Exists(saved)).IsEqualTo(withASession);
        await Assert.That(File.Exists(residue)).IsFalse();
    }

    /// <summary>
    /// A session that a person moves into a browser's folder while that browser is downloaded is there after the
    /// download has failed or was stopped, and the answer says what to do about it.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASessionMovedInDuringADownloadOutlivesItsFailure(bool stopped)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-session-meanwhile");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        MovedSession? session = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            stopped ? new ProvisioningTimers { StallCap = TimeSpan.FromMilliseconds(200), Poll = TimeSpan.FromMilliseconds(20) } : Quick())
        {
            StartInstaller = async (_, _) =>
            {
                // The installer runs from here on: every look before it has been.
                session = await MovedSession.LayDownAsync(Path.Combine(directory, "mine"));

                if (!stopped)
                {
                    return FakeInstaller.Failing(directory, "Error: The suite's installer failed.");
                }

                // Half a browser is there before the double is handed over, so the limit cannot come first.
                await HalfABrowserAsync(directory);
                return FakeInstaller.Hanging();
            },
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(session!.IsWhole).IsTrue().Because(status.Detail);
        await Assert.That(File.Exists(Path.Combine(directory, "chrome.exe"))).IsFalse();
        await Assert.That(status.Detail).Contains($"there is a BrowserAI session in '{directory}'");
        await Assert.That(status.Detail).Contains("has to be moved to another place first, such as the project it belongs to, once its browser is closed and the conversation that used it has ended.");
        await Assert.That(status.Detail).DoesNotContain("Nothing usable was left on disk");
        await Assert.That(status.Detail).Contains(stopped ? "was stopped" : "The suite's installer failed.");
    }

    /// <summary>
    /// A session that comes into a browser's folder when a reinstall has looked and begins to delete stays, and nothing
    /// is downloaded over it.
    /// </summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Shared)]
    public async Task ASessionThatComesAsAReinstallBeginsToDeleteStays(string target)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-session-at-the-delete");
        using var elsewhere = await ScratchDirectory.CreateAsync("provision-session-comes-from");

        var root = Path.Combine(scratch.Path, "browsers");
        var chromium = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);

        await InstallationMarker.WriteAsync(chromium);
        await InstallationMarker.WriteHelpersAsync(root);

        var directory = target is ProvisionedBrowsers.Shared ? BrowserAiPaths.SharedComponentDirectoriesIn(root)[0] : chromium;
        var from = (await MovedSession.LayDownAsync(Path.Combine(elsewhere.Path, "mine"))).Folder;

        // The reinstall moves it in with one try.
        await KeptOnRed.WaitUntilOthersLetGoAsync(from);

        var to = Path.Combine(directory, "mine");
        var installs = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                installs++;
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero));
            },
        };

        void moveItIn() => Directory.Move(from, to);

        var outcome = await (target is ProvisionedBrowsers.Shared
            ? provisioner.ReinstallSharedAsync(moveItIn)
            : provisioner.ReinstallAsync(target, moveItIn));

        await Assert.That(File.Exists(Path.Combine(to, SessionLayout.DataFileName))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(to, SessionLayout.ProfileFolderName, "Default", "Login Data"))).IsTrue();
        await Assert.That(outcome.Status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(string.Join(Environment.NewLine, outcome.Failures)).Contains(to);
        await Assert.That(installs).IsEqualTo(0);
    }

    /// <summary>
    /// A file of the last install that another program holds open does not stop the next one. A reinstall has deleted
    /// the browser by then.
    /// </summary>
    /// <remarks>The preparation is the product's own, with a script in the place of Playwright's.</remarks>
    [Test]
    public async Task AFileOfTheLastInstallThatIsHeldOpenStopsNoInstall()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-held-module");

        var root = Path.Combine(scratch.Path, "browsers");
        var helpers = BrowserAiPaths.SharedComponentDirectoriesIn(root);
        var payload = await ScriptedPayload.CreateAsync(
            Path.Combine(scratch.Path, "payload"),
            ScriptedPayload.Bringing(helpers.Select(static helper => Path.GetFileName(helper)).Append(RigSessionEnvironment.ChromiumDirectoryName)));

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (browser, into) => NodeInstallerRun.StartAsync(payload, browser, into, NullLogger.Instance, static _ => null),
            PruneRevisions = static _ => Task.CompletedTask,
        };

        var first = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);
        await Assert.That(first.State).IsEqualTo(ProvisioningState.Installed).Because(first.Detail);

        var module = Directory.EnumerateFiles(BrowserProvisioner.DownloadDirectoryOf(root, ProvisionedBrowsers.Chromium), "*.cjs").Single();

        await using var holder = new FileStream(module, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous);

        var again = await provisioner.ReinstallAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(again.Status.State).IsEqualTo(ProvisioningState.Installed).Because(again.Status.Detail);
        await Assert.That(File.Exists(module)).IsTrue();
    }

    /// <summary>
    /// A session in BrowserAI's own folder that goes on writing does not make a download that stands still look busy, and
    /// what the installer writes counts, also when it works in the session's folder.
    /// </summary>
    /// <param name="session">Where the session lies in the folder for downloads. Nothing for that folder itself.</param>
    /// <param name="theSessionWrites">Whether the files come from the session. Else they are the installer's.</param>
    [Test]
    [Arguments("mine", true)]
    [Arguments("mine", false)]
    [Arguments("", true)]
    [Arguments("", false)]
    public async Task WhatASessionWritesIsNoProgressOfADownload(string session, bool theSessionWrites)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-session-writes");

        var root = Path.Combine(scratch.Path, "browsers");
        var downloads = BrowserProvisioner.DownloadDirectoryOf(root, ProvisionedBrowsers.Chromium);
        var folder = (await MovedSession.LayDownAsync(Path.Combine(downloads, session))).Folder;
        var grows = theSessionWrites ? Path.Combine(folder, SessionLayout.OutputFolderName) : Path.Combine(downloads, "playwright-download-1");
        var clock = new ManualClock();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looks = 0;
        FakeInstaller? started = null;

        _ = Directory.CreateDirectory(grows);

        // The product's own way to weigh, which the test only adds to.
        using var measuring = new BrowserProvisioner(RepositoryPayload.Layout, root, log);
        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers { Poll = TimeSpan.FromMinutes(1), StallCap = TimeSpan.FromMinutes(10), ExtractionCap = TimeSpan.FromDays(3_650), Clock = clock })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(
                started = FakeInstaller.SucceedingWhenReleased(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), ended.Task)),
            PruneRevisions = static _ => Task.CompletedTask,
            WeighBrowsersRoot = (weighed, previous) =>
            {
                var look = Interlocked.Increment(ref looks);

                using (var file = new FileStream(Path.Combine(grows, $"{look}.bin"), FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous))
                {
                    file.SetLength(1_000);
                }

                clock.Advance(TimeSpan.FromMinutes(1));

                // Long past the time in which a download has to write something. Without this one that is never stopped
                // would go on for ever.
                if (look is 40)
                {
                    ended.SetResult();
                }

                return measuring.WeighBrowsersRoot(weighed, previous);
            },
        };

        var status = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(started!.WasStopped).IsEqualTo(theSessionWrites).Because(status.Detail);
        await Assert.That(status.State).IsEqualTo(theSessionWrites ? ProvisioningState.Failed : ProvisioningState.Installed).Because(status.Detail);

        if (theSessionWrites)
        {
            await Assert.That(status.Detail).Contains("wrote nothing at all under");
            await Assert.That(Volatile.Read(ref looks)).IsLessThan(15);
        }
    }

    /// <summary>
    /// The folder that a broken install left does not start the time for unpacking, whether it goes
    /// before the next download or only after it.
    /// </summary>
    /// <remarks>
    /// The appearance of the browser's folder is what tells that unpacking has begun. With an old one
    /// already there, a download that takes longer than unpacking may take would be stopped. Upstream
    /// removes an old folder itself, but only when the download is there, and that is played here for a
    /// folder with a file that is held open.
    /// </remarks>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WhatABrokenInstallLeftDoesNotStartTheTimeForUnpacking(bool aFileOfItIsHeldOpen)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-leftover");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var residue = Path.Combine(directory, "half-extracted.bin");

        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(residue, "what an install that broke off left behind");

        // Each file in it gets one try.
        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);

        var clock = new ManualClock();
        var stayed = new List<string>();
        var downloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looks = 0;
        FakeInstaller? started = null;

        await using var holder = aFileOfItIsHeldOpen
            ? new FileStream(residue, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous)
            : null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers { Poll = TimeSpan.FromMinutes(1), ExtractionCap = TimeSpan.FromMinutes(10), Clock = clock })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.SucceedingWhenReleased(directory, release.Task)),
            WeighBrowsersRoot = (weighed, previous) =>
            {
                var look = Interlocked.Increment(ref looks);

                if (look is 30 && holder is not null)
                {
                    holder.Dispose();
                    TreeDelete.RemoveHere(directory, stayed);
                }

                if (look < 35)
                {
                    clock.Advance(TimeSpan.FromMinutes(1));
                }
                else
                {
                    _ = downloaded.TrySetResult();
                }

                return previous + 1;
            },
        };

        var provisioning = provisioner.WaitAsync(SessionManager.DefaultBrowser);

        // A cap that fires ends the provisioning before the 35th look.
        if (await Task.WhenAny(provisioning, downloaded.Task) == downloaded.Task)
        {
            release.SetResult();

            await WaitUntilAsync(() => started!.HasExited, "the installer never ended");

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        var status = await provisioning;

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        await Assert.That(started!.WasStopped).IsFalse();
        await Assert.That(File.Exists(residue)).IsFalse().Because(string.Join(Environment.NewLine, stayed));
    }

    /// <summary>
    /// The folder that a broken install left, taken away and made anew between two looks, starts the time for
    /// unpacking, so an unpacking that never ends is stopped.
    /// </summary>
    [Test]
    public async Task AFolderMadeAnewBetweenTwoLooksStartsTheTimeForUnpacking()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-leftover-replaced");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var residue = Path.Combine(directory, "half-extracted.bin");

        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(residue, "what an install that broke off left behind");
        Directory.SetCreationTimeUtc(directory, DateTime.UtcNow.AddHours(-1));

        // Each file in it gets one try.
        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);

        var clock = new ManualClock();
        var stayed = new List<string>();
        var givenUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looks = 0;
        FakeInstaller? started = null;

        await using var holder = new FileStream(residue, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous);

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers { Poll = TimeSpan.FromMinutes(1), ExtractionCap = TimeSpan.FromMinutes(10), Clock = clock })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.SucceedingWhenReleased(directory, givenUp.Task)),
            WeighBrowsersRoot = (weighed, previous) =>
            {
                var look = Interlocked.Increment(ref looks);

                if (look is 30)
                {
                    holder.Dispose();
                    TreeDelete.RemoveHere(directory, stayed);
                    _ = Directory.CreateDirectory(directory);
                }

                // Long past the time for unpacking. Without this a watch that never stops it would go on for ever.
                if (look is 60)
                {
                    _ = givenUp.TrySetResult();
                }

                clock.Advance(TimeSpan.FromMinutes(1));
                return previous + 1;
            },
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(string.Join(Environment.NewLine, stayed)).IsEmpty().Because("the control: the folder is made anew");
        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed).Because(status.Detail);
        await Assert.That(status.Detail).Contains($"Extracting {SessionManager.DefaultBrowser} passed the 10-minute cap and was stopped.");
        await Assert.That(started!.WasStopped).IsTrue();
        await Assert.That(Volatile.Read(ref looks)).IsGreaterThan(30);
    }

    /// <summary>
    /// A reinstall of the shared components whose installer cannot be started says which of them are gone, because they
    /// have been deleted by then.
    /// </summary>
    [Test]
    public async Task AReinstallOfTheSharedComponentsWhoseInstallerThrowsNamesWhatIsGone()
    {
        const string Said = "The suite's installer would not start.";

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-shared-throws");

        var root = Path.Combine(scratch.Path, "browsers");

        await InstallationMarker.WriteHelpersAsync(root);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) => throw new InvalidOperationException(Said),
        };

        var outcome = await provisioner.ReinstallSharedAsync();

        await Assert.That(outcome.Deleted).IsTrue();
        await Assert.That(outcome.Status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(outcome.Status.Detail).IsEqualTo(
            $"Installing the shared components failed: {Said} These are still incomplete and carry no '{BrowsersManifest.InstallationCompleteMarker}': {string.Join(", ", BrowserAiPaths.SharedComponentDirectoriesIn(root))}.");
    }

    /// <summary>
    /// A reinstall of the shared components that is cancelled when the delete has begun ends with its
    /// install and not before it, because what keeps sessions away is let go when it ends.
    /// </summary>
    [Test]
    public async Task ACancelledReinstallOfTheSharedComponentsEndsWithItsInstall()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-shared-cancelled");

        var root = Path.Combine(scratch.Path, "browsers");
        var directories = BrowserAiPaths.SharedComponentDirectoriesIn(root);
        var downloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await InstallationMarker.WriteHelpersAsync(root);

        using var cancelled = new CancellationTokenSource();
        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = downloading.TrySetResult();
                return Task.FromResult<IInstallerRun>(FakeInstaller.SucceedingWhenReleased(directories[0], release.Task));
            },
        };

        // Cancelled in the moment the delete begins.
        var reinstall = provisioner.ReinstallSharedAsync(cancelled.Cancel, cancelled.Token);

        await Assert.That(await Task.WhenAny(reinstall, downloading.Task) == downloading.Task).IsTrue()
            .Because("the reinstall ended while it was still deleting");
        await Assert.That(reinstall.IsCompleted).IsFalse();

        release.SetResult();

        var outcome = await reinstall;

        await Assert.That(outcome.Deleted).IsTrue();
        await Assert.That(outcome.Status.State).IsEqualTo(ProvisioningState.Installed).Because(outcome.Status.Detail);
    }

    /// <summary>A reinstall that is cancelled before the delete deletes nothing.</summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    [Arguments(ProvisionedBrowsers.Shared)]
    public async Task AReinstallCancelledBeforeTheDeleteDeletesNothing(string target)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-cancelled-before");

        var root = Path.Combine(scratch.Path, "browsers");
        var began = false;
        var directories = target is ProvisionedBrowsers.Shared
            ? BrowserAiPaths.SharedComponentDirectoriesIn(root)
            : [Path.Combine(root, (await BrowsersManifest.ReadAsync(RepositoryPayload.Layout)).For(target).DirectoryName)];

        foreach (var directory in directories)
        {
            await InstallationMarker.WriteAsync(directory);
        }

        using var cancelled = new CancellationTokenSource();
        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) => throw new InvalidOperationException("Nothing was to be downloaded."),
        };

        await cancelled.CancelAsync();
        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => target is ProvisionedBrowsers.Shared
            ? provisioner.ReinstallSharedAsync(() => began = true, cancelled.Token)
            : provisioner.ReinstallAsync(target, () => began = true, cancelled.Token));

        // Nobody is still at work behind the answer.
        using var mutex = MachineMutex.Create(BrowserProvisioner.MutexNameFor(root, target));
        await using var hold = await mutex.HoldAsync(TestDefaults.ProcessHang);

        await Assert.That(hold.Held).IsTrue();
        await Assert.That(began).IsFalse();

        foreach (var directory in directories)
        {
            await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
        }
    }

    /// <summary>
    /// A reinstall that is cancelled while it looks how much there is to delete deletes nothing. That look can take
    /// long on a slow disk, and nothing has gone before it ends.
    /// </summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Shared)]
    public async Task AReinstallCancelledWhileItWeighsDeletesNothing(string target)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-cancelled-weighing");

        var root = Path.Combine(scratch.Path, "browsers");
        var began = false;
        var installs = 0;
        string[] directories = target is ProvisionedBrowsers.Shared
            ? [.. BrowserAiPaths.SharedComponentDirectoriesIn(root)]
            : [Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName)];

        foreach (var directory in directories)
        {
            await InstallationMarker.WriteAsync(directory);
        }

        using var cancelled = new CancellationTokenSource();
        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            WeighRemoved = _ =>
            {
                cancelled.Cancel();
                return 0;
            },
            StartInstaller = (_, _) =>
            {
                installs++;
                return Task.FromResult<IInstallerRun>(FakeInstaller.SucceedingForAll(directories, TimeSpan.Zero));
            },
        };

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => target is ProvisionedBrowsers.Shared
            ? provisioner.ReinstallSharedAsync(() => began = true, cancelled.Token)
            : provisioner.ReinstallAsync(target, () => began = true, cancelled.Token));

        await Assert.That(began).IsFalse();
        await Assert.That(installs).IsEqualTo(0);

        foreach (var directory in directories)
        {
            await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
        }
    }

    /// <summary>
    /// Which calls need the program that writes a video, by the browser and the file name: Chromium writes
    /// an <c>.mp4</c> itself, and that is what it records when no name is given.
    /// </summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium, null, false)]
    [Arguments(ProvisionedBrowsers.Chromium, "", false)]
    [Arguments(ProvisionedBrowsers.Chromium, "clip.mp4", false)]
    [Arguments(ProvisionedBrowsers.Chromium, "CLIP.MP4", false)]
    [Arguments(ProvisionedBrowsers.Chromium, "clip.webm", true)]
    [Arguments(ProvisionedBrowsers.Chromium, "clip", true)]
    [Arguments(ProvisionedBrowsers.Firefox, null, true)]
    [Arguments(ProvisionedBrowsers.Firefox, "clip.webm", true)]
    public async Task AVideoNeedsItsRecorderUnlessChromiumWritesItItself(string browser, string? filename, bool needsIt)
    {
        await Assert.That(ProvisionedBrowsers.NeededBy(browser, ProvisionedBrowsers.RecordingTool, filename)).IsEqualTo(needsIt ? ProvisionedBrowsers.Recorder : null);
        await Assert.That(ProvisionedBrowsers.NeededBy(browser, "browser_navigate", filename)).IsNull();

        // The verdicts are held to upstream's own names, so a tool that is renamed there is met here.
        await Assert.That(RepositoryVerdicts.Committed.Find(ProvisionedBrowsers.RecordingTool)).IsNotNull();
    }

    /// <summary>
    /// Whoever waits for an install hears where the browser stands after it, also when the install ended
    /// just after it was looked at.
    /// </summary>
    [Test]
    public async Task WhoeverWaitsForAnInstallHearsWhereTheBrowserStandsAfterIt()
    {
        var before = new ProvisioningStatus(ProvisionedBrowsers.Chromium, ProvisioningState.Provisioning, "there", "It is on its way.");
        var after = before with { State = ProvisioningState.Installed, Detail = "It is installed." };
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = BrowserProvisioner.StandingAfterAsync(running.Task, before, () => after, CancellationToken.None);

        await Assert.That(waiting.IsCompleted).IsFalse();

        running.SetResult();

        await Assert.That(await waiting).IsEqualTo(after);
        await Assert.That(await BrowserProvisioner.StandingAfterAsync(Task.CompletedTask, before, () => after, CancellationToken.None)).IsEqualTo(after);

        // Nothing was left to install, so nothing has changed since.
        await Assert.That(await BrowserProvisioner.StandingAfterAsync(install: null, before, () => after, CancellationToken.None)).IsEqualTo(before);
    }

    /// <summary>An install goes on after the computer slept for two hours in the middle of it.</summary>
    /// <remarks>
    /// The clock the caps are measured with goes on while the computer sleeps and the installer does
    /// not. Without a limit on what one look may count, the first look after the sleep would stop the
    /// install and delete its folder.
    /// </remarks>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnInstallGoesOnAfterTheComputerSlept(bool wroteAroundIt)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-slept");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var clock = new ManualClock();
        var awake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looks = 0;
        FakeInstaller? started = null;

        // The product's own caps and its own longest look.
        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers { Poll = TimeSpan.FromMinutes(1), Clock = clock })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.SucceedingWhenReleased(directory, release.Task)),

            WeighBrowsersRoot = (_, previous) =>
            {
                switch (Interlocked.Increment(ref looks))
                {
                    case 1:
                        Directory.CreateDirectory(directory);
                        return 1;

                    case 2:
                        clock.Advance(TimeSpan.FromMinutes(1));
                        return previous + 1;

                    case 3:
                        // The computer slept in here.
                        clock.Advance(TimeSpan.FromHours(2));
                        return wroteAroundIt ? previous + 1 : previous;

                    default:
                        awake.TrySetResult();
                        return previous;
                }
            },
        };

        var provisioning = provisioner.WaitAsync(SessionManager.DefaultBrowser);

        if (await Task.WhenAny(provisioning, awake.Task) == awake.Task)
        {
            release.SetResult();

            await WaitUntilAsync(() => started!.HasExited, "the installer never ended");

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        var status = await provisioning;

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        await Assert.That(started!.WasStopped).IsFalse();
    }

    /// <summary>
    /// A process that waits for another one's install goes on waiting after the computer slept, and
    /// installs when the other lets go.
    /// </summary>
    [Test]
    public async Task AProcessWaitingOnAnotherOneGoesOnAfterTheComputerSlept()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-waiter-slept");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var clock = new ManualClock();
        var awake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var letGo = false;
        var looks = 0;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                // Far away, because the install at the end moves the clock a minute at each look.
                ExtractionCap = TimeSpan.FromDays(3_650),
                Poll = TimeSpan.FromMinutes(1),
                Clock = clock,
            })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero)),
            PruneRevisions = _ => Task.CompletedTask,

            WeighBrowsersRoot = (_, previous) =>
            {
                if (Volatile.Read(ref letGo))
                {
                    clock.Advance(TimeSpan.FromMinutes(1));
                    return previous + 1;
                }

                switch (Interlocked.Increment(ref looks))
                {
                    case 1:
                        return 1;

                    case 2:
                        clock.Advance(TimeSpan.FromHours(2));
                        return previous;

                    default:
                        awake.TrySetResult();
                        return previous;
                }
            },
        };

        var claim = await ProvisioningClaim.TakeAsync(root, SessionManager.DefaultBrowser);

        try
        {
            await Assert.That(claim.Held).IsTrue();

            var provisioning = provisioner.WaitAsync(SessionManager.DefaultBrowser);

            if (await Task.WhenAny(provisioning, awake.Task) == awake.Task)
            {
                await claim.DisposeAsync();
                Volatile.Write(ref letGo, true);
                clock.Advance(TimeSpan.FromMinutes(1));
            }

            var status = await provisioning;

            await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        }
        finally
        {
            await claim.DisposeAsync();
        }
    }

    /// <summary>
    /// An install that failed is told to the next browser call, with its reason and with what the next
    /// call does, and that call starts nothing.
    /// </summary>
    /// <remarks>
    /// A call that started a new install instead would answer for the new one, and nobody would ever
    /// read why the last one failed.
    /// </remarks>
    [Test]
    public async Task AnInstallThatFailedIsToldToTheNextBrowserCallWithItsReason()
    {
        const string Said = "Error: getaddrinfo ENOTFOUND cdn.playwright.dev";

        var installs = 0;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            Answering,
            opensDefaultSession: false,
            installer: (_, root) =>
            {
                Interlocked.Increment(ref installs);
                return FakeInstaller.Failing(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), Said);
            },
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        var directory = Init(sessions, "told-that-it-failed")["directory"]!.GetValue<string>();

        _ = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "told-that-it-failed"));
        _ = await EndedAsync(sessions.Provisioner);

        var first = await CallAsync(rig, "browser_navigate", Navigate(directory));

        await Assert.That((bool?)first["isError"]).IsTrue();
        await Assert.That(TextOf(first)).Contains(Said);
        await Assert.That(TextOf(first)).Contains("BrowserAI waits before it downloads again");
        await Assert.That(TextOf(first)).DoesNotContain("The download has started");

        // Inside the pause the next call gets the same answer and downloads nothing.
        var second = await CallAsync(rig, "browser_navigate", Navigate(directory));

        await Assert.That(TextOf(second)).Contains(Said);

        // A session that is opened meanwhile is told as well.
        var another = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "told-at-its-init"));

        await Assert.That(TextOf(another)).Contains("browserProvisioning: failed -- ");
        await Assert.That(TextOf(another)).Contains(Said);
        await Assert.That(TextOf(another)).Contains("BrowserAI waits before it downloads again");

        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(1);
    }

    /// <summary>
    /// After an install that failed, the next one waits until the failure has been told and the pause is
    /// over, and the answers count down to it.
    /// </summary>
    /// <remarks>
    /// With a full disk each install downloads its archive up to five times, so not every call may start
    /// one.
    /// </remarks>
    [Test]
    public async Task TheNextInstallAfterAFailureWaitsUntilItWasToldAndThePauseIsOver()
    {
        const string Said = "There is not enough space on the disk.";

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-pause");
        using var gate = new SemaphoreSlim(0);

        var root = Path.Combine(scratch.Path, "browsers");
        var clock = new ManualClock();
        var installs = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, new ProvisioningTimers { Clock = clock })
        {
            StartInstaller = async (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                await gate.WaitAsync();
                throw new IOException(Said);
            },
        };

        var pause = SessionTimes.ProvisioningRetryPause;

        await Assert.That((await provisioner.EnsureAsync(SessionManager.DefaultBrowser)).State).IsEqualTo(ProvisioningState.Provisioning);

        _ = gate.Release();
        _ = await EndedAsync(provisioner);

        // Nobody has been told yet, so an hour later the reason still comes first. The pause is over by
        // then, so the call after it starts the download.
        clock.Advance(TimeSpan.FromHours(1));

        var told = await provisioner.EnsureAsync(SessionManager.DefaultBrowser);

        await Assert.That(told.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(told.Detail).Contains(Said);
        await Assert.That(told.NextAttemptIn).IsNull();
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(1);

        await Assert.That((await provisioner.EnsureAsync(SessionManager.DefaultBrowser)).State).IsEqualTo(ProvisioningState.Provisioning);

        _ = gate.Release();
        _ = await EndedAsync(provisioner);

        // Told at once this time, so the pause decides, to its last second.
        told = await provisioner.EnsureAsync(SessionManager.DefaultBrowser);

        await Assert.That(told.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(told.NextAttemptIn).IsEqualTo(pause);

        clock.Advance(pause - TimeSpan.FromSeconds(1));
        told = await provisioner.EnsureAsync(SessionManager.DefaultBrowser);

        await Assert.That(told.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(told.NextAttemptIn).IsEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(2);

        clock.Advance(TimeSpan.FromSeconds(1));

        await Assert.That((await provisioner.EnsureAsync(SessionManager.DefaultBrowser)).State).IsEqualTo(ProvisioningState.Provisioning);

        _ = gate.Release();
        _ = await EndedAsync(provisioner);

        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(3);
    }

    /// <summary>A browser that was removed after BrowserAI installed it is downloaded again by the next call.</summary>
    [Test]
    public async Task ABrowserThatWasRemovedAfterItsInstallIsDownloadedAgain()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-removed");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var installs = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        await Assert.That((await provisioner.WaitAsync(SessionManager.DefaultBrowser)).State).IsEqualTo(ProvisioningState.Installed);

        // The delete tries each file once.
        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);

        // What a cleaning program does.
        await TreeDelete.RemoveAsync(directory, []);
        await Assert.That(Directory.Exists(directory)).IsFalse();

        var again = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(again.State).IsEqualTo(ProvisioningState.Installed).Because(again.Detail);
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(2);
    }

    /// <summary>
    /// The program that writes a video, removed after an install that succeeded, is downloaded again by the first call
    /// that needs it. The pause is there for an install that failed, and for a call that does not need it.
    /// </summary>
    [Test]
    public async Task ARecorderThatWasRemovedAfterItsInstallIsDownloadedAgainForARecording()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-recorder-removed");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var recorder = Path.Combine(root, (await BrowsersManifest.ReadAsync(RepositoryPayload.Layout)).For(ProvisionedBrowsers.Recorder).DirectoryName);
        var installs = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        await Assert.That((await provisioner.WaitAsync(ProvisionedBrowsers.Chromium)).State).IsEqualTo(ProvisioningState.Installed);

        // The delete tries each file once.
        await KeptOnRed.WaitUntilOthersLetGoAsync(recorder);

        // What a cleaning program does.
        await TreeDelete.RemoveAsync(recorder, []);

        await Assert.That((await provisioner.WaitAsync(ProvisionedBrowsers.Chromium)).State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(1);

        var again = await provisioner.WaitUntilUsableAsync(ProvisionedBrowsers.Chromium, ProvisionedBrowsers.Recorder, static _ => { }, CancellationToken.None);

        await Assert.That(again.State).IsEqualTo(ProvisioningState.Installed).Because(again.Detail);
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(2);
        await Assert.That(File.Exists(Path.Combine(recorder, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    /// <summary>What is said of a recorder that is missing fits the browser: Chromium writes an <c>.mp4</c> itself.</summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium, " Recording a video as '.webm' needs ffmpeg as well; a recording without a 'filename', or with one that ends in '.mp4', does not. ffmpeg is not installed.")]
    [Arguments(ProvisionedBrowsers.Firefox, " Recording a video needs ffmpeg as well, which is not installed.")]
    public async Task AMissingRecorderIsToldOfTheRecordingsThatNeedIt(string browser, string said)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-recorder-told");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);

        await InstallationMarker.WriteAsync(Path.Combine(root, manifest.For(browser).DirectoryName));
        await InstallationMarker.WriteAsync(Path.Combine(root, manifest.For(ProvisionedBrowsers.LibraryCheck).DirectoryName));

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick());

        var status = await provisioner.PeekAsync(browser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That(status.Detail).EndsWith(said);
    }

    /// <summary>
    /// A browser that is complete stays, and is told as installed, when a helper fetched after it
    /// fails. The next background fetches the helper and leaves the browser alone.
    /// </summary>
    /// <remarks>Upstream ends with code 1 for a helper that failed, also when the browser itself is complete.</remarks>
    [Test]
    public async Task ACompleteBrowserStaysWhenAHelperAfterItFails()
    {
        const string Said = "Error: Download failure, code=1";

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-helper-failed");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var executable = Path.Combine(directory, "chrome.exe");
        var installs = 0;

        using (var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.FailingAfterTheBrowser(directory, Said));
            },
            PruneRevisions = _ => Task.CompletedTask,
        })
        {
            var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

            await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
            await Assert.That(File.Exists(executable)).IsTrue();

            // What is missing is said, with the reason, and nothing false about the browser.
            await Assert.That(status.Detail).Contains(ProvisionedBrowsers.Recorder);
            await Assert.That(status.Detail).Contains(Said);
            await Assert.That(status.Detail).DoesNotContain(BrowsersManifest.InstallationCompleteMarker);

            // The helper waits out the pause, as a browser does.
            _ = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

            await Assert.That(Volatile.Read(ref installs)).IsEqualTo(1);
        }

        using var next = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.SucceedingForAll(BrowserAiPaths.SharedComponentDirectoriesIn(root), TimeSpan.Zero));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        var whole = await next.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(whole.State).IsEqualTo(ProvisioningState.Installed).Because(whole.Detail);
        await Assert.That(whole.Detail).DoesNotContain(ProvisionedBrowsers.Recorder);
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(2);
        await Assert.That(File.Exists(executable)).IsTrue();
    }

    /// <summary>A cap that stops an install after the browser is complete leaves the browser where it is.</summary>
    [Test]
    public async Task ACompleteBrowserStaysWhenTheInstallIsStoppedAfterIt()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-helper-hung");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                StallCap = TimeSpan.FromMilliseconds(200),
                Poll = TimeSpan.FromMilliseconds(20),
            })
        {
            // Complete before the double is handed over, so the cap cannot come first.
            StartInstaller = async (_, _) =>
            {
                await InstallationMarker.WriteAsync(directory);
                return started = FakeInstaller.Hanging();
            },
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(started!.WasStopped).IsTrue();
        await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        await Assert.That(status.Detail).Contains("wrote nothing at all under");
        await Assert.That(status.Detail).DoesNotContain("Nothing usable was left on disk");
    }

    /// <summary>
    /// A Firefox without <c>winldd</c> is not called installed: the helper is fetched first, because
    /// upstream does not start Firefox without it. Chromium starts without it.
    /// </summary>
    [Test]
    public async Task AFirefoxWithoutTheHelperItStartsWithIsNotCalledInstalled()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-firefox-helper");

        var root = Path.Combine(scratch.Path, "browsers");
        var firefox = Path.Combine(root, $"firefox-{BrowserAiPaths.FirefoxRevision}");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var installs = 0;

        await InstallationMarker.WriteAsync(firefox);
        await InstallationMarker.WriteAsync(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName));

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.SucceedingWhenReleased(firefox, release.Task));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        await Assert.That((await provisioner.PeekAsync(ProvisionedBrowsers.Chromium)).State).IsEqualTo(ProvisioningState.Installed);

        var status = await provisioner.EnsureAsync(ProvisionedBrowsers.Firefox);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Provisioning).Because(status.Detail);
        await Assert.That(status.Detail).Contains(ProvisionedBrowsers.LibraryCheck);
        await Assert.That(status.OnlyMissing).IsEqualTo(ProvisionedBrowsers.LibraryCheck);

        // The waiting call is told of the small helper and not of the size of a whole browser.
        var told = SessionErrors.WaitsForTheDownload("browser_navigate", status);

        await Assert.That(told).IsEqualTo(
            $"This call waits for the session's browser: BrowserAI is downloading {ProvisionedBrowsers.LibraryCheck}, a small program firefox needs to start, and browser_navigate goes on by itself once that is there.");

        // The control: a browser that is on its way itself is told with its size.
        var whole = SessionErrors.WaitsForTheDownload("browser_navigate", new ProvisioningStatus(ProvisionedBrowsers.Firefox, ProvisioningState.Provisioning, firefox, status.Detail));

        await Assert.That(whole).Contains(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Firefox)).Because(whole);

        release.SetResult();

        var installed = await provisioner.WaitAsync(ProvisionedBrowsers.Firefox);

        await Assert.That(installed.State).IsEqualTo(ProvisioningState.Installed).Because(installed.Detail);
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(1);
    }

    [Test]
    public async Task TheExtractionCapStartsWhenTheBrowserDirectoryAppears()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-extraction-cap");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                // Far apart, so that the stall cap cannot be the one that fires.
                StallCap = TimeSpan.FromMinutes(45),
                ExtractionCap = TimeSpan.FromMilliseconds(200),
                Poll = TimeSpan.FromMilliseconds(20),
            })
        {
            // Half a browser is there before the double is handed over, so the cap ends no write.
            StartInstaller = async (_, _) =>
            {
                await HalfABrowserAsync(directory);
                return started = FakeInstaller.Hanging();
            },
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains("Extracting");
        await Assert.That(started!.WasStopped).IsTrue();
        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    /// <summary>Two BrowserAIs over one browsers root make one install together, also when one of them comes to it through a link.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TwoProvisionersOverOneRootProduceOneInstall(bool throughALink)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-one-install");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var asTheSecondSpellsIt = await SpelledAsync(root, throughALink);

        // Counted here and not in FakeInstaller, because other tests make doubles at the same time.
        var starts = 0;

        // Two provisioners stand for two BrowserAI processes: they share a browsers root and know of
        // each other only through the Global\ mutex.
        using var first = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref starts);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.FromMilliseconds(300)));
            },
        };

        using var second = new BrowserProvisioner(RepositoryPayload.Layout, asTheSecondSpellsIt, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref starts);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.FromMilliseconds(300)));
            },
        };

        var both = await Task.WhenAll(
            first.WaitAsync(SessionManager.DefaultBrowser),
            second.WaitAsync(SessionManager.DefaultBrowser));

        await Assert.That(both[0].State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That(both[1].State).IsEqualTo(ProvisioningState.Installed);

        // Two downloads into one folder can put an INSTALLATION_COMPLETE beside a half-unpacked tree.
        await Assert.That(starts).IsEqualTo(1);
    }

    /// <summary>Two browsers that are asked for at the same moment are installed one after the other.</summary>
    /// <remarks>
    /// Upstream has a lock of its own, and an installer that meets it gives up after 470 seconds, long
    /// before a slow download of the other browser has ended. Two provisioners, because the two calls may
    /// come from two BrowserAI processes.
    /// </remarks>
    /// <param name="throughALink">Whether the second comes to the browsers root through a link.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task OneBrowserIsInstalledAtATimeIntoOneBrowsersRoot(bool throughALink)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-one-at-a-time");

        var root = Path.Combine(scratch.Path, "browsers");
        var chromium = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var firefox = Path.Combine(root, $"firefox-{BrowserAiPaths.FirefoxRevision}");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firefoxStarts = 0;
        var asTheSecondSpellsIt = await SpelledAsync(root, throughALink);

        using var first = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                started.SetResult();
                return Task.FromResult<IInstallerRun>(FakeInstaller.SucceedingWhenReleased(chromium, release.Task));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        using var second = new BrowserProvisioner(RepositoryPayload.Layout, asTheSecondSpellsIt, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref firefoxStarts);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(firefox, TimeSpan.Zero));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        var chromiumLands = first.WaitAsync(ProvisionedBrowsers.Chromium);
        await started.Task.WaitAsync(TestDefaults.InProcessHang);

        var firefoxLands = second.WaitAsync(ProvisionedBrowsers.Firefox);

        // It waits and says so. An installer that starts, or an install that ends, ends this loop as well.
        _ = await Eventually(
            async () => (await second.PeekAsync(ProvisionedBrowsers.Firefox)).Detail,
            detail => detail.Contains("waits for the install of another browser", StringComparison.Ordinal)
                || Volatile.Read(ref firefoxStarts) is not 0
                || firefoxLands.IsCompleted);

        await Assert.That(Volatile.Read(ref firefoxStarts)).IsEqualTo(0);

        var waiting = await second.PeekAsync(ProvisionedBrowsers.Firefox);

        await Assert.That(waiting.State).IsEqualTo(ProvisioningState.Provisioning);
        await Assert.That(waiting.WaitsForItsTurn).IsTrue();
        await Assert.That(waiting.Detail).Contains(OneThatIsCalledNowWaits);

        // A call that waits hears that it is another browser that is being installed.
        await Assert.That(SessionErrors.WaitsForTheDownload("browser_navigate", waiting)).IsEqualTo(
            "This call waits for the session's browser: another browser is being installed first, after which BrowserAI downloads firefox, and browser_navigate goes on by itself once that is there. "
            + $"The download is {BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Firefox)}.");

        release.SetResult();

        await Assert.That((await chromiumLands).State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That((await firefoxLands).State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That(Volatile.Read(ref firefoxStarts)).IsEqualTo(1);
    }

    /// <summary>A browser whose turn never comes is told as a failure, once nothing has moved for longer than the other install's own caps allow.</summary>
    [Test]
    public async Task ABrowserWhoseTurnNeverComesIsToldWhy()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-no-turn");

        var root = Path.Combine(scratch.Path, "browsers");
        var starts = 0;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                StallCap = TimeSpan.FromMilliseconds(200),
                LongestLook = TimeSpan.FromMilliseconds(100),
                Poll = TimeSpan.FromMilliseconds(20),
            })
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref starts);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Hanging());
            },
        };

        await using var claim = await ProvisioningClaim.TakeAsync(root, BrowserProvisioner.InstallerTurn);
        await Assert.That(claim.Held).IsTrue();

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains("it waited for the install of another browser to end");
        await Assert.That(Volatile.Read(ref starts)).IsEqualTo(0);
    }

    /// <summary>The progress of one browser counts nothing of another one that grows in the same browsers root.</summary>
    [Test]
    public async Task TheProgressOfOneBrowserCountsNothingOfAnother()
    {
        const int Own = 4_096;

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-own-progress");

        var root = Path.Combine(scratch.Path, "browsers");
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeInstaller? started = null;

        var other = Path.Combine(root, BrowserProvisioner.DownloadDirectoryName, ProvisionedBrowsers.Firefox);
        _ = Directory.CreateDirectory(other);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (browser, _) => Task.FromResult<IInstallerRun>(
                started = FakeInstaller.WritingThenWaiting(Path.Combine(root, BrowserProvisioner.DownloadDirectoryName, browser, "chrome-win64.zip"), Own, held.Task)),
        };

        _ = await provisioner.EnsureAsync(ProvisionedBrowsers.Chromium);

        async Task<long> writtenAsync() => (await provisioner.PeekAsync(ProvisionedBrowsers.Chromium)).Progress?.Written ?? -1;

        // The first look can come before or after this installer's bytes, so either count is a start.
        _ = await Eventually(async () => $"{await writtenAsync()}", _ => started is { StepsWritten: 1 });
        _ = await Eventually(async () => $"{await writtenAsync()}", static written => written is not "-1");

        await File.WriteAllBytesAsync(Path.Combine(other, "firefox-win64.zip"), new byte[1_000_000]);

        // Several looks later, which the clock of the progress shows.
        var seen = (await provisioner.PeekAsync(ProvisionedBrowsers.Chromium)).Progress!.Elapsed;

        _ = await Eventually(
            async () => (await provisioner.PeekAsync(ProvisionedBrowsers.Chromium)).Progress!.Elapsed > seen + TimeSpan.FromMilliseconds(200) ? "later" : "now",
            static when => when is "later");

        await Assert.That(await writtenAsync()).IsLessThanOrEqualTo(Own);

        held.SetResult();
    }

    /// <summary>Calls for one browser at the same moment share one install.</summary>
    /// <remarks>
    /// The install fails, so that a second one that was started beside it shows: it would find nothing
    /// installed and start the installer again at once, without the pause after a failure. Many rounds,
    /// because the calls have to meet inside a few instructions.
    /// </remarks>
    [Test]
    public async Task CallsAtTheSameMomentShareOneInstall()
    {
        const int Rounds = 40;
        const int Callers = 16;

        using var logs = new CapturingLoggerProvider();
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(logs));
        using var scratch = await ScratchDirectory.CreateAsync("provision-same-moment");

        var starts = 0;

        for (var round = 0; round < Rounds; round++)
        {
            var root = Path.Combine(scratch.Path, $"browsers-{round.ToString(CultureInfo.InvariantCulture)}");
            var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);

            using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
            {
                StartInstaller = (_, _) =>
                {
                    _ = Interlocked.Increment(ref starts);
                    return Task.FromResult<IInstallerRun>(FakeInstaller.Failing(directory, "Error: a dead mirror"));
                },
            };

            // The manifest is read here, so that the calls below have nothing to wait for before they meet.
            _ = await provisioner.PeekAsync(SessionManager.DefaultBrowser);

            var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var calls = Enumerable.Range(0, Callers).Select(async _ =>
            {
                await go.Task;
                return await provisioner.WaitAsync(SessionManager.DefaultBrowser);
            }).ToList();

            go.SetResult();

            _ = await Task.WhenAll(calls);
        }

        await Assert.That(logs.Records.Count(static record => record.EventId.Id is 66)).IsEqualTo(0).Because("an install beside another one of the same process takes that one for another process");
        await Assert.That(Volatile.Read(ref starts)).IsEqualTo(Rounds);
    }

    /// <summary>What an installer writes last is in the failure, also when it is read after the process has gone.</summary>
    [Test]
    public async Task TheLastWordsOfAnInstallerAreInTheFailure()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-last-words");

        var root = Path.Combine(scratch.Path, "browsers");

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(
                FakeInstaller.Failing(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), "Downloading a browser\n", lastWords: "Error: ENOSPC: no space left on device")),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains("ENOSPC").Because(status.Detail);
    }

    /// <summary>
    /// A process that holds the provisioning mutex and lets it go without a complete browser is not
    /// waited for: the waiter installs the browser itself.
    /// </summary>
    /// <remarks>
    /// A held mutex does not mean that a marker is coming: the holder also keeps it while it removes
    /// old revisions, after its own install is done. A waiter that waits for the marker alone waits
    /// until its cap, with no browser. The count of installs tells that this process did it.
    /// </remarks>
    [Test]
    public async Task AHolderThatLetsGoWithoutInstallingIsOvertakenRatherThanWaitedOnForever()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-holder-let-go");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var starts = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref starts);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero));
            },
        };

        // Taken first, and let go while the tree is incomplete. Nobody will write a marker here.
        var claim = await ProvisioningClaim.TakeAsync(root, SessionManager.DefaultBrowser);

        try
        {
            // The control: the mutex is held.
            await Assert.That(claim.Held).IsTrue();
            await Assert.That(Directory.Exists(directory)).IsFalse();

            var provisioning = provisioner.WaitAsync(SessionManager.DefaultBrowser);

            // Watching and not installing, because the mutex is held.
            await Assert.That(Volatile.Read(ref starts)).IsEqualTo(0);

            await claim.DisposeAsync();

            // A waiter that waits for the marker comes back as Failed when its stall cap is out.
            var status = await provisioning;

            await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);

            // Installed by this process, and not by somebody else's marker.
            await Assert.That(Volatile.Read(ref starts)).IsEqualTo(1);
            await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
        }
        finally
        {
            await claim.DisposeAsync();
        }
    }

    /// <summary>
    /// A process that waits for another one's install says so, claims no download, and says what to do
    /// next.
    /// </summary>
    /// <remarks>
    /// It cannot see whether the other one downloads, unpacks or removes old revisions. The word
    /// <c>provisioning</c> says only that the browser is not there yet, so the sentence says the rest.
    /// </remarks>
    [Test]
    public async Task AProcessWaitingOnAnotherOneDoesNotSayItIsDownloading()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-waiting-detail");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero)),
        };

        var claim = await ProvisioningClaim.TakeAsync(root, SessionManager.DefaultBrowser);

        try
        {
            await Assert.That(claim.Held).IsTrue();

            // The attempt loses the mutex on its own thread and the first answer comes at once, so the later
            // answers are read until one says it.
            var waiting = await provisioner.EnsureAsync(SessionManager.DefaultBrowser);

            await Assert.That(waiting.State).IsEqualTo(ProvisioningState.Provisioning);

            await Assert.That(await WaitForAsync(async () =>
            {
                waiting = await provisioner.PeekAsync(SessionManager.DefaultBrowser);
                return waiting.Detail.Contains("holds the provisioning lock", StringComparison.Ordinal);
            })).IsTrue().Because($"the attempt never said that it waits for another process: {waiting.State} -- {waiting.Detail}");

            await Assert.That(waiting.State).IsEqualTo(ProvisioningState.Provisioning);
            await Assert.That(waiting.Detail).DoesNotContain("is being downloaded");
            await Assert.That(waiting.Detail).Contains("watching for its completion marker");

            await Assert.That(waiting.Detail).Contains(OneThatIsCalledNowWaits);

            // The waiting call says whose install it is, and claims no size.
            var told = SessionErrors.WaitsForTheDownload("browser_navigate", waiting);

            await Assert.That(told).StartsWith("This call waits for the session's browser: another BrowserAI process is installing chromium, and browser_navigate goes on by itself once that is there.");
            await Assert.That(told).DoesNotContain(BrowserProvisioner.DownloadSizeFor(SessionManager.DefaultBrowser));
        }
        finally
        {
            await claim.DisposeAsync();
        }
    }

    [Test]
    public async Task TheMutexNameIsPerBrowsersRootRatherThanPerBrowser()
    {
        // Keyed on the family alone, the loser of one root would wait for a marker that the winner writes
        // in another root.
        var oneRoot = BrowserProvisioner.MutexNameFor(@"C:\a\browsers", "chromium");
        var anotherRoot = BrowserProvisioner.MutexNameFor(@"C:\b\browsers", "chromium");
        var anotherBrowser = BrowserProvisioner.MutexNameFor(@"C:\a\browsers", "firefox");

        await Assert.That(oneRoot).IsNotEqualTo(anotherRoot);
        await Assert.That(oneRoot).IsNotEqualTo(anotherBrowser);

        // The mutex every installer over a root takes is held inside a browser's own one, so they are two.
        foreach (var browser in ProvisionedBrowsers.Families.Append(ProvisionedBrowsers.Shared))
        {
            await Assert.That(BrowserProvisioner.MutexNameFor(@"C:\a\browsers", browser))
                .IsNotEqualTo(BrowserProvisioner.MutexNameFor(@"C:\a\browsers", BrowserProvisioner.InstallerTurn));
        }

        // Global\ and never Local\: with a name per logon session, a Remote Desktop session and the
        // console could install into one folder at once.
        await Assert.That(oneRoot).StartsWith(LockScopes.GlobalPrefix);

        // Case-folded, because Windows paths are.
        await Assert.That(BrowserProvisioner.MutexNameFor(@"C:\A\Browsers", "Chromium")).IsEqualTo(oneRoot);

        // Another version of BrowserAI over the same root has to take the same mutex: SHA-256 of "C:\A\BROWSERS|CHROMIUM".
        await Assert.That(oneRoot).EndsWith("-C2CE6EA0AA538C7CC2EDF6400CB7C1D6");
    }

    [Test]
    public async Task TheInstallerInheritsNoDownloadHostAndNoStallTimeoutOverride()
    {
        var environment = ChildEnvironment.Build(
            [new KeyValuePair<string, string>(ChildLaunch.BrowsersPathVariable, @"C:\browsers")]);

        // Upstream's stall timeout per connection is 30 s. BrowserAI sets nothing, so it stays theirs.
        await Assert.That(environment.ContainsKey(BrowserProvisioner.UpstreamStallTimeoutVariable)).IsFalse();
        await Assert.That(BrowserProvisioner.UpstreamStallTimeout).IsEqualTo(TimeSpan.FromSeconds(30));

        // Upstream's retries rotate through its list of mirrors. A download host of our own would turn
        // five attempts into five at one server.
        foreach (var name in ChildEnvironment.Refused.Where(name => name.Contains("DOWNLOAD_HOST", StringComparison.Ordinal)))
        {
            await Assert.That(environment.ContainsKey(name)).IsFalse();
        }

        await Assert.That(environment[ChildLaunch.BrowsersPathVariable]).IsEqualTo(@"C:\browsers");
    }

    [Test]
    public async Task ARelativeBrowsersRootIsRefusedRatherThanResolved()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));

        // A relative PLAYWRIGHT_BROWSERS_PATH is resolved against INIT_CWD, which comes from whatever npm
        // ran last, and 430 MiB would land in a folder nobody chose.
        var refused = Assert.Throws<ArgumentException>(() =>
        {
            using var never = new BrowserProvisioner(RepositoryPayload.Layout, "browsers", log);
        });

        await Assert.That(refused!.Message).Contains("INIT_CWD");
    }

    /// <summary>Makes the double answer the tools it is asked for: it answers no tool a test did not set.</summary>
    private static void Answering(FakePlaywrightChild child)
    {
        child.Tools["browser_navigate"] = new FakeToolBehaviour
        {
            RawResult = """{"content":[{"type":"text","text":"Page URL: data:text/html,<h1>ok</h1>"}],"isError":false}""",
        };

        child.Tools["browser_get_config"] = new FakeToolBehaviour
        {
            RawResult = """{"content":[{"type":"text","text":"### Config the child resolved"}],"isError":false}""",
        };
    }

    /// <summary>A holder of the provisioning mutex that dies after its browser was complete costs nobody that browser.</summary>
    /// <remarks>
    /// The holder keeps the mutex while it fetches the helpers and removes old revisions, so it can die long
    /// after the browser was complete, and sessions may be running from it. A helper is missing here, or no
    /// install would start and nobody would take the mutex.
    /// </remarks>
    [Test]
    public async Task AnAbandonedMutexOverACompleteBrowserLeavesItAsItIs()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-abandoned-complete");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var program = Path.Combine(directory, "the-program.exe");

        await InstallationMarker.WriteAsync(directory);
        await File.WriteAllTextAsync(program, "not really a program");

        using var keepAlive = MachineMutex.Create(BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Chromium));

        await AbandonInAProbeAsync(BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Chromium), scratch.Path);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.SucceedingForAll(BrowserAiPaths.SharedComponentDirectoriesIn(root), TimeSpan.Zero)),
            PruneRevisions = static _ => Task.CompletedTask,
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        await Assert.That(File.Exists(program)).IsTrue();
    }

    /// <summary>
    /// What an install that died left is not removed when a session of an older version lies in it, and
    /// nothing is downloaded over it.
    /// </summary>
    [Test]
    public async Task AnAbandonedMutexOverAFolderWithASessionDeletesNothing()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-abandoned-session");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var guard = Path.Combine(directory, "mine", SessionLayout.LockFileName);
        var saved = Path.Combine(directory, "mine", SessionLayout.OutputFolderName, "saved.txt");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
        await File.WriteAllTextAsync(guard, "somebody's session");
        await File.WriteAllTextAsync(saved, "somebody's work");

        using var keepAlive = MachineMutex.Create(BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Chromium));

        await AbandonInAProbeAsync(BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Chromium), scratch.Path);

        var installs = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                installs++;
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero));
            },
            PruneRevisions = static _ => Task.CompletedTask,
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains($"was not downloaded: there is a BrowserAI session in '{directory}'");
        await Assert.That(installs).IsEqualTo(0);
        await Assert.That(File.Exists(guard)).IsTrue();
        await Assert.That(File.Exists(saved)).IsTrue();
    }

    [Test]
    public async Task AnAbandonedMutexOverAnUnmarkedTreeStillDeletesItAndInstallsAgain()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-abandoned-unmarked");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var residue = Path.Combine(directory, "half-extracted.bin");

        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(residue, "what a holder that died mid-extraction left behind");

        // The install empties the folder with one try for each file.
        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);

        // Kept open, because a named mutex goes with its last handle, and the next Create would make a
        // new one that was never abandoned.
        using var keepAlive = MachineMutex.Create(BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Chromium));

        await AbandonInAProbeAsync(BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Chromium), scratch.Path);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero)),
            PruneRevisions = _ => Task.CompletedTask,
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);

        // The remains of the unfinished install are gone.
        await Assert.That(File.Exists(residue)).IsFalse();
        await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    /// <summary>Abandons a named mutex: a probe takes it and is killed.</summary>
    /// <remarks>A mutex is taken only by a wait, and the suite blocks no thread of its own, so a probe does it.</remarks>
    private static async Task AbandonInAProbeAsync(string name, string scratch)
    {
        var ready = Path.Combine(scratch, "abandoning-holder.json");
        int pid;
        long created;

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"), scratch, "session-hold-named", name, ready);

            var report = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

            if ((string?)report["acquisition"] is not nameof(MutexAcquisition.Acquired))
            {
                throw new InvalidOperationException(
                    $"The probe that was to abandon '{name}' reported '{report["acquisition"]}', so the mutex is not held by it and this test would measure the wrong branch.");
            }

            pid = (int)report["pid"]!;
            created = ProcessIdentity.CreationTimeOf(pid);

            // Only a process that ends without releasing it leaves a mutex abandoned.
            ProcessIdentity.Terminate(pid, created);
        }

        await WaitUntilAsync(() => !ProcessIdentity.IsAlive(pid, created), $"the probe that was to abandon '{name}' still ran after it was ended", TestDefaults.ProcessHang);
    }

    /// <summary>Lays down what an install that is stopped halfway leaves, and waits until nobody else has it open.</summary>
    private static async Task HalfABrowserAsync(string directory)
    {
        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "chrome.exe"), "not really a browser");
        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);
    }

    /// <summary>The browsers root as the second of two BrowserAIs spells it: as it is, or through a link that is made for it.</summary>
    private static async Task<string> SpelledAsync(string root, bool throughALink)
    {
        if (!throughALink)
        {
            return root;
        }

        var link = root + "-by-another-name";

        _ = Directory.CreateDirectory(root);
        await PathAliases.JunctionAsync(link, root);
        return link;
    }

    private static ProvisioningTimers Quick() => new()
    {
        Poll = TimeSpan.FromMilliseconds(20),

        // Only a hang detector: no test here asserts that it fires.
        StallCap = TestDefaults.ProcessHang,
    };

    /// <summary>Calls something until its answer satisfies a condition, or the hang detector is out.</summary>
    private static async Task<string> Eventually(
        Func<Task<string>> call,
        Func<string, bool> until,
        [CallerArgumentExpression(nameof(until))] string what = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        var last = string.Empty;

        return await WaitForAsync(async () => until(last = await call()), TestDefaults.ProcessHang, what, file, line)
            ? last
            : throw new TimeoutException($"No answer satisfied `{what}` within {TestDefaults.ProcessHang}. The last one was: {last}");
    }

    /// <summary>Waits until the default browser's install has ended, asking in a way that tells nobody about a failure.</summary>
    private static async Task<string> EndedAsync(BrowserProvisioner provisioner) =>
        await Eventually(
            async () => (await provisioner.PeekAsync(SessionManager.DefaultBrowser)).State.ToString(),
            state => state is not nameof(ProvisioningState.Provisioning));

    private static JsonObject Init(RigSessionEnvironment sessions, string name) => new()
    {
        ["directory"] = Path.Combine(sessions.Root, name),
        ["purpose"] = "a session created while the browser is still downloading",
        ["headed"] = false,
        ["transcript"] = false,
        ["captureNetwork"] = false,
        ["idleMinutes"] = 10,
    };

    private static JsonObject Navigate(string directory) => new()
    {
        ["url"] = "data:text/html,<h1>ok</h1>",
        ["session"] = directory,
        ["why"] = "the suite exercising this call",
    };

    /// <summary>The download sizes the product quotes at a caller are the figures the knowledge base publishes.</summary>
    /// <remarks>
    /// A new browser revision changes the sizes on upstream's schedule, and a caller would go on reading
    /// an old number. The sentences in <c>internals/facts/playwright-files.md</c> are the
    /// anchors, so rewording them fails this test on purpose.
    /// </remarks>
    [Test]
    public async Task TheQuotedFirstRunDownloadSizeIsTheFigureTheKnowledgeBasePublishes()
    {
        var article = await File.ReadAllTextAsync(Path.Combine(
            RepositoryLayout.Root.FullName, "internals", "facts", "playwright-files.md"));

        var chromium = ChromiumDownloadTotal().Match(article);
        var firefox = FirefoxDownloadTotal().Match(article);

        await Assert.That(chromium.Success)
            .IsTrue()
            .Because(
                "internals/facts/playwright-files.md no longer holds the sentence with the size of the Chromium download, "
                + "which this test reads by its words.");

        await Assert.That(firefox.Success)
            .IsTrue()
            .Because(
                "internals/facts/playwright-files.md no longer holds the row with the total of the Firefox download, which "
                + "this test reads by its words.");

        await Assert.That(BrowserProvisioner.FirstRunDownloadBytes[ProvisionedBrowsers.Chromium])
            .IsEqualTo(Bytes(chromium))
            .Because(
                "BrowserProvisioner.FirstRunDownloadBytes tells a caller how much the first Chromium download is, and "
                + "internals/facts/playwright-files.md says how to measure it. Measure again and change both.");

        await Assert.That(BrowserProvisioner.FirstRunDownloadBytes[ProvisionedBrowsers.Firefox])
            .IsEqualTo(Bytes(firefox))
            .Because(
                "BrowserProvisioner.FirstRunDownloadBytes tells a caller how much the first Firefox download is, and "
                + "internals/facts/playwright-files.md says how to measure it. Measure again and change both.");

        // The text a caller reads, too, because the formatting can change on its own.
        await Assert.That(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Chromium))
            .IsEqualTo($"{chromium.Groups["mb"].Value} MB");

        await Assert.That(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Firefox))
            .IsEqualTo($"{firefox.Groups["mb"].Value} MB");

        // The control: the two anchors read a number, and not the same one twice.
        await Assert.That(Bytes(chromium)).IsNotEqualTo(Bytes(firefox));
        await Assert.That(Bytes(chromium)).IsGreaterThan(0);
    }

    /// <summary>The byte count one anchor published, without its thousands separators.</summary>
    private static long Bytes(Match match) =>
        long.Parse(match.Groups["bytes"].Value.Replace(",", string.Empty, StringComparison.Ordinal), CultureInfo.InvariantCulture);

    /// <summary>The Chromium download as the article states it: the bytes, and the rounded MB.</summary>
    [GeneratedRegex(
        @"by exact `content-length` from the CDN: (?<mb>[\d.]+)\s+MB\s+down\.\*\*.*?=\s*\*\*(?<bytes>[\d,]+) B\*\*",
        RegexOptions.Singleline)]
    private static partial Regex ChromiumDownloadTotal();

    /// <summary>The Firefox download, as the article's table totals it.</summary>
    [GeneratedRegex(@"\|\s*\*\*total\*\*\s*\|\s*\*\*(?<bytes>[\d,]+) B = (?<mb>[\d.]+) MB\*\*")]
    private static partial Regex FirefoxDownloadTotal();
}
