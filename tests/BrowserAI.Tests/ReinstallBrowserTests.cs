// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// <c>browserai_reinstall_browser</c> is refused while a session holds the browsers, waits for
/// another reinstall or a running download, never kills anything, and deletes the old tree before
/// it downloads the new one.
/// </summary>
/// <remarks>
/// Every session on the machine shares the browser install, so there is no force argument. The
/// delete is the product's own and only the download is a double.
/// <see cref="FirstRunProvisioningTests"/> does the real download.
/// </remarks>
internal sealed class ReinstallBrowserTests
{
    /// <summary>The probe executable, which holds a claim from another process.</summary>
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>The one argument the tool takes.</summary>
    private static readonly string[] TheOnlyArgument = ["browser"];

    /// <summary>The family every test of this class reinstalls, which is the one the rig seeds.</summary>
    private static JsonObject Chromium => new() { ["browser"] = ProvisionedBrowsers.Chromium };

    [Test]
    public async Task ItDeletesTheTreeAndDownloadsItAgainWhenNothingIsRunning()
    {
        var installs = 0;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            // No default session: a reinstall is refused while any session is open, so with the rig's
            // own session this would test the refusal and not the delete.
            opensDefaultSession: false,
            installer: (_, root) =>
            {
                Interlocked.Increment(ref installs);
                return FakeInstaller.Succeeding(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), TimeSpan.Zero);
            },
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // This wait has to come before the marker is written below. `Ensure` returns before its
        // installer runs, and `WaitAsync` returns at once on a complete tree, so a wait after the
        // marker would not join an install still in flight, and that install would then be counted.
        _ = await sessions.Environment.Provisioner.WaitAsync(SessionManager.DefaultBrowser);

        // And then for the mutex, which WaitAsync does not answer for (see
        // WaitUntilNoInstallIsInFlightAsync): a reinstall waits while an install holds it.
        await WaitUntilNoInstallIsInFlightAsync(sessions.Environment.Paths.BrowsersDirectory);

        // A complete tree with a file in it that must not survive, so "the directory exists
        // afterwards" cannot pass for "it was replaced".
        var stale = Path.Combine(sessions.ChromiumDirectory, "stale-from-the-old-install.bin");
        _ = Directory.CreateDirectory(sessions.ChromiumDirectory);
        await File.WriteAllTextAsync(stale, new string('x', 4096));
        await InstallationMarker.WriteAsync(sessions.ChromiumDirectory);
        await UntilOthersLetGoOfTheBrowsersAsync(sessions);

