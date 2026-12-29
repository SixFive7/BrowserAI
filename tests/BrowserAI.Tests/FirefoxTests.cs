// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The Firefox half of the locking: the <c>parent.lock</c> preflight, attribution through the
/// Restart Manager, and restart registration switched off on every launch.
/// </summary>
/// <remarks>
/// <para>
/// Playwright's <c>isProfileLocked</c> looks only at Chromium's <c>lockfile</c>. On a profile that
/// is held, Firefox itself shows a modal on the desktop, and the launch blocks for Playwright's
/// three minutes. The preflight is there to prevent that.
/// </para>
/// <para>
/// No process here is matched, counted or ended by image name, because the user's own Firefox may
/// be running. A process is acted on by the pid and creation time recorded at its start, and a
/// browser counts as BrowserAI's by its full image path.
/// </para>
/// <para>
/// A machine-wide reading must be scoped to the Firefox executable and not to the browsers root.
/// <see cref="BrowserProcesses.RunningFrom"/> matches a prefix, so a reading of the root also
/// counts every Chromium process that other tests start at the same time.
/// </para>
/// </remarks>
internal sealed class FirefoxTests
{
    /// <summary>
    /// Playwright's own <c>DEFAULT_PLAYWRIGHT_LAUNCH_TIMEOUT</c>, which is how long the desktop
    /// modal blocks a launch.
    /// </summary>
    private static readonly TimeSpan ModalTimeout = TimeSpan.FromMinutes(3);

    /// <summary>
    /// The hang detector for one exchange with a real Firefox. It must stay longer than
    /// <see cref="ModalTimeout"/>: a shorter one always ends first, and the failure then says that
    /// the budget ran out in place of what upstream was about to say.
    /// </summary>
    private static readonly TimeSpan LaunchPatience = TestDefaults.BrowserHang;

    /// <summary>The refusal comes with no Firefox process and no window anywhere.</summary>
    /// <remarks>
    /// A Firefox that is gone before its parent can be read counts as not the preflight's, because
    /// other tests start and end their own.
    /// </remarks>
    [Test]
    public async Task ThePreflightRefusesAHeldProfileBeforeAnyFirefoxOrWindowExists()
    {
        using var scratch = await ScratchDirectory.CreateAsync("firefox-preflight");
        using var scope = new JobObjectScope();

        var session = await NewSessionAsync(scratch, "held");
        var profile = Path.Combine(session.FullPath, SessionLayout.ProfileFolderName);
        var config = BrowserConfiguration.ForSession(session, headed: false, ProvisionedBrowsers.Firefox, transcript: false, RunOptions.Default);

        _ = Directory.CreateDirectory(profile);

        // Another process holds parent.lock the way Firefox does: read and write, with no sharing.
        // Held by this process, the Restart Manager would name the test host as the holder.
        var ready = Path.Combine(scratch.Path, "holder.json");
        var holder = await scope.LaunchAsync(
            await PlantedProbe.ExecutablePathAsync(),
            scratch.Path,
            "hold-file",
            FirefoxProfile.LockFileIn(profile),
            ready);

        var holderCreated = ProcessIdentity.CreationTimeOf(holder.Id);
        _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

        // The desktop and the Firefox processes are read before and after, and the difference is
        // asserted.
        var firefoxBefore = OurFirefoxProcessIds();
        var windowsBefore = TopLevelWindows.All().ToHashSet();

        // Recorded below and not asserted on: what the refusal costs depends on how busy the
        // machine is.
        var clock = Stopwatch.StartNew();
        var refusal = FirefoxProfileLockedException.For(config);
        clock.Stop();

        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!.Message).Contains("is held open by another process");
        await Assert.That(refusal.Message).Contains($"PID {holder.Id.ToString(CultureInfo.InvariantCulture)}");
        await Assert.That(refusal.Message).Contains("up to three minutes");
        await Assert.That(refusal.Message).Contains(FirefoxProfile.LockFileName);

