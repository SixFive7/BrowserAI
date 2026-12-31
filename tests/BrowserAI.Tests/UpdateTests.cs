// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Velopack.Locators;
using Velopack.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The update's own parts: the feed address, the budgets, the removal of old markers, and what must never be in the
/// product's source.
/// </summary>
/// <remarks>
/// The test host is no Velopack install, so what only an install has is checked in the source.
/// <c>RealInstallerTests.Update.cs</c> installs a real update, and <c>internals/facts/installer.md</c> says what one
/// does. The markers are files that builds before 2.0.0 make, and hold open while they run.
/// </remarks>
internal sealed class UpdateTests
{
    /// <summary>A feed address that ends in the channel is refused.</summary>
    /// <remarks>
    /// Velopack would ask for <c>{base}/{channel}/releases.{channel}.json</c>, get a 404, and report that there is no
    /// update. An installed BrowserAI with such an address can never be repaired by an update, only by a new install.
    /// </remarks>
    [Test]
    public async Task AFeedUrlCarryingTheChannelIsRefused()
    {
        var failure = Assert.Throws<ArgumentException>(
            () => UpdateFeed.Create("https://example.invalid/browserai/win", "win"));

        await Assert.That(failure!.Message).Contains("releases.win.json");
        await Assert.That(failure.Message).Contains("ExplicitChannel");

        // Another case does not help: the address is just as wrong.
        _ = Assert.Throws<ArgumentException>(() => UpdateFeed.Create("https://example.invalid/browserai/WIN/", "win"));
    }

    /// <summary>An empty channel is refused.</summary>
    /// <remarks>
    /// To Velopack an empty <c>ExplicitChannel</c> is a channel and not a missing one, so it asks for
    /// <c>releases..json</c>.
    /// </remarks>
    [Test]
    public async Task AnEmptyChannelIsRefusedBecauseItComposesReleasesDotDotJson()
    {
        var failure = Assert.Throws<ArgumentException>(() => UpdateFeed.Create("https://example.invalid/browserai", " "));

        await Assert.That(failure!.Message).Contains("releases..json");
    }

    /// <summary>A channel that is not in lower case is refused.</summary>
    /// <remarks>
    /// <c>vpk</c> writes the channel in lower case and the client does not. On NTFS both find the file; storage that
    /// tells the cases apart answers 404.
    /// </remarks>
    [Test]
    public async Task AChannelThatIsNotLowerCaseIsRefused()
    {
        var failure = Assert.Throws<ArgumentException>(() => UpdateFeed.Create("https://example.invalid/browserai", "Beta"));

        await Assert.That(failure!.Message).Contains("beta");
    }

    /// <summary>The address of the manifest is the one Velopack asks for.</summary>
    [Test]
    public async Task TheManifestUrlIsComposedTheWayVelopackComposesIt()
    {
        var feed = UpdateFeed.Create("https://example.invalid/browserai/", "win");

        await Assert.That(feed.BaseUrl).IsEqualTo("https://example.invalid/browserai");
        await Assert.That(feed.ManifestUrl).IsEqualTo("https://example.invalid/browserai/releases.win.json");
        await Assert.That(feed.IsLocalDirectory).IsFalse();
    }

    /// <summary>
    /// A folder as a feed is accepted and says that it is one, because an update from a folder does not test the real
    /// feed.
    /// </summary>
    [Test]
    public async Task ALocalDirectoryFeedIsAcceptedAndDeclaresItself()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-feed");
        var feed = UpdateFeed.Create(scratch.Path);

