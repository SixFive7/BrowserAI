// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.AccessControl;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// Pruning superseded browser revisions: an older one goes, and what this build, an installed
/// BrowserAI, a newer BrowserAI or a running browser uses stays.
/// </summary>
/// <remarks>
/// BrowserAI has to do this itself, because it switches Playwright's own cleanup off with
/// <c>PLAYWRIGHT_SKIP_BROWSER_GC=1</c>. Every test runs against a scratch browsers root: this code
/// deletes browser trees, and a defect in it would delete the developer's own. What counts as
/// current comes from the payload's real <c>browsers.json</c>.
/// </remarks>
internal sealed class RevisionPruneTests
{
    /// <summary>A revision nothing will ever name, so it is superseded by construction.</summary>
    private const string SupersededChromium = "chromium-1000";

    /// <summary>The same for Firefox, so one pass is shown to reach both families.</summary>
    private const string SupersededFirefox = "firefox-1000";

    /// <summary>A folder under a test's scratch that holds no installed BrowserAI.</summary>
    private const string NoInstall = "no-install";

    /// <summary>What a background's log says when its start pass is over.</summary>
    private const string StartPassOver = "The prune at this background's start is over";

    [Test]
    public async Task ASupersededRevisionIsDeletedAndTheOneTheManifestNamesIsKept()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-superseded");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);

        var current = await PlantAsync(root, manifest.For(ProvisionedBrowsers.Chromium).DirectoryName, bytes: 4096);
        var oldChromium = await PlantAsync(root, SupersededChromium, bytes: 8192);
        var oldFirefox = await PlantAsync(root, SupersededFirefox, bytes: 2048);