        // Nothing was launched, read two ways because neither is enough alone. This reading is
        // exact: everything this test could have started is in this scope's job, whatever image it
        // runs. It is intersected with the scan by image path, because a console process brings a
        // conhost.exe into the job with it.
        var inScope = scope.ProcessIds().ToHashSet();
        var browsersInScope = BrowserProcesses.RunningFrom(BrowserAiPaths.BrowsersDirectory)
            .Where(process => inScope.Contains(process.ProcessId))
            .Select(process => process.ImagePath);

        await Assert.That(string.Join(", ", browsersInScope)).IsEmpty();

        // The machine-wide reading catches a Firefox that escaped the job. Firefox only, because
        // other tests start Chromium from the same root at the same time. And only direct children
        // of this process: the preflight is a static call, so anything it launched would be one,
        // and every other Firefox in the suite is the child of a node.exe. The path is reported
        // with the pid, because the process is gone by the time anyone reads the failure.
        var appeared = OurFirefoxProcesses()
            .Where(process => !firefoxBefore.Contains(process.ProcessId))
            .Where(process => ParentProcess.IdOfUnlessGone(process.ProcessId) == Environment.ProcessId)
            .Select(process => $"{process.ProcessId.ToString(CultureInfo.InvariantCulture)} {process.ImagePath}")
            .ToList();

        await Assert.That(string.Join(", ", appeared)).IsEmpty();

        // And no window of such a process appeared, which is what a profile dialog would be. A bare
        // count of windows would be wrong on a desktop in use.
        var ours = OurFirefoxProcesses()
            .Where(process => ParentProcess.IdOfUnlessGone(process.ProcessId) == Environment.ProcessId)
            .Select(process => process.ProcessId)
            .ToHashSet();

        var newWindowsOfOurs = TopLevelWindows.All()
            .Where(window => !windowsBefore.Contains(window))
            .Where(window => ours.Contains(TopLevelWindows.ProcessIdOf(window)))
            .ToList();

        await Assert.That(newWindowsOfOurs.Count).IsEqualTo(0);

        // The guard runs before the config is written, so no file is left that describes a launch
        // that never happened.
        var configFile = Path.Combine(scratch.Path, "playwright-mcp.json");
        await Assert.That(File.Exists(configFile)).IsFalse();

        // Recorded and not skipped: the part above needs no payload, but a run that took the
        // shorter path must say so, and must fail a release run.
        if (await SuiteEnvironment.HasRepositoryPayloadAsync())
        {
            // The same refusal through the function that every launch of a child passes.
            var thrown = await Assert.ThrowsAsync<FirefoxProfileLockedException>(() => ChildLaunch.CreateAsync(
                RepositoryPayload.Layout,
                BrowserAiPaths.BrowsersDirectory,
                scratch.Path,
                configFile,
                config));

            await Assert.That(thrown!.Message).Contains("is held open by another process");
            await Assert.That(File.Exists(configFile)).IsFalse();
        }

        // The control: with the lock free, the same profile is accepted. The holder is ended by the
        // pid and creation time recorded when it was started.
        ProcessIdentity.Terminate(holder.Id, holderCreated);
        await WaitUntilFreeAsync(profile, TestDefaults.ProcessHang);

        await Assert.That(FirefoxProfileLockedException.For(config)).IsNull();

        if (await SuiteEnvironment.HasRepositoryPayloadAsync())
        {
            var options = await ChildLaunch.CreateAsync(
                RepositoryPayload.Layout,
                BrowserAiPaths.BrowsersDirectory,
                scratch.Path,
                configFile,
                config);

            await Assert.That(options.Command).IsEqualTo(RepositoryPayload.Layout.NodeExecutable);
            await Assert.That(File.Exists(configFile)).IsTrue();
        }