        var before = Volatile.Read(ref installs);
        var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium);
        var text = TextOf(answer);

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true);
        await Assert.That(text).Contains("Re-provisioned");

        // Deleted, not merely written over: the old file is gone and the marker of the new install
        // is there.
        await Assert.That(File.Exists(stale)).IsFalse();
        await Assert.That(Volatile.Read(ref installs) - before).IsEqualTo(1);
        await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();

        // The size it removed is reported, because the caller should see what a delete cost.
        await Assert.That(text).Contains("MiB");

        // What it tried out in the folder for downloads before the delete has gone again.
        var downloads = BrowserProvisioner.DownloadDirectoryOf(sessions.Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium);

        await Assert.That(string.Join("|", Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(downloads)!, "*", SearchOption.AllDirectories))).IsEqualTo(downloads);
        await Assert.That(Directory.EnumerateDirectories(sessions.Environment.Paths.BrowsersDirectory, "*.tmp")).IsEmpty();
    }

    /// <summary>
    /// A BrowserAI whose own files are incomplete or cannot be read, or that cannot write where a browser is downloaded
    /// to, could delete a browser and not install one. So it deletes nothing and names the file or the folder.
    /// </summary>
    /// <param name="target">What is to be installed again.</param>
    /// <param name="fault">What stops an installer.</param>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium, "no cli.js")]
    [Arguments(ProvisionedBrowsers.Shared, "no cli.js")]
    [Arguments(ProvisionedBrowsers.Chromium, "an empty cli.js")]
    [Arguments(ProvisionedBrowsers.Shared, "an empty cli.js")]
    [Arguments(ProvisionedBrowsers.Chromium, "an empty node.exe")]
    [Arguments(ProvisionedBrowsers.Shared, "an empty node.exe")]
    [Arguments(ProvisionedBrowsers.Chromium, "no coreBundle.js")]
    [Arguments(ProvisionedBrowsers.Shared, "no coreBundle.js")]
    [Arguments(ProvisionedBrowsers.Chromium, "an empty coreBundle.js")]
    [Arguments(ProvisionedBrowsers.Shared, "an empty coreBundle.js")]
    [Arguments(ProvisionedBrowsers.Chromium, "no oopBrowserDownload.js")]
    [Arguments(ProvisionedBrowsers.Shared, "no oopBrowserDownload.js")]
    [Arguments(ProvisionedBrowsers.Chromium, "a cli.js that somebody holds")]
    [Arguments(ProvisionedBrowsers.Shared, "a cli.js that somebody holds")]
    [Arguments(ProvisionedBrowsers.Chromium, "a script behind cli.js that somebody holds")]
    [Arguments(ProvisionedBrowsers.Chromium, "a file where the downloads go")]
    [Arguments(ProvisionedBrowsers.Shared, "a file where the downloads go")]
    [Arguments(ProvisionedBrowsers.Chromium, "no right to write a download")]
    [Arguments(ProvisionedBrowsers.Shared, "no right to write a download")]
    [Arguments(ProvisionedBrowsers.Chromium, "no right to make the folder for a download again")]
    [Arguments(ProvisionedBrowsers.Shared, "no right to make the folder for a download again")]
    [Arguments(ProvisionedBrowsers.Chromium, "no right to make the folder of a browser")]
    [Arguments(ProvisionedBrowsers.Shared, "no right to make the folder of a browser")]
    public async Task ItDeletesNothingWhenNoInstallerCouldFollow(string target, string fault)
    {
        using var scratch = await ScratchDirectory.CreateAsync("reinstall-incomplete-payload");

        var payload = await ScriptedPayload.CreateAsync(Path.Combine(scratch.Path, "payload"), "// Never run here.");
        var installs = 0;

        // The test takes one of its files away or changes it, with one try.
        await KeptOnRed.WaitUntilOthersLetGoAsync(payload.Root);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            opensDefaultSession: false,
            installer: (_, root) =>
            {
                Interlocked.Increment(ref installs);
                return FakeInstaller.SucceedingForAll([Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), .. BrowserAiPaths.SharedComponentDirectoriesIn(root)], TimeSpan.Zero);
            },
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) },
            payload: payload);

        var browsers = sessions.Environment.Paths.BrowsersDirectory;
        string[] directories = [sessions.ChromiumDirectory, .. BrowserAiPaths.SharedComponentDirectoriesIn(browsers)];

        foreach (var directory in directories)
        {
            await InstallationMarker.WriteAsync(directory);
        }

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var downloads = BrowserProvisioner.DownloadDirectoryOf(browsers, target is ProvisionedBrowsers.Shared ? ProvisionedBrowsers.SharedInstallTarget : target);
        var kept = Path.Combine(downloads, "of-another-download.zip");
        var named = payload.PlaywrightMcpCli;
        var held = default(string);

        switch (fault)
        {
            case "no cli.js":
                File.Delete(payload.PlaywrightMcpCli);
                break;

            case "an empty cli.js":
                await File.WriteAllBytesAsync(payload.PlaywrightMcpCli, []);
                break;

            case "no coreBundle.js":
                named = payload.PlaywrightFiles.Single(static file => file.EndsWith("coreBundle.js", StringComparison.Ordinal));
                File.Delete(named);
                break;

            case "no oopBrowserDownload.js":
                named = payload.PlaywrightFiles.Single(static file => file.EndsWith("oopBrowserDownload.js", StringComparison.Ordinal));
                File.Delete(named);
                break;

            case "an empty coreBundle.js":
                named = payload.PlaywrightFiles.Single(static file => file.EndsWith("coreBundle.js", StringComparison.Ordinal));
                await File.WriteAllBytesAsync(named, []);
                break;

            case "an empty node.exe":
                // In the payload that folder is a link to the real one.
                named = payload.NodeExecutable;
                Directory.Delete(Path.GetDirectoryName(named)!);
                _ = Directory.CreateDirectory(Path.GetDirectoryName(named)!);
                await File.WriteAllBytesAsync(named, []);
                break;

            case "a cli.js that somebody holds":
                held = named;
                break;

            case "a script behind cli.js that somebody holds":
                held = named = Path.Combine(Path.GetDirectoryName(payload.BrowsersManifest)!, "lib", "loaded-by-cli.js");
                _ = Directory.CreateDirectory(Path.GetDirectoryName(held)!);
                await File.WriteAllTextAsync(held, "// Never run here.");
                break;

            case "a file where the downloads go":
                named = downloads;
                await File.WriteAllTextAsync(Path.GetDirectoryName(downloads)!, "not a folder");
                break;

            default:
                named = downloads;
                _ = Directory.CreateDirectory(downloads);
                await File.WriteAllTextAsync(kept, "half an archive");
                break;
        }

        using var denial = fault switch
        {
            "no right to write a download" => DirectoryDenial.Apply(downloads, FileSystemRights.CreateFiles, InheritanceFlags.None, PropagationFlags.None),

            // An installer empties the folder by deleting it, and makes it again.
            "no right to make the folder for a download again" => DirectoryDenial.Apply(Path.GetDirectoryName(downloads)!, FileSystemRights.CreateDirectories, InheritanceFlags.None, PropagationFlags.None),
            "no right to make the folder of a browser" => DirectoryDenial.Apply(browsers, FileSystemRights.CreateDirectories, InheritanceFlags.None, PropagationFlags.None),
            _ => null,
        };

        // Its size and its date can still be read.
        await using var holder = held is null
            ? null
            : await TestFiles.OpenAloneAsync(held, FileAccess.Read);

        var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = target });
        var text = TextOf(answer);

        await Assert.That((bool?)answer["isError"]).IsTrue().Because(text);
        await Assert.That(text).StartsWith("browserai_reinstall_browser was not run and nothing was changed: ");
        await Assert.That(text).Contains(named);
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(0);
        await Assert.That(File.Exists(kept)).IsEqualTo(denial is not null);

        foreach (var directory in directories)
        {
            await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
        }
    }

    [Test]
    public async Task ItRefusesWhileSomethingIsRunningFromTheTreeAndNamesTheSessionThatIsOpen()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var session = Path.Combine(sessions.Root, "holds-a-browser");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the session a reinstall must refuse to act around",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // A real process whose image path is inside the browsers root, which is the only property the
        // product matches on: an image name would find the user's own Chrome. The helper returns once
        // the product's own enumeration can see it.
        using var scope = new JobObjectScope();
        var (running, planted) = await PlantedProcess.StartInAsync(
            scope,
            Path.Combine(sessions.ChromiumDirectory, "chrome-win64"),
            sessions.ChromiumDirectory);

        var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium);
        var text = TextOf(answer);

        await Assert.That((bool?)answer["isError"]).IsTrue();

        // It names what is live. A model told only that something is busy has nothing to act on.
        await Assert.That(text).Contains(session);
        await Assert.That(text).Contains("no force option");

        // Nothing was killed and nothing was deleted.
        await Assert.That(ProcessIdentity.IsAlive(running.Id, ProcessIdentity.CreationTimeOf(running.Id))).IsTrue();
        await Assert.That(File.Exists(planted)).IsTrue();
    }

    [Test]
    public async Task ItReportsWhatWouldNotDeleteRatherThanDownloadingOnTopOfIt()
    {
        var installs = 0;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            // No default session: an open one refuses the call, and this is about the delete.
            opensDefaultSession: false,
            installer: (_, root) =>
            {
                Interlocked.Increment(ref installs);
                return FakeInstaller.Succeeding(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), TimeSpan.Zero);
            },
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // Before the marker is written, because `WaitAsync` returns at once on a complete tree and
        // would not join an install still in flight.
        _ = await sessions.Environment.Provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await WaitUntilNoInstallIsInFlightAsync(sessions.Environment.Paths.BrowsersDirectory);

        await InstallationMarker.WriteAsync(sessions.ChromiumDirectory);

        var held = Path.Combine(sessions.ChromiumDirectory, "held-open.bin");
        var free = Path.Combine(sessions.ChromiumDirectory, "held-by-nobody.bin");

        await File.WriteAllTextAsync(free, "goes with the rest");
        await UntilOthersLetGoOfTheBrowsersAsync(sessions);

        var before = Volatile.Read(ref installs);

        // FileShare.None, so the delete meets a file it cannot remove. No process runs from the tree,
        // so the check before the delete passes and the delete is what fails.
        await using (var _ = new FileStream(held, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
        {
            var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium);
            var text = TextOf(answer);

            await Assert.That((bool?)answer["isError"]).IsTrue();
            await Assert.That(text).Contains(held);
            await Assert.That(text).Contains("was only partly removed");

            // What is left counts as no install, so that a later call downloads the browser again.
            await Assert.That(File.Exists(free)).IsFalse();
            await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsFalse();

            // Downloading on top of a tree that would not delete leaves a directory half old and half new
            // with an INSTALLATION_COMPLETE over it, and every later check stops at that marker.
            await Assert.That(Volatile.Read(ref installs) - before).IsEqualTo(0);
        }
    }

    /// <summary>
    /// A reinstall that cannot take away the file that marks an install as complete deletes nothing else
    /// of it either.
    /// </summary>
    /// <remarks>
    /// Whatever keeps that file open lets go of it later. With the programs deleted and the file still
    /// there, every check after that would call the browser installed, and it could never start.
    /// </remarks>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Shared)]
    public async Task AReinstallThatCannotTakeTheMarkerAwayLeavesTheInstallAsItWas(string target)
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = target == ProvisionedBrowsers.Shared ? (await SharedDirectoriesInAsync(sessions))[0] : sessions.ChromiumDirectory;
        var marker = Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker);
        var program = Path.Combine(directory, "the-program.exe");

        await File.WriteAllTextAsync(program, "not really a program");

        await using (var _ = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 4096, FileOptions.Asynchronous))
        {
            var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = target });
            var text = TextOf(answer);

            await Assert.That((bool?)answer["isError"]).IsTrue().Because(text);
            await Assert.That(text).Contains("was left as it was, and nothing was downloaded");
            await Assert.That(text).Contains(marker);
        }

        await Assert.That(File.Exists(marker)).IsTrue();
        await Assert.That(File.Exists(program)).IsTrue();
    }

    /// <summary>
    /// A session that an older version let somebody make in a browser's folder is not deleted with that
    /// browser, whether the browser is there, was never finished, or is one of the shared programs.
    /// </summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Shared)]
    public async Task AReinstallDeletesNoFolderWithASessionInIt(string target)
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = target == ProvisionedBrowsers.Shared ? (await SharedDirectoriesInAsync(sessions))[^1] : sessions.ChromiumDirectory;
        var session = Path.Combine(directory, "mine", SessionLayout.LockFileName);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(session)!);
        await File.WriteAllTextAsync(session, "somebody's session");

        var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = target });
        var text = TextOf(answer);

        await Assert.That((bool?)answer["isError"]).IsTrue().Because(text);
        await Assert.That(text).Contains($"nothing was changed: there is a BrowserAI session in '{directory}'");
        await Assert.That(File.Exists(session)).IsTrue();
        await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    /// <summary>
    /// The install after a reinstall also brings a helper that is missing, and does nothing at all while a session lies
    /// in that helper's folder. So the reinstall is refused before it deletes the browser, which works without the helper.
    /// </summary>
    [Test]
    public async Task ASessionInTheFolderOfAMissingHelperRefusesAReinstallBeforeItDeletesTheBrowser()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var helper = (await SharedDirectoriesInAsync(sessions))[0];
        var session = await MovedSession.LayDownAsync(Path.Combine(helper, "mine"));
        var program = Path.Combine(sessions.ChromiumDirectory, "the-program.exe");

        File.Delete(Path.Combine(helper, BrowsersManifest.InstallationCompleteMarker));
        await File.WriteAllTextAsync(program, "not really a program");

        var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium);
        var text = TextOf(answer);

        await Assert.That((bool?)answer["isError"]).IsTrue().Because(text);
        await Assert.That(text).Contains($"nothing was changed: there is a BrowserAI session in '{helper}'");
        await Assert.That(File.Exists(program)).IsTrue();
        await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
        await Assert.That(session.IsWhole).IsTrue();
    }

    /// <summary>
    /// A shared component of which a file will not go ends the reinstall there: nothing is downloaded after that, so the
    /// component behind it stays, which a Firefox needs to start.
    /// </summary>
    [Test]
    public async Task AReinstallOfTheSharedComponentsStopsAtTheFirstOneThatDoesNotGoWhole()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var shared = await SharedDirectoriesInAsync(sessions);
        var held = Path.Combine(shared[0], "held-open.bin");
        var program = Path.Combine(shared[1], "the-program.exe");

        await File.WriteAllTextAsync(program, "not really a program");

        await using (var _ = new FileStream(held, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
        {
            var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = ProvisionedBrowsers.Shared });
            var text = TextOf(answer);

            await Assert.That((bool?)answer["isError"]).IsTrue().Because(text);
            await Assert.That(text).Contains(held);
        }

        await Assert.That(File.Exists(Path.Combine(shared[0], BrowsersManifest.InstallationCompleteMarker))).IsFalse();
        await Assert.That(File.Exists(program)).IsTrue();
        await Assert.That(File.Exists(Path.Combine(shared[1], BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    /// <summary>
    /// A program that runs out of a tree while no session is open is named with its path, and nothing is
    /// deleted or ended. For the shared programs that goes for every one of their folders.
    /// </summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Shared)]
    public async Task AReinstallNamesTheProgramThatRunsFromATreeNoSessionClaims(string target)
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directories = target == ProvisionedBrowsers.Shared ? await SharedDirectoriesInAsync(sessions) : [sessions.ChromiumDirectory];

        using var scope = new JobObjectScope();
        var (running, _) = await PlantedProcess.StartInAsync(scope, Path.Combine(directories[^1], "in-use"), directories[^1]);

        // As Windows spells its path, which can differ from the test's own spelling in the drive letter.
        var seen = BrowserProcesses.RunningFrom(directories[^1]).Single(one => one.ProcessId == running.Id).ImagePath;

        var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = target });
        var text = TextOf(answer);

        await Assert.That((bool?)answer["isError"]).IsTrue().Because(text);
        await Assert.That(text).IsEqualTo(
            SessionErrors.UnattributableBrowserRunning(SessionToolSurface.ReinstallBrowser, string.Join("' and '", directories), [(running.Id, seen)]));
        await Assert.That(ProcessIdentity.IsAlive(running.Id, ProcessIdentity.CreationTimeOf(running.Id))).IsTrue();

        foreach (var directory in directories)
        {
            await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
        }
    }

    /// <summary>
    /// A reinstall deletes nothing while another process is installing into the tree.
    /// </summary>
    /// <remarks>
    /// An installer is <c>node.exe</c> out of the payload folder, writing into the browser tree, so the
    /// check for processes running from that tree cannot see it. Without the claim, the reinstall
    /// deletes half-extracted files, the installer then marks what is left as complete, and every
    /// launch fails with <c>spawn EFTYPE</c> from then on. The mutex held here is the one a real
    /// installer holds.
    /// </remarks>
    [Test]
    public async Task ItDeletesNothingWhileAnotherProcessIsInstallingIntoTheTree()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("reinstall-while-installing");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var beingExtracted = Path.Combine(directory, "being-extracted.bin");

        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(beingExtracted, "the other process's half-written tree");

        await using var claim = await ProvisioningClaim.TakeAsync(root, ProvisionedBrowsers.Chromium);

        await Assert.That(claim.Held).IsTrue();

        var installs = 0;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20), StallCap = TestDefaults.ProcessHang })
        {
            StartInstaller = (_, installRoot) =>
            {
                Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(Path.Combine(installRoot, RigSessionEnvironment.ChromiumDirectoryName), TimeSpan.Zero));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        var outcome = await provisioner.ReinstallAsync(SessionManager.DefaultBrowser);

        // The other process's files are still there.
        await Assert.That(File.Exists(beingExtracted)).IsTrue();
        await Assert.That(outcome.RemovedBytes).IsEqualTo(0);
        await Assert.That(outcome.Failures).IsEmpty();

        // And nothing was downloaded on top of them: that would make a tree that is neither install.
        await Assert.That(installs).IsEqualTo(0);

        // And the caller is told.
        await Assert.That(outcome.Deleted).IsFalse();
        await Assert.That(outcome.Status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(outcome.Status.Detail).Contains("nothing was deleted");
        await Assert.That(outcome.Status.Detail).Contains(SessionManager.DefaultBrowser);
    }

    /// <summary>
    /// An open session refuses a reinstall by itself, with no browser running out of the tree at all:
    /// the browser that session starts next would land in a tree that is being removed.
    /// </summary>
    [Test]
    public async Task ItRefusesWhileASessionIsOpenEvenWithNothingRunningFromTheTree()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var session = Path.Combine(sessions.Root, "open-but-not-launched");

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "open, with no browser process of its own",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        // The control: nothing is running out of the tree.
        await Assert.That(BrowserProcesses.RunningFrom(sessions.ChromiumDirectory)).IsEmpty();

        var refused = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium);
        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(text);
        await Assert.That(text).Contains(session);

        // It must not claim that no new session can start: this call did not get the claim, so nothing
        // stops a second session from starting.
        await Assert.That(text.Contains("no new session can start meanwhile", StringComparison.Ordinal)).IsFalse();

        await Assert.That(text).Contains("Nothing was changed and nothing was terminated.");
        await Assert.That(text).Contains("A session of either browser holds these installs until its browser is closed.");
        await Assert.That(text).Contains($"Call {SessionToolSurface.Close} on each of them");
    }

    /// <summary>
    /// A second reinstall changes nothing while the first holds the browsers root, waits for its end
    /// and then runs. Side by side, the second's delete would land inside the first's extraction.
    /// </summary>
    [Test]
    public async Task ASecondReinstallWaitsForTheFirstAndThenRuns()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        using var claim = (await MaintenanceLock.TryTakeExclusiveAsync(sessions.Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium)).Lock;

        await Assert.That(claim).IsNotNull();

        var (value, waitsFor) = await AskAndWaitAsync(rig, clock, SessionToolSurface.ReinstallBrowser, Chromium);

        await Assert.That(waitsFor).StartsWith(
            "This call waits for another call's reinstall of a browser to end, because nothing can use this machine's browsers while they are replaced, and browserai_reinstall_browser goes on by itself after that.");

        // The log names the holder by its pid and start time.
        await Assert.That(rig.Logs.Records.Any(static record => record.Message.Contains($"is reinstalling '{ProvisionedBrowsers.Chromium}'", StringComparison.Ordinal))).IsTrue();

        // The tree is untouched for as long as it waits.
        await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();

        claim!.Dispose();

        var (text, isError) = await ResultAsync(rig, clock, value);

        await Assert.That(isError).IsFalse().Because(text);
        await Assert.That(text).Contains("Re-provisioned");
    }

    /// <summary>
    /// <c>browserai_init</c> and <c>browserai_resume</c> both wait while a reinstall holds the browsers
    /// root, make nothing meanwhile, and open their sessions by themselves after it.
    /// </summary>
    /// <remarks>
    /// Only a claim held across the whole reinstall can do this: a check that nothing runs from the
    /// tree is out of date as soon as another process opens a session.
    /// </remarks>
    [Test]
    public async Task InitAndResumeBothWaitForAReinstallAndThenOpenTheirSessions()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // A session nobody has open: every open one holds the browsers root shared, and the reinstall
        // below could not run beside it.
        var kept = SessionPath.For(Path.Combine(sessions.Root, "resumable-and-held-by-nobody"));

        _ = Directory.CreateDirectory(kept.FullPath);

        await using (var made = (await SessionLock.TryAcquireAsync(
            kept,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a session that exists so resume has something to name" },
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)).Acquired!)
        {
            await Assert.That(made).IsNotNull();
        }

        using var claim = (await MaintenanceLock.TryTakeExclusiveAsync(sessions.Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium)).Lock;

        await Assert.That(claim).IsNotNull();

        var created = Path.Combine(sessions.Root, "not-made-before-the-reinstall-is-over");
        var (init, initWaitsFor) = await AskAndWaitAsync(rig, clock, SessionToolSurface.Init, Opening(created, "purpose"));
        var (resume, resumeWaitsFor) = await AskAndWaitAsync(rig, clock, SessionToolSurface.Resume, Opening(kept.FullPath, "why"));

        await Assert.That(initWaitsFor).Contains(" and browserai_init goes on by itself after that.");
        await Assert.That(resumeWaitsFor).Contains(" and browserai_resume goes on by itself after that.");

        // Nothing is created or opened while they wait.
        await Assert.That(Directory.Exists(created)).IsFalse();
        await Assert.That(sessions.SessionChildren).IsEmpty();

        claim!.Dispose();

        foreach (var value in new[] { init, resume })
        {
            var (text, isError) = await ResultAsync(rig, clock, value);

            await Assert.That(isError).IsFalse().Because(text);
        }

        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
        await Assert.That(await sessions.BrowsersAreFreeAsync()).IsFalse();
    }

    /// <summary>
    /// What is wrong with a call, and what it is held back for, is said at once while a reinstall
    /// runs: its caller does not wait for minutes to be told that it did not go through.
    /// </summary>
    [Test]
    public async Task WhatIsWrongOrHeldBackIsSaidAtOnceWhileAReinstallRuns()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        using var claim = (await MaintenanceLock.TryTakeExclusiveAsync(sessions.Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium)).Lock;

        await Assert.That(claim).IsNotNull();

        var directory = Path.Combine(sessions.Root, "holds-a-letter");

        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "letter.txt"), "a person's");

        var withoutAPurpose = Opening(directory, "purpose");

        _ = withoutAPurpose.Remove("purpose");

        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.Init, withoutAPurpose))).Contains("'purpose'");
        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.Init, Opening(directory, "purpose")))).StartsWith(SettingsHoldBack.HeldBackOnce);
        await Assert.That((bool?)(await CallAsync(rig, SessionToolSurface.Resume, Opening(directory, "why")))["isError"]).IsTrue();
        await Assert.That((bool?)(await CallAsync(rig, SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = "a browser nobody ships" }))["isError"]).IsTrue();

        // The same init again was told, so it waits.
        var (value, _) = await AskAndWaitAsync(rig, clock, SessionToolSurface.Init, Opening(directory, "purpose"));

        claim!.Dispose();

        var (text, isError) = await ResultAsync(rig, clock, value);

        await Assert.That(isError).IsFalse().Because(text);
    }

    /// <summary>
    /// A client that goes while its call waits for a reinstall ends the wait: nothing is made for it,
    /// and whoever has the value is told so.
    /// </summary>
    [Test]
    public async Task AClientThatGoesEndsItsWaitForTheReinstall()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var host = await SessionHostRig.StartAsync(sessions);

        using var claim = (await MaintenanceLock.TryTakeExclusiveAsync(sessions.Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium)).Lock;

        await Assert.That(claim).IsNotNull();

        var leaving = await host.ConnectAsync("the client that goes");
        var next = await host.ConnectAsync("the next client");
        var directory = Path.Combine(sessions.Root, "nobody-is-left-to-open-it-for");

        var asked = new Dictionary<int, string>();

        foreach (var (tool, arguments) in new[]
        {
            (SessionToolSurface.Init, Opening(directory, "purpose")),
            (SessionToolSurface.ReinstallBrowser, Chromium),
        })
        {
            asked.Add(await leaving.Client.BeginAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments }), tool);
            await WaitUntilAsync(() => WaitsIn(host.Logs, tool) is 1, $"'{tool}' never waited for the browsers");
        }

        clock.Advance(RelayConstants.AnswerWithin);

        var values = (await leaving.Client.AwaitManyAsync(asked.Keys))
            .ToDictionary(answer => asked[answer.Id], static answer => (string)JsonNode.Parse(TextOf(answer.Envelope["result"]!.AsObject()))!["call"]!);

        await leaving.EndAsync();

        foreach (var (tool, value) in values)
        {
            await Assert.That(TextOf(await next.CallAsync(SessionToolSurface.WaitForResult, new JsonObject { [SessionToolSurface.CallParameter] = value })))
                .IsEqualTo(SessionErrors.TheClientWentWhileTheCallWaited(tool));
        }

        await Assert.That(Directory.Exists(directory)).IsFalse();
        await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    /// <summary>
    /// A reinstall waits for an install that is running, deletes nothing of what that writes, keeps
    /// nobody else from the browsers meanwhile, and then runs.
    /// </summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Shared)]
    public async Task AReinstallWaitsForADownloadThatIsRunningAndThenRuns(string target)
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        string value;
        string waitsFor;

        await using (var installing = await ProvisioningClaim.TakeAsync(sessions.Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium))
        {
            await Assert.That(installing.Held).IsTrue();

            (value, waitsFor) = await AskAndWaitAsync(rig, clock, SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = target });

            await Assert.That(waitsFor).IsEqualTo(
                "This call waits for a browser download that is running to end, because a reinstall would delete what it writes, and browserai_reinstall_browser goes on by itself after that.");
            await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();

            // It looks every second and holds the browsers only while it looks.
            await WaitUntilAsync(sessions.BrowsersAreFreeAsync, "a reinstall that only waits keeps the browsers to itself");
        }

        var (text, isError) = await ResultAsync(rig, clock, value);

        await Assert.That(isError).IsFalse().Because(text);
        await Assert.That(text).Contains($"Re-provisioned {target}");
    }

    /// <summary>
    /// A reinstall waits for the browser of a closed session to end, and does not name that session:
    /// its caller has nothing left to close.
    /// </summary>
    [Test]
    public async Task AReinstallWaitsForTheBrowserOfAClosedSessionAndThenRuns()
    {
        var clock = new ManualClock();
        var browserHasClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await InstalledAsync(clock, child =>
        {
            child.Tools["browser_navigate"] = new FakeToolBehaviour();
            child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = browserHasClosed.Task };
        });
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var session = Path.Combine(sessions.Root, "closed-and-still-ending");

        await Assert.That((bool?)(await CallAsync(rig, SessionToolSurface.Init, Opening(session, "purpose")))["isError"]).IsNotEqualTo(true);
        await Assert.That((bool?)(await CallAsync(rig, "browser_navigate", new JsonObject { ["session"] = session, ["why"] = "the call that starts the browser", ["url"] = "data:text/html,ok" }))["isError"]).IsNotEqualTo(true);

        _ = await rig.Client.BeginAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Close,
            ["arguments"] = new JsonObject { ["session"] = session, ["why"] = "making room for the reinstall" },
        });
        await WaitUntilAsync(
            () => sessions.SessionChildren.Single().ToolCallsReceived.Contains(LiveSession.BrowserCloseTool),
            "the close never reached the browser");

        string value;

        try
        {
            (value, var waitsFor) = await AskAndWaitAsync(rig, clock, SessionToolSurface.ReinstallBrowser, Chromium);

            await Assert.That(waitsFor).IsEqualTo("This call waits for the browser of a closed session to end, and browserai_reinstall_browser goes on by itself after that.");
        }
        finally
        {
            // Also when the test has failed: the rig's own end waits for this close, on a clock that nobody
            // moves any more, and the whole run would wait with it.
            browserHasClosed.SetResult();
        }

        var (text, isError) = await ResultAsync(rig, clock, value);

        await Assert.That(isError).IsFalse().Because(text);
        await Assert.That(text).Contains("Re-provisioned");
    }

    /// <summary>
    /// Nothing is waited for without an end: when something that is neither a reinstall nor a known
    /// session has the browsers' claim open, the reinstall is refused after a minute and says what
    /// has to change first.
    /// </summary>
    [Test]
    public async Task AReinstallIsRefusedAfterAMinuteForAHolderNobodyKnows()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var root = sessions.Environment.Paths.BrowsersDirectory;

        // Held as a session holds it, and no session is behind it.
        using var held = (await MaintenanceLock.TakeSharedAsync(root)).Lock;

        await Assert.That(held).IsNotNull();

        var asked = await rig.Client.BeginAsync("tools/call", new JsonObject { ["name"] = SessionToolSurface.ReinstallBrowser, ["arguments"] = Chromium });
        var still = JsonNode.Parse(TextOf(await AnswerAsync(clock, rig.Client.AwaitAsync(asked, "tools/call"))))!;

        await Assert.That((string?)still["status"]).IsEqualTo(StillRunningText.Status);
        await Assert.That(still["waitingFor"]).IsNull().Because("nobody knows what this waits for");

        var (text, isError) = await ResultAsync(rig, clock, (string)still["call"]!);

        await Assert.That(isError).IsTrue();
        await Assert.That(text).IsEqualTo(
            $"browserai_reinstall_browser was not run and nothing was changed: something has '{MaintenanceLock.PathIn(root)}' open, and it is neither a reinstall nor a session BrowserAI knows of. "
            + "Every session that is open in any conversation has to be closed first, and when that does not help, the person has to find the program that has the file open. Then call browserai_reinstall_browser again.");
        await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    /// <summary>
    /// A reinstall waits for a program that shares the claim's file with nobody no longer than for any
    /// holder nobody knows, and does not say that it waits for another reinstall.
    /// </summary>
    /// <param name="readable">Whether the program lets the file be read.</param>
    /// <param name="line">
    /// The line of the last reinstall: taken away when it ended, or left by one that crashed, or left by an older
    /// version of BrowserAI that ended its reinstall and still runs.
    /// </param>
    [Test]
    [Arguments(false, "taken away")]
    [Arguments(true, "left by a crash")]
    [Arguments(true, "taken away")]
    [Arguments(true, "left by an older version")]
    public async Task AReinstallIsRefusedAfterAMinuteForAHolderThatSharesTheClaimWithNobody(bool readable, string line)
    {
        using var elsewhere = await ScratchDirectory.CreateAsync("claim-of-an-older-version");
        using var scope = new JobObjectScope();

        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var root = sessions.Environment.Paths.BrowsersDirectory;

        // A reinstall that has ended.
        using ((await MaintenanceLock.TryTakeExclusiveAsync(root, ProvisionedBrowsers.Chromium)).Lock)
        {
        }

        if (line is not "taken away")
        {
            var (id, started) = (2147483644, "2026-01-01T00:00:00.0000000Z");

            if (line is "left by an older version")
            {
                // A process that runs and has nothing to do with the file.
                id = (await PlantedProcess.StartAtAsync(scope, Path.Combine(elsewhere.Path, "older-version.exe"))).Id;

                using var older = System.Diagnostics.Process.GetProcessById(id);

                started = older.StartTime.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            }

            await File.WriteAllTextAsync(MaintenanceLock.PathIn(root), $"PID {id}, started {started}, is reinstalling 'chromium'; it took this claim at 2026-01-01T00:00:01.0000000+00:00");
        }

        await using var stranger = await RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(() => new FileStream(
            MaintenanceLock.PathIn(root),
            FileMode.Open,
            readable ? FileAccess.ReadWrite : FileAccess.Read,
            readable ? FileShare.Read : FileShare.None,
            bufferSize: 1,
            FileOptions.Asynchronous));

        var asked = await rig.Client.BeginAsync("tools/call", new JsonObject { ["name"] = SessionToolSurface.ReinstallBrowser, ["arguments"] = Chromium });
        var still = JsonNode.Parse(TextOf(await AnswerAsync(clock, rig.Client.AwaitAsync(asked, "tools/call"))))!;

        await Assert.That((string?)still["status"]).IsEqualTo(StillRunningText.Status);
        await Assert.That(still["waitingFor"]).IsNull().Because("nobody knows what this waits for");

        var (text, isError) = await ResultAsync(rig, clock, (string)still["call"]!);

        await Assert.That(isError).IsTrue();
        await Assert.That(text).Contains($"something has '{MaintenanceLock.PathIn(root)}' open, and it is neither a reinstall nor a session BrowserAI knows of");
        await Assert.That(File.Exists(Path.Combine(sessions.ChromiumDirectory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    /// <summary>A reinstall that takes long is waited for, however much longer than a minute that is.</summary>
    [Test]
    public async Task AReinstallThatRunsForAnHourIsStillWaitedFor()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        using var claim = (await MaintenanceLock.TryTakeExclusiveAsync(sessions.Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium)).Lock;

        await Assert.That(claim).IsNotNull();

        var (value, _) = await AskAndWaitAsync(rig, clock, SessionToolSurface.ReinstallBrowser, Chromium);

        for (var look = 0; look < 4; look++)
        {
            clock.Advance(TimeSpan.FromMinutes(15));

            var asked = await rig.Client.BeginAsync("tools/call", new JsonObject
            {
                ["name"] = SessionToolSurface.WaitForResult,
                ["arguments"] = new JsonObject { [SessionToolSurface.CallParameter] = value },
            });

            await Assert.That((string?)JsonNode.Parse(TextOf(await AnswerAsync(clock, rig.Client.AwaitAsync(asked, "tools/call"))))!["status"]).IsEqualTo(StillRunningText.Status);
        }

        claim!.Dispose();

        var (text, isError) = await ResultAsync(rig, clock, value);

        await Assert.That(isError).IsFalse().Because(text);
        await Assert.That(text).Contains("Re-provisioned");
    }

    /// <summary>Waits until no install is in flight against a browsers root.</summary>
    /// <remarks>
    /// <c>WaitAsync</c> is not enough. It returns as soon as <c>INSTALLATION_COMPLETE</c> appears, while
    /// the install still holds the provisioning mutex to prune older revisions, and a reinstall waits
    /// for that mutex. A machine that is slow enough shows the gap.
    /// </remarks>
    private static async Task WaitUntilNoInstallIsInFlightAsync(string browsersDirectory)
    {
        using var mutex = MachineMutex.Create(
            BrowserProvisioner.MutexNameFor(browsersDirectory, ProvisionedBrowsers.Chromium));

        await using var hold = await mutex.HoldAsync(TestDefaults.ProcessHang);

        if (hold.Acquisition is MutexAcquisition.NotAcquired)
        {
            throw new InvalidOperationException(
                $"An install has held the provisioning mutex for '{browsersDirectory}' for longer than this suite's hang detector, "
                + "so whatever this test goes on to assert about a reinstall would be about a refusal rather than about a delete.");
        }
    }

    /// <summary>It takes the family and nothing else: no session and no force flag.</summary>
    [Test]
    public async Task ItTakesTheFamilyAndNothingElseAndSaysWhyInItsDescription()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var tools = await rig.Client.RoundTripAsync("tools/list");

        var tool = (tools["tools"]?.AsArray() ?? [])
            .Single(entry => (string?)entry!["name"] == SessionToolSurface.ReinstallBrowser)!;

        await Assert.That(tool["inputSchema"]!["properties"]!.AsObject().Select(property => property.Key))
            .IsEquivalentTo(TheOnlyArgument);
        await Assert.That(tool["inputSchema"]!["required"]!.AsArray().Select(entry => (string)entry!))
            .IsEquivalentTo(TheOnlyArgument);

        // No session argument: the tool is about the machine and not about a session.
        await Assert.That(tool["inputSchema"]!["properties"]![SessionToolSurface.SessionParameter]).IsNull();

        var description = (string)tool["description"]!;

        await Assert.That(description).Contains("REFUSES");
        await Assert.That(description).Contains(SessionToolSurface.Init);

        // The description says why there is no default, so that a caller asks and does not guess.
        await Assert.That(description).Contains("REQUIRED");
        await Assert.That(description).Contains("no default");
    }

    /// <summary>
    /// <c>shared</c> replaces every component both families use, <c>ffmpeg</c> and <c>winldd</c>, and
    /// leaves the browsers themselves alone. No other value can repair those two, because a family's
    /// reinstall deletes only that family's own folder.
    /// </summary>
    [Test]
    public async Task TheSharedTargetRemovesAndRebuildsEveryComponentBothFamiliesUse()
    {
        var asked = new List<string>();

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            opensDefaultSession: false,
            installer: (browser, root) =>
            {
                lock (asked)
                {
                    asked.Add(browser);
                }

                // The real `install-browser ffmpeg` lays down both components, so the double writes both
                // markers. The folders come from the root the product hands over, because this lambda is made
                // before the rig exists.
                return FakeInstaller.SucceedingForAll(BrowserAiPaths.SharedComponentDirectoriesIn(root), TimeSpan.Zero);
            },
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        await WaitUntilNoInstallIsInFlightAsync(sessions.Environment.Paths.BrowsersDirectory);

        var shared = await SharedDirectoriesInAsync(sessions);
        var stale = new List<string>();

        foreach (var directory in shared)
        {
            var file = Path.Combine(directory, "corrupt-and-marked-complete.bin");
            _ = Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(file, new string('x', 4096));
            await InstallationMarker.WriteAsync(directory);
            stale.Add(file);
        }

        // A complete chromium tree beside them, which this call must not touch.
        _ = Directory.CreateDirectory(sessions.ChromiumDirectory);
        var family = Path.Combine(sessions.ChromiumDirectory, "the-browser-that-was-fine.bin");
        await File.WriteAllTextAsync(family, "untouched");
        await InstallationMarker.WriteAsync(sessions.ChromiumDirectory);
        await UntilOthersLetGoOfTheBrowsersAsync(sessions);

        var answer = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = ProvisionedBrowsers.Shared });
        var text = TextOf(answer);

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).Contains("Re-provisioned shared");

        // Every component, and its marker as well as its folder: Playwright takes a tree without the
        // marker for incomplete.
        foreach (var (directory, file) in shared.Zip(stale))
        {
            await Assert.That(File.Exists(file)).IsFalse().Because($"{file}\n\n{text}");
            await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue().Because(text);
            await Assert.That(text).Contains(directory);
        }

        // One invocation for both, named for the component that brings the other with it.
        string invoked;

        lock (asked)
        {
            invoked = string.Join(", ", asked);
        }

        await Assert.That(invoked).IsEqualTo(ProvisionedBrowsers.SharedInstallTarget);

        // The browser beside them is untouched, which an over-broad delete would fail.
        await Assert.That(File.Exists(family)).IsTrue();
    }

    /// <summary>
    /// Any open session refuses any reinstall, whatever browser it uses.
    /// </summary>
    /// <remarks>
    /// A check on running processes would not do for the shared components:
    /// <c>ffmpeg-win64.exe</c> exists only while a recording runs, and any open session can start one
    /// at any moment. The claim is one file for the whole browsers root and knows nothing about
    /// families.
    /// </remarks>
    [Test]
    public async Task ASessionOfEitherFamilyBlocksEveryReinstallTarget()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // Seeded complete, so that opening a firefox session starts no download here.
        await InstallationMarker.WriteAsync(Path.Combine(sessions.Environment.Paths.BrowsersDirectory, $"firefox-{BrowserAiPaths.FirefoxRevision}"));

        var session = Path.Combine(sessions.Root, "a-firefox-session-that-could-record");

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "open on the other family while the shared components are asked for",
            ["browser"] = ProvisionedBrowsers.Firefox,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var refused = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = ProvisionedBrowsers.Shared });
        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(text);
        await Assert.That(text).Contains(session);
        await Assert.That(text).Contains("no force option");

        // It says why a session that runs nothing blocks it. Without that the refusal reads as a bug.
        await Assert.That(text).Contains($"A session of either browser holds these installs until its browser is closed. Call {SessionToolSurface.Close} on each of them");

        // The shared trees are untouched: the rig marked both, and both are still marked.
        foreach (var directory in await SharedDirectoriesInAsync(sessions))
        {
            await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue().Because(text);
        }

        // The same Firefox session blocks a chromium reinstall too, and the refusal names it.
        var chromium = TextOf(await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium));

        await Assert.That(chromium.Contains(session, StringComparison.OrdinalIgnoreCase))
            .IsTrue()
            .Because(chromium);
    }

    /// <summary>
    /// <c>shared</c> is offered by the reinstall tool and refused by <c>browserai_init</c>, because a
    /// session needs something that shows web pages. The two lists have to stay apart.
    /// </summary>
    [Test]
    public async Task SharedIsAReinstallTargetAndIsNotABrowserASessionCanBeOpenedAgainst()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var tools = (await rig.Client.RoundTripAsync("tools/list"))["tools"]!.AsArray();

        var reinstall = tools.Single(entry => (string?)entry!["name"] == SessionToolSurface.ReinstallBrowser)!;
        var init = tools.Single(entry => (string?)entry!["name"] == SessionToolSurface.Init)!;

        var offered = reinstall["inputSchema"]!["properties"]!["browser"]!["enum"]!.AsArray().Select(entry => (string)entry!).ToList();
        var sessionBrowsers = init["inputSchema"]!["properties"]!["browser"]!["enum"]!.AsArray().Select(entry => (string)entry!).ToList();

        await Assert.That(string.Join(", ", offered)).IsEqualTo(string.Join(", ", ProvisionedBrowsers.ReinstallTargets));
        await Assert.That(string.Join(", ", sessionBrowsers)).IsEqualTo(string.Join(", ", ProvisionedBrowsers.Families));
        await Assert.That(offered).Contains(ProvisionedBrowsers.Shared);
        await Assert.That(sessionBrowsers).DoesNotContain(ProvisionedBrowsers.Shared);

        // The description says what "shared" is, which no model can guess from the name.
        var description = (string)reinstall["description"]!;

        foreach (var component in ProvisionedBrowsers.SharedComponents)
        {
            await Assert.That(description).Contains(component);
        }

        // An init that names it fails, and the refusal lists what is accepted.
        var refused = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = Path.Combine(sessions.Root, "a-session-driven-by-a-codec"),
            ["purpose"] = "names something that is not a browser",
            ["browser"] = ProvisionedBrowsers.Shared,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains(ProvisionedBrowsers.Chromium);
        await Assert.That(TextOf(refused)).Contains("Nothing was changed");
    }

    /// <summary>Where this rig's shared component trees are, or would be, in the product's own order.</summary>
    private static async Task<IReadOnlyList<string>> SharedDirectoriesInAsync(RigSessionEnvironment sessions) =>
        await sessions.Environment.Provisioner.SharedComponentDirectoriesAsync();

    [Test]
    public async Task EveryAuthoredToolIsAnsweredAndAnUnknownOneIsRefused()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var advertised = (await rig.Client.RoundTripAsync("tools/list"))["tools"]!.AsArray()
            .Select(tool => (string)tool!["name"]!)
            .Where(SessionToolSurface.IsAuthored)
            .ToList();

        // Both directions: a tool declared and never routed answers "not a BrowserAI session tool",
        // and one routed and never declared is invisible to every caller.
        await Assert.That(string.Join(", ", advertised)).IsEqualTo(string.Join(", ", SessionToolSurface.Names));

        // Every declared name is really routed. The comparison above reads one list twice and cannot
        // see a tool that the dispatch forgot. Called with no arguments on purpose: any answer passes
        // except the one that says the tool does not exist.
        var unrouted = new List<string>();

        foreach (var tool in SessionToolSurface.Names)
        {
            var answer = await CallAsync(rig, tool, []);

            if (TextOf(answer).Contains("is not a BrowserAI session tool", StringComparison.Ordinal))
            {
                unrouted.Add(tool);
            }
        }

        await Assert.That(string.Join(", ", unrouted)).IsEmpty();

        // A name nobody implemented is refused here and not forwarded to the child as an upstream tool.
        var invented = await CallAsync(rig, "browserai_do_something_nobody_built", []);

        await Assert.That((bool?)invented["isError"]).IsTrue();
        await Assert.That(TextOf(invented)).IsEqualTo(SessionErrors.ToolDoesNotExist("browserai_do_something_nobody_built", await rig.ListedToolsAsync()));
    }

    /// <summary>
    /// Following the refusal's own advice works: closing the sessions it names lets the reinstall
    /// through, whether or not a browser had started in them, and a resume holds the browsers again.
    /// </summary>
    [Test]
    public async Task TheStepsARefusedReinstallNamesFreeTheBrowsers()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false,
            installer: (_, root) => FakeInstaller.Succeeding(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), TimeSpan.Zero),
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        _ = await sessions.Environment.Provisioner.WaitAsync(SessionManager.DefaultBrowser);
        await WaitUntilNoInstallIsInFlightAsync(sessions.Environment.Paths.BrowsersDirectory);

        var used = Path.Combine(sessions.Root, "closed-with-its-browser-up");
        var unused = Path.Combine(sessions.Root, "closed-before-its-browser-started");

        foreach (var session in new[] { used, unused })
        {
            var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the session a caller closes because a reinstall was refused",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
        }

        var navigated = await CallAsync(rig, "browser_navigate", new JsonObject { ["session"] = used, ["why"] = "the call that starts the browser", ["url"] = "data:text/html,ok" });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

        var refused = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium);
        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(text);
        await Assert.That(text).Contains(used);
        await Assert.That(text).Contains(unused);
        await Assert.That(text).Contains($"Call {SessionToolSurface.Close} on each of them");

        // The step it names, and the reinstall it lets through.
        foreach (var session in new[] { used, unused })
        {
            var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject { ["session"] = session, ["why"] = "a reinstall was refused while it was open" });

            await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
        }

        await UntilOthersLetGoOfTheBrowsersAsync(sessions);

        var reinstalled = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium);

        await Assert.That((bool?)reinstalled["isError"]).IsNotEqualTo(true).Because(TextOf(reinstalled));
        await Assert.That(TextOf(reinstalled)).Contains("Re-provisioned");

        // The resume that opens a closed session again holds the browsers again, so a reinstall names
        // that one and not the one that stayed closed.
        await WaitUntilNoInstallIsInFlightAsync(sessions.Environment.Paths.BrowsersDirectory);

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = used,
            ["why"] = "the reinstall is done",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));

        var again = await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium);

        await Assert.That((bool?)again["isError"]).IsTrue().Because(TextOf(again));
        await Assert.That(TextOf(again)).Contains(used);
        await Assert.That(TextOf(again)).DoesNotContain(unused);
    }

    /// <summary>
    /// A resume of a closed session waits while a reinstall runs, touches nothing of the session
    /// meanwhile, and goes on once the reinstall has ended.
    /// </summary>
    [Test]
    public async Task AResumeOfAClosedSessionWaitsWhileAReinstallRuns()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var session = Path.Combine(sessions.Root, "closed-before-the-reinstall");
        var opened = await CallAsync(rig, SessionToolSurface.Init, Opening(session, "purpose"));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject { ["session"] = session, ["why"] = "making room for the reinstall" });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));

        using var reinstalling = (await MaintenanceLock.TryTakeExclusiveAsync(sessions.Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium)).Lock;

        await Assert.That(reinstalling).IsNotNull();

        var (value, waitsFor) = await AskAndWaitAsync(rig, clock, SessionToolSurface.Resume, Opening(session, "why"));

        await Assert.That(waitsFor).StartsWith("This call waits for another call's reinstall of a browser to end, ");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);

        reinstalling!.Dispose();

        var (text, isError) = await ResultAsync(rig, clock, value);

        await Assert.That(isError).IsFalse().Because(text);
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
        await Assert.That(await sessions.BrowsersAreFreeAsync()).IsFalse();
    }

    /// <summary>
    /// Two sessions both hold the root, and the claim is free only when both are gone. A design with
    /// one claim per process, or one released at the first close, fails here.
    /// </summary>
    [Test]
    public async Task TwoSessionsBothHoldTheRootAndOneClosingIsNotEnough()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var root = sessions.Environment.Paths.BrowsersDirectory;
        var first = Path.Combine(sessions.Root, "cumulative-one");
        var second = Path.Combine(sessions.Root, "cumulative-two");

        foreach (var directory in new[] { first, second })
        {
            var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "one of two sessions holding the browsers root at once",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
        }

        // Both are open, and the refusal names both: a list with one would leave the caller closing
        // half of what is in the way.
        var refused = TextOf(await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium));

        await Assert.That(refused).Contains(first);
        await Assert.That(refused).Contains(second);
        await Assert.That(refused).Contains("2 session(s) are holding it");

        _ = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject { ["directory"] = first, ["why"] = "the suite exercising this call" });

        // One is gone and the other still holds it.
        using (var stillHeld = (await MaintenanceLock.TryTakeExclusiveAsync(root, ProvisionedBrowsers.Chromium)).Lock)
        {
            await Assert.That(stillHeld).IsNull();
        }

        _ = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject { ["directory"] = second, ["why"] = "the suite exercising this call" });

        using var free = (await MaintenanceLock.TryTakeExclusiveAsync(root, ProvisionedBrowsers.Chromium)).Lock;

        // The control: with both gone it really is free.
        await Assert.That(free).IsNotNull();
    }

    /// <summary>
    /// The sessions in the way stand by their folder, those of this BrowserAI and those that another one holds in one
    /// list.
    /// </summary>
    [Test]
    public async Task TheSessionsInTheWayOfAReinstallStandByTheirFolder()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        string[] here = [inTheRig("delta"), inTheRig("Bravo"), inTheRig("golf"), inTheRig("alpha")];
        string[] elsewhere = [inTheRig("foxtrot"), inTheRig("Charlie"), inTheRig("echo")];
        var held = new List<SessionLock>();

        try
        {
            foreach (var directory in here)
            {
                var opened = await CallAsync(rig, SessionToolSurface.Init, Opening(directory, "purpose"));

                await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
            }

            var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

            // Held without this BrowserAI's session host, which is how it meets a session of another one.
            foreach (var directory in elsewhere)
            {
                var path = SessionPath.For(directory);

                SessionFolders.Create(path);
                held.Add((await SessionLock.TryAcquireAsync(
                    path,
                    new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "open in another BrowserAI" },
                    NullLogger.Instance)).Acquired!);
                await index.RecordAsync(path);
            }

            var refused = TextOf(await CallAsync(rig, SessionToolSurface.ReinstallBrowser, Chromium));
            var named = refused.Split('\n').Where(line => line.StartsWith($"  {sessions.Root}", StringComparison.OrdinalIgnoreCase)).Select(static line => line[2..line.IndexOf(" -- ", StringComparison.Ordinal)]);

            await Assert.That(string.Join('\n', named))
                .IsEqualTo(string.Join('\n', here.Concat(elsewhere).Order(StringComparer.OrdinalIgnoreCase)))
                .Because(refused);
        }
        finally
        {
            foreach (var session in held)
            {
                await session.DisposeAsync();
            }
        }

        string inTheRig(string name) => Path.Combine(sessions.Root, name);
    }

    /// <summary>
    /// A holder that dies releases the claim, with nothing running to clean up after it.
    /// </summary>
    /// <remarks>
    /// This is why the claim is an open file and not a named semaphore: Windows closes a dead
    /// process's handles, but does not give back a semaphore's count, so one crashed session would
    /// block every reinstall until the next reboot. The probe takes the product's own claim, and
    /// closing its job kills it with no unwinding.
    /// </remarks>
    [Test]
    public async Task AReaderThatDiesReleasesTheRootWithNothingRunningToCleanUp()
    {
        using var scratch = await ScratchDirectory.CreateAsync("claim-holder-dies");

        var root = Path.Combine(scratch.Path, "browsers");
        var ready = Path.Combine(scratch.Path, "ready.json");

        _ = Directory.CreateDirectory(root);

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(ProbePath, scratch.Path, "browsers-claim", root, ready);

            await WaitUntilAsync(() => File.Exists(ready), "the probe never said that it had the claim", TestDefaults.ProcessHang);

            // Held by another process, with no handle or memory shared with this one.
            using var blocked = (await MaintenanceLock.TryTakeExclusiveAsync(root, ProvisionedBrowsers.Chromium)).Lock;

            await Assert.That(blocked).IsNull();
        }

        // The job closed, so the probe was killed and ran nothing on its way out. Polled and not
        // asserted at once: after TerminateProcess returns, Windows may still be closing that process's
        // handles.
        await WaitUntilAsync(
            async () =>
            {
                using var afterwards = (await MaintenanceLock.TryTakeExclusiveAsync(root, ProvisionedBrowsers.Chromium)).Lock;

                return afterwards is not null;
            },
            $"the claim on '{root}' was still held after the process holding it was terminated, so nothing released it",
            TestDefaults.ProcessHang);
    }

    /// <summary>
    /// A call that waits for a reinstall says how far in the reinstall is.
    /// </summary>
    /// <remarks>
    /// Only the number of bytes is asserted exactly, because the time and the rate depend on the
    /// machine.
    /// </remarks>
    [Test]
    public async Task TheWaitForAReinstallSaysHowFarInItIs()
    {
        var clock = new ManualClock();

        await using var sessions = await InstalledAsync(clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var root = sessions.Environment.Paths.BrowsersDirectory;

        using var claim = (await MaintenanceLock.TryTakeExclusiveAsync(root, ProvisionedBrowsers.Chromium)).Lock;

        await Assert.That(claim).IsNotNull();

        // Nothing staged yet: that is the delete, or an extraction, and never a stall.
        var (_, beforeTheDownload) = await AskAndWaitAsync(rig, clock, SessionToolSurface.Init, Opening(Path.Combine(sessions.Root, "waits-before-the-download"), "purpose"));

        await Assert.That(beforeTheDownload).Contains(" goes on by itself after that. It has run for ");
        await Assert.That(beforeTheDownload).EndsWith(", and is deleting the old files or unpacking the new ones.");

        // An archive in flight. The installer's TEMP points at this folder, so it is the one place
        // where another process can read how far a download is.
        var staging = Path.Combine(root, BrowserProvisioner.DownloadDirectoryName, ProvisionedBrowsers.Chromium);

        _ = Directory.CreateDirectory(staging);
        await File.WriteAllBytesAsync(Path.Combine(staging, "chrome-win64.zip"), new byte[2_500_000]);

        var (_, duringTheDownload) = await AskAndWaitAsync(rig, clock, SessionToolSurface.Init, Opening(Path.Combine(sessions.Root, "waits-during-the-download"), "purpose"));

        await Assert.That(duringTheDownload).Contains(" and downloaded 2.5 MB, ");
        await Assert.That(duringTheDownload).EndsWith(" Mbps observed.");
    }

    /// <summary>
    /// A rig whose Chromium and shared parts are installed, whose installer installs at once, and whose
    /// calls run on the test's own clock.
    /// </summary>
    private static async Task<RigSessionEnvironment> InstalledAsync(ManualClock clock, Action<FakePlaywrightChild>? configure = null)
    {
        var sessions = await RigSessionEnvironment.CreateAsync(
            configure,
            opensDefaultSession: false,
            clock: clock,
            installer: (target, root) => FakeInstaller.SucceedingForAll(
                target == ProvisionedBrowsers.SharedInstallTarget
                    ? BrowserAiPaths.SharedComponentDirectoriesIn(root)
                    : [Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName)],
                TimeSpan.Zero),
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        try
        {
            _ = await sessions.Environment.Provisioner.WaitAsync(SessionManager.DefaultBrowser);
            await WaitUntilNoInstallIsInFlightAsync(sessions.Environment.Paths.BrowsersDirectory);
            await UntilOthersLetGoOfTheBrowsersAsync(sessions);
            return sessions;
        }
        catch
        {
            await sessions.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Waits until no virus scanner has a file of the browser or of a helper open, because a reinstall removes each file
    /// with one try. No install may run meanwhile.
    /// </summary>
    private static async Task UntilOthersLetGoOfTheBrowsersAsync(RigSessionEnvironment sessions)
    {
        foreach (var directory in (await SharedDirectoriesInAsync(sessions)).Append(sessions.ChromiumDirectory).Where(Directory.Exists))
        {
            await KeptOnRed.WaitUntilOthersLetGoAsync(directory);
        }
    }

    /// <summary>What an <c>init</c> or a resume of a session is called with.</summary>
    private static JsonObject Opening(string directory, string what) => new()
    {
        ["directory"] = directory,
        [what] = "the suite opening a session around a reinstall",
        ["headed"] = false,
        ["transcript"] = false,
        ["captureNetwork"] = false,
        ["idleMinutes"] = 10,
    };

    /// <summary>How often a tool began to wait for this machine's browsers, by the log.</summary>
    private static int WaitsIn(CapturingLoggerProvider logs, string tool) =>
        logs.Records.Count(record => record.Message.StartsWith($"'{tool}' waits for this machine's browsers and goes on by itself after that: ", StringComparison.Ordinal));

    /// <summary>
    /// Makes a call that has to wait for this machine's browsers, and reads what its caller is told
    /// when the time for an answer is up: the value its result stands under, and what it waits for.
    /// </summary>
    private static async Task<(string Value, string WaitsFor)> AskAndWaitAsync(McpTestHarness rig, ManualClock clock, string tool, JsonObject arguments)
    {
        var before = WaitsIn(rig.Logs, tool);
        var asked = await rig.Client.BeginAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

        await WaitUntilAsync(() => WaitsIn(rig.Logs, tool) > before, $"'{tool}' never waited for the browsers");
        clock.Advance(RelayConstants.AnswerWithin);

        var still = JsonNode.Parse(TextOf((await rig.Client.AwaitAsync(asked, "tools/call")).Result!))!;

        return ((string)still["call"]!, (string)still["waitingFor"]!);
    }

    /// <summary>
    /// Awaits an answer while the clock goes on, one look of the waiting call at a time. It stands still once nothing looks
    /// any more: an opening that then starts takes real time, and the clock would run out its limit.
    /// </summary>
    private static async Task<JsonObject> AnswerAsync(ManualClock clock, Task<RawResponse> answering)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();

        while (!answering.IsCompleted && waited.Elapsed < TestDefaults.ProcessHang)
        {
            if (!clock.FireTheNextWithin(SessionTimes.ProvisioningPoll))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20));
            }
        }

        Patience.WaitedFor("an answer while the test's clock goes on", waited.Elapsed);
        return (await answering).Result!;
    }

    /// <summary>Fetches the result of a call that waited, while the clock goes on. The client asks again for as long as it is still running.</summary>
    private static async Task<(string Text, bool IsError)> ResultAsync(McpTestHarness rig, ManualClock clock, string value)
    {
        var answer = await AnswerAsync(clock, rig.Client.SendAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.WaitForResult,
            ["arguments"] = new JsonObject { [SessionToolSurface.CallParameter] = value },
        }));

        return (TextOf(answer), (bool?)answer["isError"] is true);
    }
}