        var report = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>());

        // The revision this build wants is the one thing a prune may never touch.
        await Assert.That(Directory.Exists(current)).IsTrue();

        await Assert.That(Directory.Exists(oldChromium)).IsFalse().Because(Kept(report));
        await Assert.That(Directory.Exists(oldFirefox)).IsFalse().Because(Kept(report));
        await Assert.That(report.Removed.Count).IsEqualTo(2);

        // Reclaimed is an amount of disk, not a number of directories.
        await Assert.That(report.ReclaimedBytes).IsGreaterThanOrEqualTo(8192 + 2048);
        await Assert.That(report.Retained).IsEmpty();
    }

    [Test]
    public async Task ADirectoryThatIsNotAKnownBrowserRevisionIsNeverTouched()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-unknown");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);

        // `.links` is playwright-core's own registry index. Without it, Playwright's cleanup prunes a
        // tree that is in use.
        var links = await PlantAsync(root, ".links", bytes: 32);

        // Velopack creates this beside things it owns, and a person may put anything in a directory
        // under their own LocalAppData.
        var velopack = await PlantAsync(root, "VelopackTemp", bytes: 64);
        var strange = await PlantAsync(root, "notabrowser-9999", bytes: 64);

        // A near miss: a name that starts like a browser but is not one. The check has to include the
        // dash, because `webkit` is a prefix of `webkit-technology-preview`.
        var nearMiss = await PlantAsync(root, "chromiumish-1", bytes: 64);

        var report = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>());

        foreach (var kept in new[] { links, velopack, strange, nearMiss })
        {
            await Assert.That(Directory.Exists(kept)).IsTrue();
        }

        await Assert.That(report.Removed).IsEmpty();
        await Assert.That(report.ReclaimedBytes).IsEqualTo(0);
    }

    [Test]
    public async Task ARevisionSomethingIsRunningOutOfIsKeptAndTheProcessIsNamed()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-in-use");
        using var scope = new JobObjectScope();

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var superseded = await PlantAsync(root, SupersededChromium, bytes: 1024);

        // A real process with a real image path inside the tree, because the guard reads the machine's
        // own process list.
        var (planted, imagePath) = await PlantedProcess.StartInAsync(scope, Path.Combine(superseded, "chrome-win64"), root);

        var report = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>());

        // Superseded, and still there.
        await Assert.That(Directory.Exists(superseded)).IsTrue();
        await Assert.That(File.Exists(imagePath)).IsTrue();
        await Assert.That(report.Removed).IsEmpty();

        // And it says so, with the pid somebody can act on.
        await Assert.That(string.Join(Environment.NewLine, report.Retained)).Contains(planted.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await Assert.That(string.Join(Environment.NewLine, report.Retained)).Contains(SupersededChromium);
    }

    [Test]
    public async Task NothingIsPrunedWhileAnotherProcessIsProvisioning()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-install-in-flight");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var superseded = await PlantAsync(root, SupersededChromium, bytes: 1024);

        // HoldAsync holds the mutex on a thread of its own. A named mutex belongs to the thread that
        // waited on it, so a hold taken here could be re-entrant and prove nothing.
        using var mutex = MachineMutex.Create(BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Chromium));
        await using var hold = await mutex.HoldAsync(TestDefaults.ProcessHang);

        await Assert.That(hold.Held).IsTrue().Because("the arm's own hold of the provisioning mutex is the install in flight");

        var report = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>());

        // During an install any directory may be being written into, so the pass declines as a whole.
        await Assert.That(Directory.Exists(superseded)).IsTrue();
        await Assert.That(report.Removed).IsEmpty();
        await Assert.That(string.Join(Environment.NewLine, report.Retained)).Contains("provisioning");
    }

    [Test]
    public async Task ASuccessfulProvisionPrunesWhatItSuperseded()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-on-provision");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var current = Path.Combine(root, manifest.For(ProvisionedBrowsers.Chromium).DirectoryName);
        var superseded = await PlantAsync(root, SupersededChromium, bytes: 4096);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(current, TimeSpan.Zero)),

            // An install root with nothing installed in it, so that what this machine has installed does
            // not decide what the pass keeps.
            InstallRoot = Path.Combine(scratch.Path, NoInstall),
        };

        var status = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);

        // This holds the call site: a provision really runs the prune.
        await Assert.That(Directory.Exists(superseded)).IsFalse();
        await Assert.That(Directory.Exists(current)).IsTrue();
    }

    [Test]
    public async Task APruneThatThrowsLeavesTheProvisionItFollowedSuccessful()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var captured = new CapturingLoggerProvider();
        using var log = LoggerFactory.Create(builder =>
        {
            _ = builder.AddProvider(new TUnitLoggerProvider());
            _ = builder.AddProvider(captured);
        });

        using var scratch = await ScratchDirectory.CreateAsync("prune-throws");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var current = Path.Combine(root, manifest.For(ProvisionedBrowsers.Chromium).DirectoryName);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(current, TimeSpan.Zero)),
            InstallRoot = Path.Combine(scratch.Path, NoInstall),

            // The prune runs inside the install path's catch-all, which turns any exception into a
            // Failed status. Without a catch of its own, a disk that would not give up an old tree would
            // report a download that succeeded as a failure, and the caller would download it again.
            PruneRevisions = _ => throw new IOException("The pruner fell over."),
        };

        var status = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That(Directory.Exists(current)).IsTrue();

        // The status alone does not show the guard: `Peek` reads the completion marker before the
        // cached result, so an unguarded throw still answers `Installed`. It would also log
        // `Provisioning chromium failed` at Error, so the log is asserted as well.
        await Assert.That(captured.Records.Any(record => record.EventId.Id is 70)).IsFalse();

        // And it is logged, because the disk an old revision holds does not come back by waiting.
        await Assert.That(captured.Logged("Pruning superseded browser revisions failed")).IsTrue();
        await Assert.That(captured.Records.Any(record => record.EventId.Id is 86 && record.Exception is IOException)).IsTrue();
    }

    [Test]
    public async Task TheDirectoryNameIsSpelledTheWayUpstreamSpellsIt()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);

        // Playwright computes the folder as `name.replace(/-/g, "_") + "-" + revision`, so that a
        // browser whose name is a prefix of another's cannot claim its directory. The headless shell is
        // the entry where that differs from `$"{Name}-{Revision}"`.
        var shell = manifest.For("chromium-headless-shell");

        await Assert.That(shell.DirectoryName).StartsWith("chromium_headless_shell-");
        await Assert.That(shell.DirectoryName).DoesNotContain("chromium-headless-shell");

        // The two families that are provisioned have no dash in their names.
        await Assert.That(manifest.For(ProvisionedBrowsers.Chromium).DirectoryName)
            .IsEqualTo($"chromium-{manifest.For(ProvisionedBrowsers.Chromium).Revision}");

        // The prune knows only what the manifest names, so an entry it cannot see is a tree it would
        // delete. ffmpeg and winldd arrive with a chromium install and are easy to miss in a list.
        var names = manifest.Entries.Select(entry => entry.Name).ToArray();

        await Assert.That(names).Contains("ffmpeg");
        await Assert.That(names).Contains("winldd");
        await Assert.That(manifest.Entries.Count).IsGreaterThanOrEqualTo(5);
    }

    [Test]
    public async Task TheCensusIsAskedAgainForEveryCandidateRatherThanOncePerPass()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-census-per-candidate");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);

        var first = await PlantAsync(root, "chromium-1000", bytes: 1024);
        var second = await PlantAsync(root, "chromium-1001", bytes: 1024);

        // A browser that starts during the pass. A real process cannot be started at that exact
        // moment, so the census answers "idle" the first time it is asked and "in use" afterwards. A
        // pass that asks once deletes both.
        var asked = new List<string>();

        IReadOnlyList<RunningImage> census(string directory)
        {
            lock (asked)
            {
                asked.Add(directory);

                return asked.Count is 1
                    ? []
                    : [new RunningImage(4242, 0x01DC00000000000L, Path.Combine(directory, "chrome-win64", "chrome.exe"))];
            }
        }

        var report = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>(), census: census);

        // The first candidate was idle when it was asked about, so it went.
        await Assert.That(Directory.Exists(first)).IsFalse().Because(Kept(report));
        await Assert.That(report.Removed).Contains(first);

        // The second was not, and only a second question can say so.
        await Assert.That(Directory.Exists(second)).IsTrue();
        await Assert.That(report.Removed).DoesNotContain(second);

        var retained = string.Join(Environment.NewLine, report.Retained);

        await Assert.That(retained).Contains("chromium-1001");
        await Assert.That(retained).Contains("4242");

        // And the census was asked about each candidate by name, not once about the root.
        await Assert.That(asked.Count).IsEqualTo(2);
        await Assert.That(asked).Contains(first);
        await Assert.That(asked).Contains(second);
        await Assert.That(asked).DoesNotContain(root);
    }

    [Test]
    public async Task AProcessListThatCannotBeReadKeepsTheFolderAndTheLogNamesThatFolder()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var logs = new CapturingLoggerProvider();
        using var scratch = await ScratchDirectory.CreateAsync("prune-census-refused");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var unknown = await PlantAsync(root, "chromium-1000", bytes: 1024);
        var idle = await PlantAsync(root, "chromium-1001", bytes: 1024);

        // Windows refuses the first question and answers the second.
        static IReadOnlyList<RunningImage> census(string directory) =>
            directory.EndsWith("1000", StringComparison.Ordinal) ? throw new System.ComponentModel.Win32Exception(5) : [];

        var report = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, logs.CreateLogger("BrowserAI"), census: census);

        await Assert.That(Directory.Exists(unknown)).IsTrue();
        await Assert.That(Directory.Exists(idle)).IsFalse().Because(Kept(report));
        await Assert.That(report.Removed).IsEquivalentTo([idle]);

        // About the one folder that was asked about: the other one was pruned.
        var warning = logs.Records.Single(record => record.Level is LogLevel.Warning);

        await Assert.That(warning.Message).IsEqualTo($"Could not read the machine's process list, so {unknown} cannot be shown to be idle and was left alone.");
    }

    [Test]
    public async Task ARevisionThatWouldNotDeleteSaysWhetherABrowserIsRunningOutOfIt()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-would-not-go");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var superseded = await PlantAsync(root, SupersededChromium, bytes: 1024);
        var held = Path.Combine(superseded, "chrome-win64", "payload.bin");

        // Idle when the decision was taken, in use by the time the delete had half finished.
        var asked = 0;

        IReadOnlyList<RunningImage> census(string directory) =>
            Interlocked.Increment(ref asked) is 1
                ? []
                : [new RunningImage(4243, 0x01DC00000000000L, Path.Combine(directory, "chrome-win64", "chrome.exe"))];

        PruneReport report;

        await using (var _ = await TestFiles.OpenAloneAsync(held, FileAccess.Read))
        {
            report = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>(), census: census);
        }

        await Assert.That(Directory.Exists(superseded)).IsTrue();
        await Assert.That(report.Removed).IsEmpty();

        var retained = string.Join(Environment.NewLine, report.Retained);

        // The files that survived are listed.
        await Assert.That(retained).Contains("would not fully delete");
        await Assert.That(retained).Contains("payload.bin");

        // And the report says that a live browser runs out of that tree, which is another matter than a
        // file a scanner holds.
        await Assert.That(retained).Contains("what is left belongs to a running browser");

        // With what to do about it. Nothing a person can start is called a prune.
        await Assert.That(retained).Contains("the next start of BrowserAI's background removes the rest");
        await Assert.That(retained).Contains("4243");
        await Assert.That(asked).IsEqualTo(2);
    }

    /// <summary>
    /// A revision in use is kept when the browsers root is reached through a junction.
    /// </summary>
    /// <remarks>
    /// The pass composes candidate paths from the root as it was spelled, and
    /// <c>QueryFullProcessImageNameW</c> answers with the resolved path. Compared as text the two never
    /// match below a junction, and then every superseded tree looks idle while browsers run out of it.
    /// The assertion is on the files and not on <c>Removed</c>: Windows refuses to delete a running
    /// <c>.exe</c>, so a blind pass reports the tree as not fully deleted after it has taken everything
    /// else.
    /// </remarks>
    [Test]
    public async Task ARevisionInUseIsKeptWhenAJunctionSitsAboveTheBrowsersRoot()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-junctioned-root");
        using var scope = new JobObjectScope();

        // A real junction, as a relocated profile has: `real` holds the bytes and `link` is the
        // spelling the app root was composed from.
        var real = Path.Combine(scratch.Path, "real");
        var link = Path.Combine(scratch.Path, "link");

        _ = Directory.CreateDirectory(real);
        await PathAliases.JunctionAsync(link, real);

        var root = Path.Combine(real, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var superseded = await PlantAsync(root, SupersededChromium, bytes: 1024);

        // A file the browser would load later. It has not mapped it, so nothing refuses its deletion.
        var resource = Path.Combine(superseded, "chrome-win64", "resources.pak");
        await File.WriteAllTextAsync(resource, "x");

        var (planted, imagePath) = await PlantedProcess.StartInAsync(scope, Path.Combine(superseded, "chrome-win64"), root);

        // The pass is pointed at the junction, and the kernel reports the process under the target.
        var report = await RevisionPrune.RunAsync(Path.Combine(link, "browsers"), manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>());

        // The tree is intact, not merely present.
        await Assert.That(Directory.Exists(superseded)).IsTrue();
        await Assert.That(File.Exists(resource)).IsTrue();
        await Assert.That(File.Exists(imagePath)).IsTrue();
        await Assert.That(report.Removed).IsEmpty();

        // And it was kept because a process runs out of it, not because a file happened not to
        // delete.
        var retained = string.Join(Environment.NewLine, report.Retained);

        await Assert.That(retained).Contains(planted.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await Assert.That(retained).DoesNotContain("would not fully delete");
    }

    /// <summary>
    /// At a background's start every revision older than this build's goes. The installed BrowserAI's
    /// own, this build's own and a newer one stay.
    /// </summary>
    /// <remarks>
    /// The planted root counts back from this build's revisions, so it moves with a new Playwright. The
    /// installed BrowserAI's manifest names Chromium and its headless shell 12 behind, Firefox 35 behind
    /// and ffmpeg 2 behind.
    /// </remarks>
    [Test]
    public async Task AtABackgroundsStartEveryOlderRevisionGoesAndTheInstalledOnesTheCurrentOnesAndANewerOneStay()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-at-start");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var chromium = manifest.For(ProvisionedBrowsers.Chromium);
        var firefox = manifest.For(ProvisionedBrowsers.Firefox);
        var ffmpeg = manifest.For("ffmpeg");

        var installRoot = await PlantInstalledAsync(
            scratch.Path,
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [ProvisionedBrowsers.Chromium] = 12,
                ["chromium-headless-shell"] = 12,
                [ProvisionedBrowsers.Firefox] = 35,
                ["ffmpeg"] = 2,
            });

        string[] older =
        [
            await PlantAsync(root, Behind(chromium, 15), bytes: 1024),
            await PlantAsync(root, Behind(chromium, 14), bytes: 1024),
            await PlantAsync(root, Behind(chromium, 13), bytes: 1024),
            await PlantAsync(root, Behind(chromium, 5), bytes: 1024),
            await PlantAsync(root, Behind(firefox, 44), bytes: 1024),
            await PlantAsync(root, Behind(firefox, 40), bytes: 1024),
            await PlantAsync(root, Behind(firefox, 39), bytes: 1024),
            await PlantAsync(root, Behind(firefox, 15), bytes: 1024),
        ];

        string[] installed =
        [
            await PlantAsync(root, Behind(chromium, 12), bytes: 1024),
            await PlantAsync(root, Behind(firefox, 35), bytes: 1024),
            await PlantAsync(root, Behind(ffmpeg, 2), bytes: 1024),
        ];

        string[] kept =
        [
            .. installed,
            await PlantAsync(root, chromium.DirectoryName, bytes: 1024),
            await PlantAsync(root, firefox.DirectoryName, bytes: 1024),
            await PlantAsync(root, ffmpeg.DirectoryName, bytes: 1024),
            await PlantAsync(root, manifest.For("winldd").DirectoryName, bytes: 1024),
            await PlantAsync(root, Behind(chromium, -7), bytes: 1024),
            await PlantAsync(root, ".links", bytes: 32),
            await PlantAsync(root, BrowserProvisioner.DownloadDirectoryName, bytes: 32),
        ];

        var reinstallLock = Path.Combine(root, "reinstall.lock");
        await File.WriteAllTextAsync(reinstallLock, string.Empty);

        var report = await RevisionPrune.AtStartAsync(root, RepositoryPayload.Layout, installRoot, log.CreateLogger<RevisionPruneTests>());

        await Assert.That(report).IsNotNull();

        foreach (var directory in older)
        {
            await Assert.That(Directory.Exists(directory)).IsFalse().Because($"'{directory}' is older than this build's revision and no installed BrowserAI names it; {Kept(report!)}");
        }

        foreach (var directory in kept)
        {
            await Assert.That(Directory.Exists(directory)).IsTrue().Because($"'{directory}' is this build's, the installed BrowserAI's, a newer one or not a browser revision");
        }

        await Assert.That(File.Exists(reinstallLock)).IsTrue();
        await Assert.That(report!.Removed.Count).IsEqualTo(older.Length);

        // Each one kept for the installed BrowserAI is named with where that is installed, so a log
        // says why the disk was not reclaimed.
        var retained = string.Join(Environment.NewLine, report.Retained);

        foreach (var directory in installed)
        {
            await Assert.That(retained).Contains(directory);
        }

        await Assert.That(retained).Contains(installRoot);
    }

    /// <summary>
    /// The prune after a provision also keeps the installed BrowserAI's revisions and a newer one, and
    /// removes an older one nobody names.
    /// </summary>
    [Test]
    public async Task AProvisionKeepsWhatTheInstalledBrowserAIUsesAndANewerRevision()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-on-provision-installed");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var chromium = manifest.For(ProvisionedBrowsers.Chromium);
        var current = Path.Combine(root, chromium.DirectoryName);

        var installRoot = await PlantInstalledAsync(scratch.Path, new Dictionary<string, int>(StringComparer.Ordinal) { [ProvisionedBrowsers.Chromium] = 12 });

        var installed = await PlantAsync(root, Behind(chromium, 12), bytes: 1024);
        var older = await PlantAsync(root, Behind(chromium, 13), bytes: 1024);
        var newer = await PlantAsync(root, Behind(chromium, -1), bytes: 1024);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(current, TimeSpan.Zero)),
            InstallRoot = installRoot,
        };

        var status = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That(Directory.Exists(current)).IsTrue();
        await Assert.That(Directory.Exists(older)).IsFalse();
        await Assert.That(Directory.Exists(installed)).IsTrue().Because("the installed BrowserAI's manifest names it");
        await Assert.That(Directory.Exists(newer)).IsTrue().Because("a newer revision is another BrowserAI's");
    }

    /// <summary>
    /// While the installed BrowserAI's manifest cannot be read, nothing is pruned, and the report says
    /// why.
    /// </summary>
    [Test]
    public async Task NothingIsPrunedWhileTheInstalledBrowserAIsManifestCannotBeRead()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-installed-unreadable");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var older = await PlantAsync(root, Behind(manifest.For(ProvisionedBrowsers.Chromium), 13), bytes: 1024);

        // A `current` folder with no payload in it: an installed BrowserAI whose needs are unknown.
        var installRoot = Path.Combine(scratch.Path, "install");
        _ = Directory.CreateDirectory(Path.Combine(installRoot, "current"));

        var report = await RevisionPrune.RunAsync(root, manifest, await InstalledRevisions.ReadAsync(installRoot), log.CreateLogger<RevisionPruneTests>());

        await Assert.That(Directory.Exists(older)).IsTrue();
        await Assert.That(report.Removed).IsEmpty();

        var retained = string.Join(Environment.NewLine, report.Retained);

        await Assert.That(retained).Contains("browsers.json");
        await Assert.That(retained).Contains(installRoot);
    }

    /// <summary>
    /// An install root with no <c>current</c> folder holds no installed BrowserAI, and the pass prunes
    /// as it does on a machine without one. A missing folder is not an unreadable manifest.
    /// </summary>
    [Test]
    public async Task AnInstallRootWithNoCurrentFolderKeepsNothingBack()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-no-current");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var older = await PlantAsync(root, Behind(manifest.For(ProvisionedBrowsers.Chromium), 13), bytes: 1024);

        // What an install root holds besides `current`, and nothing else.
        var installRoot = Path.Combine(scratch.Path, "install");
        _ = Directory.CreateDirectory(Path.Combine(installRoot, "packages"));

        var report = await RevisionPrune.RunAsync(root, manifest, await InstalledRevisions.ReadAsync(installRoot), log.CreateLogger<RevisionPruneTests>());

        await Assert.That(Directory.Exists(older)).IsFalse().Because(Kept(report));
        await Assert.That(report.Removed).Contains(older);
        await Assert.That(report.Retained).IsEmpty();
    }

    /// <summary>
    /// An installed BrowserAI whose folder Windows does not let this process look at is still an installed one:
    /// its browser stays.
    /// </summary>
    [Test]
    public async Task AnInstalledFolderThatCannotBeLookedAtIsNotAMissingOne()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-current-denied");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var chromium = manifest.For(ProvisionedBrowsers.Chromium);

        var installRoot = await PlantInstalledAsync(scratch.Path, new Dictionary<string, int>(StringComparer.Ordinal) { [ProvisionedBrowsers.Chromium] = 12 });
        var installed = await PlantAsync(root, Behind(chromium, 12), bytes: 1024);
        var current = Path.Combine(installRoot, "current");

        // Both, because whoever may list a folder may read the attributes of what is in it. The one on the root goes
        // first, or the other would look as if its folder had been deleted.
        using (DirectoryDenial.Apply(current, FileSystemRights.ReadAttributes, InheritanceFlags.None, PropagationFlags.None))
        using (DirectoryDenial.Apply(installRoot, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            await Assert.That(Directory.Exists(current)).IsFalse();

            var report = await RevisionPrune.RunAsync(root, manifest, await InstalledRevisions.ReadAsync(installRoot), log.CreateLogger<RevisionPruneTests>());

            await Assert.That(report.Removed).IsEmpty();
            await Assert.That(report.Retained).IsNotEmpty();
        }

        await Assert.That(Directory.Exists(installed)).IsTrue();
        await Assert.That(Directory.Exists(current)).IsTrue();
    }

    /// <summary>A session in the folder of an old browser keeps the folder, whichever of its files is there.</summary>
    [Test]
    [Arguments("browserai.lock")]
    [Arguments("browserai.data")]
    [Arguments("browserai.json")]
    public async Task ARevisionWithASessionInItIsNeverPruned(string file)
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-session");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var itself = await PlantAsync(root, SupersededChromium, bytes: 1024);
        var beneath = await PlantAsync(root, SupersededFirefox, bytes: 1024);
        var without = await PlantAsync(root, "chromium-999", bytes: 1024);

        _ = Directory.CreateDirectory(Path.Combine(beneath, "shopping"));
        await File.WriteAllTextAsync(Path.Combine(itself, file), "a session");
        await File.WriteAllTextAsync(Path.Combine(beneath, "shopping", file), "a session");

        var report = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>());

        await Assert.That(report.Removed).IsEquivalentTo([without]).Because(Kept(report));
        await Assert.That(File.Exists(Path.Combine(itself, file))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(beneath, "shopping", file))).IsTrue();

        var retained = string.Join(Environment.NewLine, report.Retained);

        await Assert.That(retained).Contains(itself);
        await Assert.That(retained).Contains(beneath);
    }

    /// <summary>
    /// A superseded revision whose marker will not go is left whole, because another BrowserAI could
    /// still take it for complete. The next pass removes it.
    /// </summary>
    [Test]
    public async Task ARevisionWhoseMarkerWillNotGoIsLeftWhole()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("prune-held-marker");

        var root = Path.Combine(scratch.Path, "browsers");
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var superseded = await PlantAsync(root, SupersededChromium, bytes: 1024);
        var program = Path.Combine(superseded, "chrome-win64", "payload.bin");

        await using (var _ = new FileStream(
            Path.Combine(superseded, BrowsersManifest.InstallationCompleteMarker), FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 4096, FileOptions.Asynchronous))
        {
            var held = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>());

            await Assert.That(held.Removed).IsEmpty();
            await Assert.That(string.Join(Environment.NewLine, held.Retained)).Contains(superseded);
            await Assert.That(File.Exists(program)).IsTrue();
        }

        var report = await RevisionPrune.RunAsync(root, manifest, InstalledRevisions.None, log.CreateLogger<RevisionPruneTests>());

        await Assert.That(report.Removed).IsEquivalentTo([superseded]).Because(Kept(report));
        await Assert.That(Directory.Exists(superseded)).IsFalse();
    }

    /// <summary>
    /// A pass at a background's start that fails throws nothing, so the background serves. It deletes
    /// nothing, the log has the failure, and the pass of the next start does the work.
    /// </summary>
    /// <remarks>
    /// The provisioning lock of Firefox cannot be made here, because its name belongs to another kind of
    /// kernel object. That lock is the second one the pass asks for, so the next pass also shows that
    /// the first one was let go.
    /// </remarks>
    [Test]
    public async Task APassAtABackgroundsStartThatFailsDeletesNothingAndTheNextOneDoesTheWork()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var log = new CapturingLoggerProvider();
        using var scratch = await ScratchDirectory.CreateAsync("prune-at-start-fails");

        var root = Path.Combine(scratch.Path, "browsers");
        var installRoot = Path.Combine(scratch.Path, NoInstall);
        var logger = log.CreateLogger("the prune");
        var superseded = await PlantAsync(root, SupersededChromium, bytes: 1024);

        await Assert.That(ProvisionedBrowsers.Families[0]).IsEqualTo(ProvisionedBrowsers.Chromium);

        using (new EventWaitHandle(initialState: false, EventResetMode.ManualReset, BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Firefox)))
        {
            var failed = await RevisionPrune.AtStartAsync(root, RepositoryPayload.Layout, installRoot, logger);

            await Assert.That(failed).IsNull();
        }

        await Assert.That(Directory.Exists(superseded)).IsTrue();

        var logged = log.Records.Where(static record => record.Message.StartsWith("The prune a background makes as it starts failed", StringComparison.Ordinal)).ToList();

        await Assert.That(logged.Count).IsEqualTo(1);
        await Assert.That(logged[0].Exception).IsTypeOf<WaitHandleCannotBeOpenedException>();

        var next = await RevisionPrune.AtStartAsync(root, RepositoryPayload.Layout, installRoot, logger);

        await Assert.That(next).IsNotNull();
        await Assert.That(next!.Removed).IsEquivalentTo([superseded]).Because(Kept(next));
        await Assert.That(Directory.Exists(superseded)).IsFalse();
    }

    /// <summary>
    /// A published background really prunes its own browsers root as it starts.
    /// </summary>
    /// <remarks>
    /// The background gets a data root of the test's own, so its pass never reaches the developer's
    /// browsers. It does read the BrowserAI installed in the standard folder, so the superseded revision
    /// is one that no BrowserAI has ever named.
    /// </remarks>
    [Test]
    [Property("Ring", "Program")]
    public async Task ABackgroundPrunesItsBrowsersRootAsItStarts()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        await SuiteEnvironment.RequirePublishedSliceAsync();

        using var dataRoot = await ScratchDirectory.CreateUnderProfileAsync("prune-background-start");

        var browsers = new LocalAppDataPaths(dataRoot.Path).BrowsersDirectory;
        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var current = await PlantAsync(browsers, manifest.For(ProvisionedBrowsers.Chromium).DirectoryName, bytes: 1024);
        var superseded = await PlantAsync(browsers, SupersededChromium, bytes: 1024);

        using var job = JobObject.CreateKillOnClose();

        var standardError = new StringBuilder();

        var (background, pump) = await PublishedBackground.StartAsync(
            job,
            dataRoot.Path,
            PublishedSlice.InheritedEnvironment(),
            PublishedBackground.NewPipeName(),
            [BrowserAiPaths.DataRootArgument, dataRoot.Path],
            standardError);

        using (background)
        {
            await Assert.That(await WaitForAsync(() => Says(standardError, StartPassOver), TestDefaults.ProcessHang)).IsTrue()
                .Because($"the background (pid {background.Id}) never said that its start pass was over:{Environment.NewLine}{Read(standardError)}");

            await Assert.That(Directory.Exists(superseded)).IsFalse().Because(Read(standardError));
            await Assert.That(Directory.Exists(current)).IsTrue();
        }

        job.Dispose();
        await pump;
    }

    /// <summary>What a pass kept and why, for a red test.</summary>
    private static string Kept(PruneReport report) =>
        $"the pass kept: {(report.Retained.Count is 0 ? "nothing" : string.Join(Environment.NewLine, report.Retained))}";

    /// <summary>Whether what a background wrote to stderr so far contains a sentence.</summary>
    private static bool Says(StringBuilder standardError, string sentence) =>
        Read(standardError).Contains(sentence, StringComparison.Ordinal);

    /// <summary>What a background wrote to stderr so far, read under the pump's lock.</summary>
    private static string Read(StringBuilder standardError)
    {
        lock (standardError)
        {
            return standardError.ToString();
        }
    }

    /// <summary>
    /// The directory name of a revision some distance behind this build's, or ahead of it when
    /// negative.
    /// </summary>
    private static string Behind(BrowserRevision entry, int by) =>
        entry.DirectoryPrefix + (int.Parse(entry.Revision, NumberStyles.None, CultureInfo.InvariantCulture) - by).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes an installed BrowserAI's manifest into a scratch install root, with some entries moved
    /// back from this build's by the given number of revisions. Returns the install root.
    /// </summary>
    /// <remarks>
    /// The path is spelled out and not composed with the product's constants, so a wrong constant in
    /// the product fails the tests.
    /// </remarks>
    private static async Task<string> PlantInstalledAsync(string scratch, Dictionary<string, int> behind)
    {
        var installRoot = Path.Combine(scratch, "install");
        var manifestFile = Path.Combine(installRoot, "current", "payload", "mcp", "node_modules", "playwright-core", "browsers.json");

        var document = JsonNode.Parse(await File.ReadAllTextAsync(RepositoryPayload.Layout.BrowsersManifest))!;

        foreach (var entry in document["browsers"]!.AsArray())
        {
            if (behind.TryGetValue((string)entry!["name"]!, out var by))
            {
                entry["revision"] = (int.Parse((string)entry["revision"]!, NumberStyles.None, CultureInfo.InvariantCulture) - by).ToString(CultureInfo.InvariantCulture);
            }
        }

        _ = Directory.CreateDirectory(Path.GetDirectoryName(manifestFile)!);
        await File.WriteAllTextAsync(manifestFile, document.ToJsonString());

        return installRoot;
    }

    /// <summary>
    /// Lays down a directory of a given size under the browsers root, with the marker a real install
    /// writes last. Returns its path. No other program has a file in it open by then: a prune tries each
    /// file once, and leaves a folder that a virus scanner is reading to the next one.
    /// </summary>
    private static async Task<string> PlantAsync(string root, string name, int bytes)
    {
        var directory = Path.Combine(root, name);

        _ = Directory.CreateDirectory(Path.Combine(directory, "chrome-win64"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "chrome-win64", "payload.bin"), new byte[bytes]);
        await File.WriteAllTextAsync(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker), string.Empty);
        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);

        return directory;
    }
}