        await RecordAsync("preflight", new JsonObject
        {
            ["refusalMilliseconds"] = clock.Elapsed.TotalMilliseconds,
            ["modalWouldHaveBlockedMilliseconds"] = ModalTimeout.TotalMilliseconds,
            ["firefoxProcessesStarted"] = appeared.Count,
            ["windowsOfOursThatAppeared"] = newWindowsOfOurs.Count,
            ["holderPid"] = holder.Id,
        });
    }

    /// <summary>
    /// A <c>parent.lock</c> that nobody holds attributes nothing, and a Firefox that is not
    /// BrowserAI's belongs to none of its sessions.
    /// </summary>
    /// <remarks>
    /// The foreign Firefox is the user's own, when one is running. The Restart Manager finds it,
    /// and its image path rejects it. On a machine without one that half proves nothing, and the
    /// recorded counts say so.
    /// </remarks>
    [Test]
    public async Task AnUnheldLockAttributesNobodyAndAForeignFirefoxIsAttributedToNoSession()
    {
        using var scratch = await ScratchDirectory.CreateAsync("firefox-attribution-negative");

        var session = await NewSessionAsync(scratch, "quiet");
        var profile = Path.Combine(session.FullPath, SessionLayout.ProfileFolderName);

        _ = Directory.CreateDirectory(profile);

        // A profile that was used and closed. Firefox never deletes parent.lock, because it reads
        // the file's time to detect a crash at startup, so a check on the file's existence would
        // refuse every session that ran before.
        await File.WriteAllTextAsync(FirefoxProfile.LockFileIn(profile), string.Empty);

        await Assert.That(File.Exists(FirefoxProfile.LockFileIn(profile))).IsTrue();
        await Assert.That(FirefoxProfile.HoldersOf(profile).Count).IsEqualTo(0);
        await Assert.That(FirefoxProfile.Inspect(profile).MayLaunch).IsTrue();

        // A profile that has never been used at all.
        var fresh = Path.Combine(scratch.Path, "never-used");
        _ = Directory.CreateDirectory(fresh);

        await Assert.That(FirefoxProfile.HoldersOf(fresh).Count).IsEqualTo(0);
        await Assert.That(FirefoxProfile.Inspect(fresh).MayLaunch).IsTrue();

        // The real foreign browser. Its profiles are only asked about: the Restart Manager says who
        // holds each lock, and nothing opens or writes anything in them.
        var foreignProfiles = ForeignFirefoxProfiles();
        var foreignHolders = new List<FileHolder>();
        var queries = Stopwatch.StartNew();

        foreach (var foreign in foreignProfiles)
        {
            foreignHolders.AddRange(FirefoxProfile.HoldersOf(foreign));
        }

        queries.Stop();

        // Recorded, because the sweep pays this for every session folder at every start of
        // BrowserAI.
        var perQuery = foreignProfiles.Count is 0
            ? 0
            : queries.Elapsed.TotalMilliseconds / foreignProfiles.Count;

        var ours = BrowserProcesses.RunningFrom(BrowserAiPaths.BrowsersDirectory)
            .Select(process => process.ProcessId)
            .ToHashSet();

        foreach (var holder in foreignHolders)
        {
            // Guard one: it does not run a binary that BrowserAI installed, so it is no candidate.
            await Assert.That(ours.Contains(holder.ProcessId)).IsFalse();
        }

        // Guard two: no session of BrowserAI's claims it, asked the way the sweep asks.
        var claimed = FirefoxProfile.HoldersOf(profile).Select(holder => holder.ProcessId).ToHashSet();

        foreach (var holder in foreignHolders)
        {
            await Assert.That(claimed.Contains(holder.ProcessId)).IsFalse();
        }

        await RecordAsync("attribution-negative", new JsonObject
        {
            ["millisecondsPerRestartManagerQuery"] = perQuery,
            ["foreignProfilesExamined"] = foreignProfiles.Count,
            ["foreignHoldersFound"] = foreignHolders.Count,
            ["foreignHolderPids"] = new JsonArray([.. foreignHolders.Select(holder => (JsonNode)holder.ProcessId)]),
            ["holdersThatWereOurs"] = 0,
            ["holdersAttributedToOneOfOurSessions"] = 0,
        });
    }

    /// <summary>
    /// A real Firefox, launched the way the product launches one: attributed to its own session,
    /// not registered for restart, and ended by the sweep only when nobody holds its session's
    /// lock.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    // This runs a sweep, so it must not run beside another one.
    [NotInParallel("stray-sweep")]
    public async Task AFirefoxWeLaunchedIsAttributedToItsSessionAndIsNotRegisteredForRestart()
    {
        // Without a payload or a Firefox this proves nothing, so it is reported as skipped, and a
        // release run refuses.
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();

        using var scratch = await ScratchDirectory.CreateAsync("firefox-attribution");

        // Two sessions: one this Firefox runs in, and one beside it with a lock file and no
        // browser, so that the attribution has something to choose from.
        var session = await NewSessionAsync(scratch, "driven");
        var bystander = await NewSessionAsync(scratch, "bystander");
        var profile = Path.Combine(session.FullPath, SessionLayout.ProfileFolderName);
        var bystanderProfile = Path.Combine(bystander.FullPath, SessionLayout.ProfileFolderName);

        _ = Directory.CreateDirectory(bystanderProfile);
        await File.WriteAllTextAsync(FirefoxProfile.LockFileIn(bystanderProfile), string.Empty);

        var config = BrowserConfiguration.ForSession(session, headed: false, ProvisionedBrowsers.Firefox, transcript: false, RunOptions.Default);
        var configFile = Path.Combine(scratch.Path, "playwright-mcp.json");

        // The product's own launch path, which also runs the preflight, here on a free profile.
        var options = await ChildLaunch.CreateAsync(
            RepositoryPayload.Layout,
            BrowserAiPaths.BrowsersDirectory,
            scratch.Path,
            configFile,
            config);

        // The raw client puts nothing of BrowserAI's between the assertion and the wire, and its
        // job ends the browser when an assertion fails.
        await using var child = await RawStdioClient.StartAsync(
            options.Command,
            options.Arguments,
            options.WorkingDirectory,
            options.Environment,
            LaunchPatience);

        _ = await child.InitializeAsync("2025-11-25");

        var navigated = await child.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>" },
        });

        // A browser that never came up would pass every check below.
        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true);

        var inTheJob = child.JobProcessIds().ToHashSet();
        var browsers = BrowserProcesses.RunningFrom(BrowserAiPaths.BrowsersDirectory)
            .Where(process => inTheJob.Contains(process.ProcessId))
            .ToList();

        await Assert.That(browsers.Count).IsGreaterThan(0);
        await Assert.That(browsers.All(process => string.Equals(process.ImagePath, BrowserAiPaths.FirefoxExecutable, StringComparison.OrdinalIgnoreCase))).IsTrue();

        // Restart registration, asked of the live processes. Playwright sends firefoxUserPrefs in
        // `Browser.enable`, once the browser runs, and Firefox then unregisters itself. The control
        // is `BrowserContainmentTests`, which starts Firefox without the preference and finds one
        // registration.
        var registered = browsers
            .Select(process => (process.ProcessId, process.ImagePath, Result: RestartRegistration.Of(process.ProcessId)))

            // A process that has ended since it was listed is no answer either way.
            .Where(entry => entry.Result is not (RestartRegistration.NotRegistered or RestartRegistration.Gone))
            .ToList();

        var offenders = registered.Select(entry =>
            $"pid {entry.ProcessId.ToString(CultureInfo.InvariantCulture)} answered 0x{entry.Result:X8} rather than ERROR_NOT_FOUND: {entry.ImagePath}");

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The preference reached the child, read from the child's own resolved configuration. The
        // profile has no user.js to look in: upstream writes one only for a Firefox driven over
        // BiDi. `loadConfig` does not validate its keys, so a key that upstream renamed would be
        // dropped in silence, and this catches it.
        var resolved = await ResolvedConfigAsync(child);
        var prefs = resolved["browser"]?["launchOptions"]?["firefoxUserPrefs"];

        await Assert.That(prefs).IsNotNull();
        await Assert.That((bool?)prefs![FirefoxProfile.RestartRegistrationPreference]).IsFalse();

        // The Restart Manager names the holder of this session's profile lock, and its pid and
        // start time match a process that runs BrowserAI's own binary.
        await Assert.That(File.Exists(FirefoxProfile.LockFileIn(profile))).IsTrue();

        var holders = FirefoxProfile.HoldersOf(profile);

        await Assert.That(holders.Count).IsGreaterThan(0);
        await Assert.That(holders.Any(holder =>
            browsers.Any(process =>
                process.ProcessId == holder.ProcessId
                && process.CreatedFileTime == holder.StartedFileTime))).IsTrue();

        // The bystander's lock exists and nobody holds it, so it attributes nothing.
        var bystanderHolders = FirefoxProfile.HoldersOf(bystanderProfile);

        await Assert.That(bystanderHolders.Count).IsEqualTo(0);

        var attributedPid = holders.First(holder =>
            browsers.Any(process => process.ProcessId == holder.ProcessId && process.CreatedFileTime == holder.StartedFileTime)).ProcessId;

        // The sweep, three ways.

        using var indexRoot = await ScratchDirectory.CreateAsync("firefox-sweep-index");
        var paths = new LocalAppDataPaths(indexRoot.Path);
        var index = new SessionIndex(paths, NullLogger.Instance);

        // 1. An index that does not know this session. The browser belongs to no session it knows,
        // so it is reported and not touched.
        await index.RecordAsync(bystander);

        var unknown = await SweepAsync(index);

        await Assert.That(unknown.Candidates).IsGreaterThan(0);
        await Assert.That(unknown.AttributedByProfileLock).IsEqualTo(0);
        await Assert.That(unknown.Unattributable.Select(entry => entry.ProcessId)).Contains(attributedPid);
        await Assert.That(unknown.Terminated).IsEmpty();

        // 2. The session is known and this test holds its lock, as a live session does. The browser
        // is attributed and left alone.
        await index.RecordAsync(session);

        var taken = await SessionLock.TryAcquireAsync(
            session,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Firefox, Purpose = "the live session that owns this browser" },
            NullLogger.Instance);

        await Assert.That(taken.Acquired).IsNotNull();

        StraySweepResult live;

        await using (taken.Acquired)
        {
            live = await SweepAsync(index);
        }

        await Assert.That(live.AttributedByProfileLock).IsGreaterThan(0);
        await Assert.That(live.Terminated.Select(entry => entry.ProcessId)).DoesNotContain(attributedPid);
        await Assert.That(live.Spared.Any(entry => entry.ProcessId == attributedPid)).IsTrue();
        await Assert.That(ProcessIdentity.IsAlive(attributedPid, holders.First(holder => holder.ProcessId == attributedPid).StartedFileTime)).IsTrue();

        // 3. The lock is released, as after a BrowserAI that died. The browser is a stray and is
        // ended.
        var swept = await SweepAsync(index);

        await Assert.That(swept.AttributedByProfileLock).IsGreaterThan(0);
        await Assert.That(swept.Terminated.Select(entry => entry.ProcessId)).Contains(attributedPid);

        // Firefox's lock file outlives its holder, unlike Chromium's, which Windows deletes when
        // its handle closes. So its existence proves nothing, and only a sharing violation does.
        var lockSurvived = await LockFileStillThereAsync(profile, attributedPid, holders, TestDefaults.ProcessHang);

        await RecordAsync("attribution", new JsonObject
        {
            ["browserProcessesInTheJob"] = browsers.Count,
            ["registeredForRestart"] = registered.Count,
            ["holdersOfTheSessionProfile"] = holders.Count,
            ["holdersOfTheBystanderProfile"] = bystanderHolders.Count,
            ["attributedByProfileLockWhenUnknown"] = unknown.AttributedByProfileLock,
            ["attributedByProfileLockWhenKnown"] = live.AttributedByProfileLock,
            ["terminatedOnceTheLockWasReleased"] = swept.Terminated.Count,
            ["lockFileSurvivedItsHoldersDeath"] = lockSurvived,
        });

        await Assert.That(lockSurvived).IsTrue();

        // And the file that stayed locks nothing, so the next launch on this profile is allowed.
        await Assert.That(FirefoxProfile.HoldersOf(profile).Count).IsEqualTo(0);
        await Assert.That(FirefoxProfile.Inspect(profile).MayLaunch).IsTrue();
    }

    /// <summary>
    /// Whether <c>parent.lock</c> is still on disk once its holder has gone. The wait is on the
    /// process and not on the lock: a Restart Manager query can take more than half a second, and
    /// asking whether a process lives takes microseconds.
    /// </summary>
    private static async Task<bool> LockFileStillThereAsync(
        string profile,
        int processId,
        IReadOnlyList<FileHolder> holders,
        TimeSpan patience)
    {
        var clock = Stopwatch.StartNew();
        var created = holders.First(holder => holder.ProcessId == processId).StartedFileTime;

        while (clock.Elapsed < patience && ProcessIdentity.IsAlive(processId, created))
        {
            await Task.Delay(100);
        }

        return File.Exists(FirefoxProfile.LockFileIn(profile));
    }

    /// <summary>
    /// The child's own merged configuration. Upstream puts each text section under a <c>###</c>
    /// heading, so the JSON is cut out of the answer.
    /// </summary>
    private static async Task<JsonObject> ResolvedConfigAsync(RawStdioClient child)
    {
        var answer = await child.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_get_config",
            ["arguments"] = new JsonObject(),
        });

        var text = string.Concat((answer["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));

        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}', StringComparison.Ordinal);

        return (start >= 0 && end > start
            ? JsonNode.Parse(text[start..(end + 1)])?.AsObject()
            : null)
            ?? throw new InvalidOperationException($"browser_get_config returned no JSON object: {text}");
    }

    /// <summary>
    /// Runs one sweep over the Firefox image only, so that it has no opinion about a Chromium
    /// another test has open. It waits for the machine-wide gate: asking again while somebody else
    /// holds it can lose every time.
    /// </summary>
    private static Task<StraySweepResult> SweepAsync(SessionIndex index) =>
        new StraySweep(
            [BrowserAiPaths.FirefoxExecutable],
            index,
            NullLogger.Instance,
            [BrowserAiPaths.FirefoxExecutable]).RunAsync(TestDefaults.ProcessHang);

    private static async Task<SessionPath> NewSessionAsync(ScratchDirectory scratch, string label)
    {
        var path = SessionPath.For(Path.Combine(scratch.Path, label));
        SessionFolders.Create(path);

        var result = await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Firefox, Purpose = $"firefox session {label}" },
            NullLogger.Instance);

        // Taken and released: a BrowserAI that exited leaves a browserai.lock that nothing holds.
        await result.Acquired.DisposeIfTakenAsync();

        return path;
    }

    /// <summary>
    /// Every process that runs the Firefox BrowserAI installed. The exact executable, because the
    /// browsers root holds Chromium too, and an image name would match the user's own Firefox.
    /// </summary>
    private static List<RunningImage> OurFirefoxProcesses() =>
        [.. BrowserProcesses.RunningFrom(BrowserAiPaths.BrowsersDirectory)
            .Where(process => string.Equals(process.ImagePath, BrowserAiPaths.FirefoxExecutable, StringComparison.OrdinalIgnoreCase))];

    private static List<int> OurFirefoxProcessIds() =>
        [.. OurFirefoxProcesses().Select(process => process.ProcessId)];

    /// <summary>
    /// Every Firefox profile of this Windows account that is not BrowserAI's. Nothing here opens or
    /// writes anything in them.
    /// </summary>
    private static List<string> ForeignFirefoxProfiles()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mozilla",
            "Firefox",
            "Profiles");

        if (!Directory.Exists(root))
        {
            return [];
        }

        try
        {
            return [.. Directory.EnumerateDirectories(root)];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static async Task WaitUntilFreeAsync(string profile, TimeSpan patience)
    {
        var clock = Stopwatch.StartNew();

        while (clock.Elapsed < patience && !FirefoxProfile.Inspect(profile).MayLaunch)
        {
            await Task.Delay(25);
        }
    }

    /// <summary>
    /// Writes the run's own numbers where a person who checks
    /// <c>internals/facts/firefox.md</c> again can read them.
    /// </summary>
    private static async Task RecordAsync(string label, JsonObject summary)
    {
        summary["utc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        var path = Path.Combine(RepositoryLayout.Root.FullName, ".work", $"firefox-{label}.json");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, summary.ToJsonString());
    }
}