        await Assert.That(feed.IsLocalDirectory).IsTrue();
        await Assert.That(feed.Channel).IsEqualTo("win");
    }

    /// <summary>The production feed answers over HTTP with a manifest that is up to date.</summary>
    /// <remarks>
    /// A 200 is not enough: for about two minutes after the files of a release were replaced, GitHub answered 200 with
    /// the manifest before it. So the package id and the version in it are read. No local server stands in, because
    /// what has to be right is the address as it was typed and the storage as it was set up.
    /// </remarks>
    [Test]
    public async Task TheProductionFeedUrlResolvesOverHttpAndReturnsAManifest()
    {
        await Assert.That(UpdateConfiguration.ProductionBaseUrl).IsNotNull();

        var feed = UpdateFeed.Create(UpdateConfiguration.ProductionBaseUrl!);
        using var http = new HttpClient();

        var (status, body, fault) = (0, string.Empty, string.Empty);

        // A connection can break, and GitHub says now and then that it has a fault of its own or is asked too much.
        // None of that says anything about the address, so it is asked again. Any other answer is judged at once.
        async Task<bool> answersAsync()
        {
            try
            {
                using var answer = await http.GetAsync(new Uri(feed.ManifestUrl));

                (status, body) = ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());

                if (status is < 500 and not 429)
                {
                    return true;
                }

                fault = $"GitHub answered {status}.";
            }
            catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException)
            {
                fault = failure.Message;
            }

            // A feed that answers only at a second try is green, and the output says so.
            await TestContext.Current!.OutputWriter.WriteLineAsync($"asked the feed again: {fault}");

            // The wait looks up to fifty times a second, which is too often for somebody else's server.
            await Task.Delay(TimeSpan.FromSeconds(1));
            return false;
        }

        await Assert.That(await WaitForAsync(answersAsync)).IsTrue().Because($"the feed gave no answer that says anything about its address. The last try: {fault}");
        await Assert.That(status).IsEqualTo(200);

        await Assert.That(body).Contains("\"Assets\"");

        // The content, and not the status.
        await Assert.That(string.Join(Environment.NewLine, FeedComplaints(body))).IsEmpty();

        // An old manifest that really was served: it is valid and its version is allowed, and only its package id is
        // wrong.
        var stale = FeedComplaints(OutOfDateManifest);

        await Assert.That(stale.Count).IsEqualTo(1);
        await Assert.That(stale[0]).Contains(FirstPackId);
        await Assert.That(stale[0]).Contains("BrowserAI'");
    }

    /// <summary>An out-of-date manifest, exactly as the feed served it with a 200.</summary>
    private const string OutOfDateManifest =
        "{\"Assets\":[{\"PackageId\":\"BrowserAI\",\"Version\":\"1.0.0\",\"Type\":\"Full\","
        + "\"FileName\":\"BrowserAI-1.0.0-full.nupkg\",\"SHA1\":\"3F5A924DCA12B9BA1B4BCD4C7C7AFBAE1465156E\","
        + "\"SHA256\":\"D4BCCF54BB6F3BEF2FC8237E40307024880708053B4A43D1A54A3A4AE0ED9074\",\"Size\":49106362}]}";

    /// <summary>The package id every release has.</summary>
    /// <remarks>1.0.0 is the first version ever published under it, so an older one in the feed is wrong.</remarks>
    private static string FirstPackId => ReleaseLayout.PackId;

    private static readonly Version FirstPublishedVersion = new(1, 0, 0);

    /// <summary>Everything wrong with a manifest, one sentence each.</summary>
    private static List<string> FeedComplaints(string body)
    {
        var complaints = new List<string>();

        JsonDocument parsed;

        try
        {
            parsed = JsonDocument.Parse(body);
        }
        catch (JsonException failure)
        {
            return [$"the feed did not parse as JSON: {failure.Message}"];
        }

        using (parsed)
        {
            if (!parsed.RootElement.TryGetProperty("Assets", out var assets) || assets.GetArrayLength() is 0)
            {
                return ["the feed carries no Assets, so there is nothing for an installed BrowserAI to resolve"];
            }

            var ids = new List<string>();
            var newest = new Version(0, 0, 0);

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.TryGetProperty("PackageId", out var id) && id.GetString() is { } named)
                {
                    ids.Add(named);
                }

                if (asset.TryGetProperty("Version", out var version)
                    && Version.TryParse(version.GetString()?.Split('-')[0], out var parsedVersion)
                    && parsedVersion is not null
                    && parsedVersion > newest)
                {
                    newest = parsedVersion;
                }
            }

            if (!ids.Contains(FirstPackId, StringComparer.OrdinalIgnoreCase))
            {
                complaints.Add(
                    $"the feed names {(ids.Count is 0 ? "no package id at all" : $"'{string.Join("', '", ids)}'")}"
                    + $" rather than '{FirstPackId}', so an installed BrowserAI would find nothing to update from"
                    + " -- which is what a stale cached response looks like");
            }

            if (newest < FirstPublishedVersion)
            {
                complaints.Add(
                    $"the newest version in the feed is {newest}, older than {FirstPublishedVersion},"
                    + " which is the first version ever published under this pack id");
            }
        }

        return complaints;
    }

    /// <summary>
    /// Two spellings of one install folder give the same name for the lock on the live markers.
    /// </summary>
    [Test]
    public async Task TheLiveSetIsKeyedOnTheInstallRootWithTheOneCanonicalisation()
    {
        var name = LiveInstances.MutexNameFor(@"C:\Users\x\AppData\Local\BrowserAI.app");
        var other = LiveInstances.MutexNameFor(@"c:\users\x\appdata\local\browserai.app\");

        await Assert.That(name).StartsWith(LockScopes.PerDirectoryPrefix);
        await Assert.That(name).IsEqualTo(other);
    }

    /// <summary>
    /// A marker that cannot be opened is left where it is, counted as undetermined, and named in the reason.
    /// </summary>
    /// <remarks>
    /// Nothing is known about such a file: an older BrowserAI may still be running with it.
    /// </remarks>
    [Test]
    public async Task AMarkerThatCannotBeOpenedIsLeftAloneByTheReclaimAndNamedInItsReason()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-live-denied");
        var paths = new LocalAppDataPaths(scratch.Path);

        _ = Directory.CreateDirectory(LiveInstances.DirectoryUnder(paths.RootAppDir));

        var stranger = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "4242-cannot-be-read.live");
        await File.WriteAllTextAsync(stranger, string.Empty);

        LiveMarkerReclaim reclaim;

        // The product asks to read and write, so refusing the write is enough. The folder can still be listed and the file
        // read, so the marker is there and only its state is unknown.
        using (DirectoryDenial.Apply(
            LiveInstances.DirectoryUnder(paths.RootAppDir),
            FileSystemRights.WriteData,
            InheritanceFlags.ObjectInherit,
            PropagationFlags.InheritOnly))
        {
            reclaim = await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance);
        }

        await Assert.That(reclaim.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Ran);
        await Assert.That(reclaim.Reclaimed).IsEqualTo(0);
        await Assert.That(reclaim.Undetermined).IsEqualTo(1);
        await Assert.That(reclaim.Why!).Contains(stranger);
        await Assert.That(File.Exists(stranger)).IsTrue();

        // With the refusal lifted the same marker is removed.
        await Assert.That((await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance)).Reclaimed).IsEqualTo(1);
        await Assert.That(File.Exists(stranger)).IsFalse();
    }

    /// <summary>A marker nobody holds is removed, and one that is held stays until it is let go of.</summary>
    /// <remarks>
    /// A held marker belongs to an older BrowserAI that is still running. Windows checks share modes for each handle
    /// and not for each process, so a holder in this process does as well.
    /// </remarks>
    [Test]
    public async Task AHeldMarkerSurvivesTheReclaimAndTheSameMarkerGoesOnceItIsReleased()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-live-reclaim");
        var paths = new LocalAppDataPaths(scratch.Path);

        _ = Directory.CreateDirectory(LiveInstances.DirectoryUnder(paths.RootAppDir));

        var held = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "1234-held-by-a-peer.live");
        var stale = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "4242-nobody-is-there.live");

        await File.WriteAllTextAsync(stale, string.Empty);

        var peer = new FileStream(held, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);

        try
        {
            var first = await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance);

            await Assert.That(first.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Ran);
            await Assert.That(first.Held).IsEqualTo(1);
            await Assert.That(first.Reclaimed).IsEqualTo(1);
            await Assert.That(first.Undetermined).IsEqualTo(0);

            // The held one is still there.
            await Assert.That(File.Exists(held)).IsTrue();
            await Assert.That(File.Exists(stale)).IsFalse();
        }
        finally
        {
            await peer.DisposeAsync();
        }

        // Only the handle kept it, and the handle is gone.
        var second = await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance);

        await Assert.That(second.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Ran);
        await Assert.That(second.Held).IsEqualTo(0);
        await Assert.That(second.Reclaimed).IsEqualTo(1);
        await Assert.That(File.Exists(held)).IsFalse();
    }

    /// <summary>
    /// The lock on the live markers has another name than the lock of a session in the install folder.
    /// </summary>
    /// <remarks>
    /// Nothing stops a session from being opened there. With one name for both, the two would wait for each other.
    /// </remarks>
    [Test]
    public async Task TheLiveSetsGateCannotCollideWithASessionOpenedOnTheInstallRoot()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-live-namespace");

        // The install folder and not the data folder: the markers belong to the processes the installer ends.
        var installRoot = scratch.Path;

        var live = LiveInstances.MutexNameFor(installRoot);
        var asASession = SessionPath.For(installRoot).MutexName;

        // One folder, two locks, two names.
        await Assert.That(live).IsNotEqualTo(asASession);

        // Both for the whole PC: a name under Local\ would differ as well, and would not lock across logon sessions.
        await Assert.That(live).StartsWith(LockScopes.GlobalPrefix);
        await Assert.That(asASession).StartsWith(LockScopes.GlobalPrefix);

        // And still a name for each folder.
        using var other = await ScratchDirectory.CreateAsync("update-live-namespace-other");

        await Assert.That(LiveInstances.MutexNameFor(other.Path)).IsNotEqualTo(live);
    }

    /// <summary>
    /// While another process holds the lock, the removal of old markers skips at once and touches nothing.
    /// </summary>
    /// <remarks>
    /// One process does the work and the others go on, so that a hundred that start together do not queue. The timeout
    /// that the lock was asked with is checked, and no clock: a busy PC can stop this thread for seconds.
    /// </remarks>
    [Test]
    public async Task AReclaimWhosePeerHoldsTheGateSkipsAtOnceAndRemovesNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-live-contended");
        var paths = new LocalAppDataPaths(scratch.Path);

        _ = Directory.CreateDirectory(LiveInstances.DirectoryUnder(paths.RootAppDir));
        var stale = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "4242-nobody-is-there.live");
        await File.WriteAllTextAsync(stale, string.Empty);

        // Held on a thread of its own, because Windows gives a mutex to a thread, and this one would be let in a second
        // time.
        using var gate = MachineMutex.Create(LiveInstances.MutexNameFor(paths.RootAppDir));

        // The wait only catches a hang. Whether the lock was taken is checked below.
        var hold = await gate.HoldAsync(TestDefaults.InProcessHang);
        var acquisition = hold.Acquisition;

        LiveMarkerReclaim skipped;

        try
        {
            skipped = await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance);
        }
        finally
        {
            await hold.DisposeAsync();
        }

        // It has to be held, or a skip would have another reason.
        await Assert.That(acquisition).IsNotEqualTo(MutexAcquisition.NotAcquired);

        await Assert.That(skipped.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Skipped);
        await Assert.That(skipped.Reclaimed).IsEqualTo(0);
        await Assert.That(File.Exists(stale)).IsTrue();

        // Skipping at once and skipping after a wait both give Skipped. The timeout tells them apart. It does not see a
        // delay beside the lock.
        await Assert.That(skipped.GateWait).IsEqualTo(LockScopes.NeverWaits);

        // The same call without a holder removes the marker.
        await Assert.That((await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance)).Reclaimed).IsEqualTo(1);
        await Assert.That(File.Exists(stale)).IsFalse();
    }

    /// <summary>
    /// When Windows gives no lock for the removal of old markers, the pass is not run, nothing is thrown and no
    /// marker goes: a marker that stays is the worst that comes of it.
    /// </summary>
    [Test]
    public async Task AReclaimWhoseGateCannotBeMadeRemovesNothingAndNamesTheGate()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-live-no-gate");
        var paths = new LocalAppDataPaths(scratch.Path);
        var gate = LiveInstances.MutexNameFor(paths.RootAppDir);

        _ = Directory.CreateDirectory(LiveInstances.DirectoryUnder(paths.RootAppDir));
        var stale = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "4242-nobody-is-there.live");
        await File.WriteAllTextAsync(stale, string.Empty);

        // The name belongs to an event, and Windows then refuses a mutex of that name.
        using (new EventWaitHandle(initialState: false, EventResetMode.ManualReset, gate))
        {
            var refused = await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance);

            await Assert.That(refused.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.NoLock);
            await Assert.That(refused.Why).StartsWith($"the gate '{gate}' could not be created (");
            await Assert.That(File.Exists(stale)).IsTrue();
        }

        // The control: once the name is free, the same call removes the marker.
        await Assert.That((await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance)).Reclaimed).IsEqualTo(1);
    }

    /// <summary>
    /// The three budgets of a download are in order, and the last one is longer than the other two together.
    /// </summary>
    /// <remarks>
    /// The outer deadline may only be reached when an inner timer has failed. Shorter, it would end a download that is
    /// only slow.
    /// </remarks>
    [Test]
    public async Task TheOuterDeadlineIsATripwireRatherThanASecondBudget()
    {
        await Assert.That(UpdateBudgets.StallBudget).IsLessThan(UpdateBudgets.AbsoluteBudget);
        await Assert.That(UpdateBudgets.CrashTripwire).IsGreaterThan(UpdateBudgets.AbsoluteBudget + UpdateBudgets.StallBudget);

        // The check for an update and the download fit inside it together.
        await Assert.That(UpdateBudgets.CheckBudget + UpdateBudgets.AbsoluteBudget)
            .IsLessThanOrEqualTo(UpdateBudgets.CrashTripwire)
            .Because("the tripwire says reaching it means an inner timer failed; that is only true while the inner timers fit inside it");
    }

    /// <summary>
    /// The wait for the sessions' close lies beyond every limit inside one close, and a whole "Install now" inside the
    /// page's own limit. So the one that ends first can say why.
    /// </summary>
    [Test]
    public async Task TheWaitForTheSessionsCloseLiesBetweenTheirOwnLimitsAndThePages()
    {
        // One close writes to the session's record up to four times, and closes the browser and its server.
        var oneClose = (SessionTimes.PerDirectoryGate * 4) + BrowserIdleTimer.CloseBudget + SessionTimes.ChildStandardErrorDrain;

        await Assert.That(UpdateBudgets.SessionsCloseBound).IsGreaterThan(oneClose);

        // Two looks at the program folder, the relays, the sessions and two toasts.
        var install = (UpdateBudgets.InstallFolderLookBound * 2) + UpdateBudgets.ReadyToEndBound + UpdateBudgets.SessionsCloseBound + (UpdateBudgets.ToastCallBound * 2);

        await Assert.That(install).IsLessThan(UpdateBudgets.CrashTripwire);
    }

    /// <summary>
    /// Velopack's notice that this process is not an install is not logged as a warning, and everything else it warns of
    /// is.
    /// </summary>
    /// <remarks>
    /// Running without an install is supported and happens in every test host. A package that is really broken is logged
    /// by Velopack as an error with another text, so it can be told apart.
    /// </remarks>
    [Test]
    public async Task OnlyTheNotInstalledNoticeIsDemotedAndOnlyWhenNotInstalled()
    {
        const string Notice =
            "Failed to initialize WindowsVelopackLocator. This could be because the program is not installed or packaged properly.";

        // The ordinary case: a warning, Velopack's own sentence, and a process that is no install.
        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Warning, Notice, installed: false)).IsTrue();

        // An installed process that cannot find itself is a real problem, whatever the text.
        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Warning, Notice, installed: true)).IsFalse();

        // An error always stays one. This is how Velopack reports a broken package.
        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Error, Notice, installed: false)).IsFalse();

        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(
            VelopackLogLevel.Error,
            @"Update.exe in parent dir, but unable to locate a valid manifest file at: C:\x\sq.version",
            installed: false)).IsFalse();

        // Velopack's other warnings stay warnings.
        foreach (var other in new[]
        {
            "Update.exe in parent dir, Legacy app-* directory detected, sq.version not found. Using directory name for AppId and Version.",
            "Running in deeply nested directory. This is not an advised use-case.",
        })
        {
            await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Warning, other, installed: false)).IsFalse();
        }

        // No message is not the notice. Only the first sentence is compared, so that a changed one becomes a warning again.
        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Warning, null, installed: false)).IsFalse();
        await Assert.That(Notice).StartsWith(VelopackStartup.NotInstalledNotice);
    }

    /// <summary>
    /// <c>SetAutoApplyOnStartup(false)</c> is there, and the Velopack call is the first thing <c>Main</c> does.
    /// </summary>
    /// <remarks>
    /// The default is <see langword="true"/>: an installed BrowserAI would then exit while the client is connecting and
    /// start again without its pipes. The same call serves the installer's hooks, which end the process quickly, so
    /// anything above it would run in every hook too. Read from the source, because
    /// <c>VelopackApp.Build().Run()</c> cannot run twice in one process.
    /// </remarks>
    [Test]
    public async Task AutoApplyIsOffAndTheVelopackCallIsStillTheFirstThingMainDoes()
    {
        var startup = await RepositoryLayout.ReadCodeAsync(ProductFile("Updates", "VelopackStartup.cs"));

        await Assert.That(startup).Contains(".SetAutoApplyOnStartup(false)");

        var program = await RepositoryLayout.ReadCodeAsync(ProductFile("Program.cs"));

        // Velopack calls the hooks on the main executable, whose Main serves them before it looks at the arguments.
        var velopack = program.IndexOf("VelopackStartup.RunAndServeLifecycleHooksAsync(", StringComparison.Ordinal);

        await Assert.That(velopack).IsGreaterThan(-1);

        // Not in the configuration app as well: a second call in one process would serve the hooks twice, and read
        // variables that the first one has cleared.
        var app = await RepositoryLayout.ReadCodeAsync(
            new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI.Page", "Start", "Program.cs")));

        await Assert.That(app).DoesNotContain("VelopackStartup.RunAndServeLifecycleHooks");

        var late = new List<string>();

        // A step that is no longer in Program.cs is a failure too, so that this list keeps up with it.
        string[] afterTheVelopackCall =
        [
            "InstallLocation.RootAppDir",
            "new LocalAppDataPaths(",
            "ProcessLog.Create(",
            "ValueOf(args, DataRootArgument)",
        ];

        foreach (var after in afterTheVelopackCall)
        {
            var at = program.IndexOf(after, StringComparison.Ordinal);

            if (at < 0)
            {
                late.Add($"'{after}' is no longer in Program.cs at all, so this arm is guarding nothing. Re-point it at whatever took its place -- the property is that every startup step runs AFTER VelopackStartup.RunAndServeLifecycleHooksAsync, which also serves the installer's fast-exit hooks.");
                continue;
            }

            if (at < velopack)
            {
                late.Add($"'{after}' now runs BEFORE VelopackStartup.RunAndServeLifecycleHooksAsync, which also serves the installer's fast-exit hooks");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, late)).IsEmpty();
    }

    /// <summary>
    /// BrowserAI only goes forward: a source with an older version or the installed one offers nothing, and a source with
    /// a newer one offers that.
    /// </summary>
    /// <remarks>
    /// The real <see cref="VelopackUpdateClient"/> over folders written here, with the locator Velopack has for tests, so
    /// nothing is installed. The release script's half is
    /// <c>ReleaseScriptTests.ALowerVersionIsAlwaysRefusedAndNoSwitchLetsItThrough</c>.
    /// </remarks>
    [Test]
    public async Task AnOlderVersionInTheSourceIsNotOfferedAndANewerOneIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-only-forward");
        var packages = Path.Combine(scratch.Path, "packages");

        _ = Directory.CreateDirectory(packages);

        await Assert.That(await offeredAsync("older", "1.1.0")).IsNull();
        await Assert.That(await offeredAsync("two-older", "1.0.0", "1.1.0")).IsNull();
        await Assert.That(await offeredAsync("installed", "2.0.0")).IsNull();

        // The same client and the same kind of source do offer a newer one.
        await Assert.That(await offeredAsync("newer", "2.0.1")).IsEqualTo("2.0.1");
        await Assert.That(await offeredAsync("older-and-newer", "1.1.0", "2.0.1")).IsEqualTo("2.0.1");

        async Task<string?> offeredAsync(string name, params string[] versions)
        {
            var feed = Path.Combine(scratch.Path, name);
            var assets = versions.Select(static version =>
                $$"""{"PackageId":"BrowserAI.app.scratch","Version":"{{version}}","Type":"Full","FileName":"BrowserAI.app.scratch-{{version}}-full.nupkg","SHA1":"{{new string('0', 40)}}","SHA256":"{{new string('0', 64)}}","Size":1}""");

            _ = Directory.CreateDirectory(feed);
            await File.WriteAllTextAsync(Path.Combine(feed, "releases.win.json"), "{\"Assets\":[" + string.Join(',', assets) + "]}");

            var client = new VelopackUpdateClient(UpdateFeed.Create(feed), new TestVelopackLocator("BrowserAI.app.scratch", "2.0.0", packages));

            return (await client.CheckAsync(CancellationToken.None))?.Version;
        }
    }

    /// <summary>The channel reaches Velopack through <c>UpdateOptions.ExplicitChannel</c> and nothing else.</summary>
    /// <remarks>
    /// Without it Velopack asks for the manifest of its default channel. A client that cannot reach its feed cannot be
    /// sent a repaired version either.
    /// </remarks>
    [Test]
    public async Task TheChannelReachesVelopackThroughExplicitChannelAndNothingElse()
    {
        var client = await RepositoryLayout.ReadCodeAsync(ProductFile("Updates", "VelopackUpdateClient.cs"));

        await Assert.That(client).Contains("ExplicitChannel = feed.Channel");

        // The assignment is searched for and not the name, because the messages of UpdateFeed name it to say where the
        // channel belongs.
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            if (code.Contains("ExplicitChannel =", StringComparison.Ordinal)
                && !file.Name.Equals("VelopackUpdateClient.cs", StringComparison.Ordinal))
            {
                offenders.Add($"{file.Name} assigns ExplicitChannel; VelopackUpdateClient is the one place that may");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    /// <summary>
    /// No path in the product is made from <c>AppContext.BaseDirectory</c>, except the payload's.
    /// </summary>
    /// <remarks>
    /// It is inside <c>current\</c>, which every update replaces, so a log or a browser kept there would be deleted. The
    /// payload has to be replaced: it is the Playwright that this build was tested with.
    /// </remarks>
    [Test]
    public async Task NoProductPathIsResolvedFromAppContextBaseDirectory()
    {
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            if (!code.Contains("AppContext.BaseDirectory", StringComparison.Ordinal))
            {
                continue;
            }

            if (!file.Name.Equals("PayloadLayout.cs", StringComparison.Ordinal))
            {
                offenders.Add(
                    $"{file.Name} resolves a path from AppContext.BaseDirectory, which is inside current\\ and is replaced by every update. PayloadLayout is the one type for which that is correct.");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    /// <summary>No folder in which BrowserAI keeps data is inside an install folder.</summary>
    /// <remarks>
    /// <c>Setup.exe</c> moves an install folder that is not empty aside and deletes it, and uninstalling empties it, so
    /// the browsers and the session index would be lost with it. The data folder may only come from the default or from
    /// <c>--data-root</c>. It is never worked out from the install folder or the path of the executable, which move with
    /// <c>--installto</c>.
    /// </remarks>
    [Test]
    public async Task NoDataPathResolvesUnderAnyInstallRoot()
    {
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);
            var at = code.IndexOf(Composition, StringComparison.Ordinal);

            while (at >= 0)
            {
                var close = code.IndexOf(')', at + Composition.Length, StringComparison.Ordinal);
                var argument = close > 0 ? code[(at + Composition.Length)..close].Trim() : "<unterminated>";

                // In any case: the local is `overridden`, and the member it is read from is `Overridden`.
                if (argument.Length is not 0 && !argument.Contains("overridden", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add(
                        $"{file.Name} composes the data seam as '{Composition}{argument})'. The data root is a constant that only {Program.AppRootVariable} moves, so the argument may be nothing at all or the override and nothing else -- an install root reaching it puts the browsers, the session index and the log inside a directory Setup.exe renames aside and deletes.");
                }

                at = code.IndexOf(Composition, at + Composition.Length, StringComparison.Ordinal);
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The paths this build would really use against three install folders it could have: the default one, another one
        // beside it, and one on another drive.
        var paths = new LocalAppDataPaths();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);

        string[] installRoots =
        [
            Path.Combine(local, "BrowserAI.app"),
            Path.Combine(local, "BrowserAI-rc"),
            @"D:\Tools\BrowserAI.app",
        ];

        (string Name, string Value)[] data =
        [
            (nameof(IAppPaths.RootAppDir), paths.RootAppDir),
            (nameof(IAppPaths.LogDirectory), paths.LogDirectory),
            (nameof(IAppPaths.BrowsersDirectory), paths.BrowsersDirectory),
            (nameof(IAppPaths.IndexDirectory), paths.IndexDirectory),
            (nameof(IAppPaths.InstanceRoot), paths.InstanceRoot),
        ];

        var inside = new List<string>();

        foreach (var root in installRoots)
        {
            foreach (var (name, value) in data)
            {
                var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

                if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || value.Equals(root, StringComparison.OrdinalIgnoreCase))
                {
                    inside.Add($"IAppPaths.{name} resolves to '{value}', which is inside the install root '{root}'.");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, inside)).IsEmpty();

        // A new member has to be added to the list above.
        await Assert.That(typeof(IAppPaths).GetProperties().Length).IsEqualTo(data.Length);
    }

    /// <summary>The release script archives the full package, and refuses when there is none.</summary>
    /// <remarks>
    /// Velopack keeps only the newest full package in <c>packages\</c>, so the archive has the only copy of an older
    /// release.
    /// </remarks>
    [Test]
    public async Task TheReleaseScriptArchivesTheFullPackageAndRefusesWhenThereIsNone()
    {
        var script = await File.ReadAllTextAsync(RepositoryLayout.Script("New-Release.ps1"));

        await Assert.That(script).Contains("Copy-Item -LiteralPath $full -Destination $ArchiveDir -Force");
        await Assert.That(script).Contains("there is nothing to archive and nothing to publish for this release");
    }

    private static FileInfo ProductFile(params string[] segments) =>
        RepositoryLayout.ProductFile(segments);

    /// <summary>How the data folder is made, written once for the scan and its message.</summary>
    private const string Composition = "new LocalAppDataPaths(";

}
