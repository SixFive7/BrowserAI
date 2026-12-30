// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>Downloads the browsers on first use, once per machine, and says how far it is.</summary>
/// <remarks>
/// <para>
/// <see cref="EnsureAsync"/> returns at once, so a session opens without waiting. A browser call waits
/// in <see cref="WaitUntilUsableAsync"/>, and the same child then uses the browser. Every upstream tool
/// needs the browser's program to exist, <c>browser_get_config</c> too, so they all wait; BrowserAI's
/// own tools need none and answer meanwhile.
/// </para>
/// <para>
/// The browsers root lies outside the installed version's folder, or every update would download the
/// browsers again. It has to be absolute, because a relative <c>PLAYWRIGHT_BROWSERS_PATH</c> resolves
/// against <c>INIT_CWD</c>.
/// </para>
/// <para>
/// The installer is upstream's own, out of the payload, so the revision comes from its
/// <c>browsers.json</c>. <c>PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD</c> does not stop it: upstream's
/// <c>install-browser</c> does not read that variable.
/// </para>
/// <para>
/// A machine-wide mutex keeps two processes from installing the same browser at once, which could mark
/// a half-unpacked folder complete. A process that does not get it starts no second download and
/// watches for the first one's marker. The mutex is held by a thread of its own
/// (<see cref="MachineMutex.HoldAsync"/>), because Windows lets only the thread that took a mutex
/// release it.
/// </para>
/// <para>
/// A second mutex, <see cref="InstallerTurn"/>, lets one installer at a time work in a browsers root,
/// whichever browser it installs. Without it the second one would wait for upstream's own lock, which
/// fails after 470 seconds, long before a slow download has ended, and which can be taken from an
/// installer that is still at work.
/// </para>
/// </remarks>
internal sealed partial class BrowserProvisioner : IDisposable
{
    /// <summary>Playwright's own timeout for a download that receives nothing, 30 seconds. BrowserAI relies on it and never sets it.</summary>
    public static TimeSpan UpstreamStallTimeout { get; } = SessionTimes.UpstreamDownloadStallTimeout;

    /// <summary>The variable that would change that timeout. A test checks that the installer does not get it.</summary>
    public const string UpstreamStallTimeoutVariable = "PLAYWRIGHT_DOWNLOAD_CONNECTION_TIMEOUT";

    /// <summary>The start of the mutex's name, which makes it one for the whole machine.</summary>
    public const string MutexPrefix = $@"{LockScopes.GlobalPrefix}BrowserAI-Provision-";

    /// <summary>The machine-wide name of the mutex for installs of one browser into one browsers root.</summary>
    /// <remarks>
    /// The root is part of it: two roots cannot harm each other, and a process waiting on the other root's
    /// install would wait for a marker that never appears in its own. It is the root as Windows calls it, with
    /// every link resolved, because a second BrowserAI can come to the same folder through a link, and as it is
    /// spelled when Windows does not say. It is a <c>Global\</c> name, because a name per logon session would let
    /// a Remote Desktop session and the console install into one folder at once.
    /// </remarks>
    public static string MutexNameFor(string browsersDirectory, string browser)
    {
        ArgumentNullException.ThrowIfNull(browsersDirectory);
        ArgumentNullException.ThrowIfNull(browser);

        var root = VolumeIdentity.DosSpellingOf(browsersDirectory, CanonicalPath.AncestorWalkLimit).Spelling ?? browsersDirectory;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{root.ToUpperInvariant()}|{browser.ToUpperInvariant()}"));

        return MutexPrefix + Convert.ToHexString(digest)[..LockScopes.PerDirectoryHashLength];
    }

    /// <summary>What <see cref="MutexNameFor"/> is asked for in place of a browser, to name the mutex that every installer over one browsers root takes.</summary>
    /// <remarks>
    /// Always taken after the family's own mutex and never before it, so two installs cannot wait for each
    /// other.
    /// </remarks>
    public const string InstallerTurn = "installer-turn";

    /// <summary>How many bytes each family's first download moves into an empty browsers root.</summary>
    public static IReadOnlyDictionary<string, long> FirstRunDownloadBytes { get; } =
        new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            // The sum of the content-length of three archives: the browser, ffmpeg and winldd. Measured at
            // chromium 1259 (160.0.8195.19) and firefox 1588 (162.0); a new Playwright changes them. How to
            // measure them again is in internals/facts/playwright-files.md, and
            // ProvisioningTests compares the two.
            [ProvisionedBrowsers.Chromium] = 331_064_119,
            [ProvisionedBrowsers.Firefox] = 136_410_539,
        };

    public static IReadOnlyDictionary<string, string> FirstRunDownloadSizes { get; } =
        FirstRunDownloadBytes.ToDictionary(
            entry => entry.Key,
            entry => Megabytes(entry.Value),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>The folder inside the browsers root that the installer downloads into, with one folder per family in it.</summary>
    /// <remarks>
    /// <para>
    /// Upstream downloads into the temporary folder and makes the browser's folder only when it unpacks,
    /// so without this nothing under the root would grow during a download, and
    /// <see cref="ProvisioningTimers.StallCap"/> would stop every install on a slow link. The installer gets
    /// this folder as its <c>TEMP</c> and <c>TMP</c>.
    /// </para>
    /// <para>
    /// The name must not begin with a browser's name: <see cref="RevisionPrune"/> removes folders by their
    /// prefix, and would take it from under a running installer.
    /// </para>
    /// </remarks>
    public const string DownloadDirectoryName = ".downloads";

    /// <summary>The folder inside the browsers root that one family's installer downloads into.</summary>
    public static string DownloadDirectoryOf(string browsersDirectory, string browser) =>
        Path.Combine(browsersDirectory, DownloadDirectoryName, Path.GetFileName(browser));

    /// <summary>How large one family's first download is, for a sentence. A family nobody has measured is named as such.</summary>
    public static string DownloadSizeFor(string browser)
    {
        ArgumentNullException.ThrowIfNull(browser);

        return FirstRunDownloadSizes.TryGetValue(browser, out var size)
            ? size
            : "a size nobody has measured for this browser";
    }

    private readonly ConcurrentDictionary<string, InstallAttempt> _attempts = new(StringComparer.OrdinalIgnoreCase);
    private readonly PayloadLayout _payload;
    private readonly ILogger _logger;
    private readonly ProvisioningTimers _timers;
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>Held while a call looks for a family's attempt and starts one, so that calls at the same moment share one.</summary>
    private readonly Lock _joining = new();
    private BrowsersManifest? _manifest;
    private int _disposed;

    /// <summary>Creates the provisioner for one process.</summary>
    /// <param name="payload">Where <c>node.exe</c>, <c>cli.js</c> and <c>browsers.json</c> lie.</param>
    /// <param name="browsersDirectory">The browsers root. It must be absolute.</param>
    /// <param name="loggerFactory">Where progress and failures go.</param>
    /// <param name="timers">The times to run against, by default the product's.</param>
    /// <exception cref="ArgumentException"><paramref name="browsersDirectory"/> is not absolute.</exception>
    public BrowserProvisioner(
        PayloadLayout payload,
        string browsersDirectory,
        ILoggerFactory loggerFactory,
        ProvisioningTimers? timers = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(browsersDirectory);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        if (!Path.IsPathFullyQualified(browsersDirectory))
        {
            throw new ArgumentException(
                $"The browsers root must be absolute, and '{browsersDirectory}' is not: it reaches the child as {ChildLaunch.BrowsersPathVariable}, and a relative value there resolves against INIT_CWD first.",
                nameof(browsersDirectory));
        }

        _payload = payload;
        BrowsersDirectory = browsersDirectory;
        _logger = loggerFactory.CreateLogger<BrowserProvisioner>();
        _timers = timers ?? new ProvisioningTimers();

        // Set here and not as initialisers, which cannot see the payload. An object initialiser still
        // replaces them.
        StartInstaller = (browser, root) => NodeInstallerRun.StartAsync(_payload, browser, root, _logger);
        PruneRevisions = async browser => _ = await RevisionPrune.RunAsync(
            BrowsersDirectory,
            await ManifestAsync().ConfigureAwait(false),
            await InstalledRevisions.ReadAsync(InstallRoot).ConfigureAwait(false),
            _logger,
            familyAlreadyHeld: browser).ConfigureAwait(false);
    }

    /// <summary>Where the installed BrowserAI is, whose browsers the prune after an install keeps. A test points it at a folder of its own.</summary>
    public string InstallRoot { get; init; } = StandardLocation.InstallRoot;

    /// <summary>How the installer is started. A test puts a double here, so that it needs no real download; everything else stays the product's.</summary>
    public Func<string, string, Task<IInstallerRun>> StartInstaller { get; init; }

    /// <summary>
    /// What an install that succeeded does about old revisions. Replaced by a test that proves that a
    /// prune which throws does not fail the install.
    /// </summary>
    public Func<string, Task> PruneRevisions { get; init; }

    /// <summary>What the browsers root weighs, the number the stall cap reads.</summary>
    /// <remarks>
    /// It gets the last number and answers with it when the root cannot be weighed, so that a failure does
    /// not count as progress. A test replaces it together with <see cref="ProvisioningTimers.Clock"/>.
    /// </remarks>
    public Func<string, long, long> WeighBrowsersRoot { get; init; } = static (root, previous) => ObservedBytes([root], previous);

    /// <summary>What a folder weighs that a reinstall is about to delete, or <c>-1</c> for unknown, because zero would say that nothing was there.</summary>
    /// <remarks>A test replaces it, to cancel the reinstall while it weighs.</remarks>
    public Func<string, long> WeighRemoved { get; init; } = static directory => FolderWeight.OfAllHere(directory) ?? -1;

    /// <summary>The browsers root this provisioner installs into. Always absolute.</summary>
    public string BrowsersDirectory { get; }

    /// <summary>Where a family's browser is, or would be.</summary>
    public async Task<string> DirectoryForAsync(string browser) =>
        Path.Combine(BrowsersDirectory, (await ManifestAsync().ConfigureAwait(false)).For(browser).DirectoryName);

    /// <summary>Says where a family stands without starting anything.</summary>
    public async Task<ProvisioningStatus> PeekAsync(string browser)
    {
        ArgumentNullException.ThrowIfNull(browser);

        var manifest = await ManifestAsync().ConfigureAwait(false);

        return StatusOf(browser, manifest, _attempts.TryGetValue(browser, out var attempt) ? attempt : null);
    }

    /// <summary>Where a family stands.</summary>
    /// <param name="browser">The family.</param>
    /// <param name="manifest">The payload's manifest.</param>
    /// <param name="attempt">The family's attempt in this process, or <see langword="null"/>.</param>
    /// <param name="alsoNeeds">A shared component without which this is not told as installed either, or <see langword="null"/>.</param>
    /// <returns>Where it stands.</returns>
    private ProvisioningStatus StatusOf(string browser, BrowsersManifest manifest, InstallAttempt? attempt, string? alsoNeeds = null)
    {
        var revision = manifest.For(browser);
        var directory = Path.Combine(BrowsersDirectory, revision.DirectoryName);

        // Read before the disk: an attempt that has ended writes nothing more, so an install that lands
        // between the two reads is not told as a failure.
        var running = attempt is { Task.IsCompleted: false };

        if (IsUsable(browser, manifest) && (alsoNeeds is null || !MissingHelpers(manifest).Contains(alsoNeeds)))
        {
            return new ProvisioningStatus(
                browser,
                ProvisioningState.Installed,
                directory,
                InstalledAt(revision, directory) + AboutTheRecorder(browser, manifest, running, attempt));
        }

        var missing = OnlyMissingBeside(browser, directory, manifest, alsoNeeds);

        if (running)
        {
            return Provisioning(browser, directory, revision, attempt!, missing);
        }

        if (attempt is not null && Result(attempt) is { Succeeded: false } result)
        {
            return new ProvisioningStatus(browser, ProvisioningState.Failed, directory, result.Detail)
            {
                NextAttemptIn = LeftOfThePause(attempt),
                OnlyMissing = missing,
            };
        }

        return new ProvisioningStatus(
            browser,
            ProvisioningState.Failed,
            directory,
            missing is { } helper
                ? $"{revision.Description} is at '{directory}', but {helper}, {WhatItIsFor(helper)}, is missing beside it, and no download is running."
                : $"{revision.Description} is not installed at '{directory}' and no download is running.")
        {
            OnlyMissing = missing,
        };
    }

    private static string InstalledAt(BrowserRevision revision, string directory) =>
        $"{revision.Description} is installed at '{directory}'.";

    /// <summary>
    /// What an answer about an installed browser adds while <c>ffmpeg</c> is missing: which recordings need
    /// it, and what is being done about it. Chromium writes an <c>.mp4</c> itself.
    /// </summary>
    /// <remarks>
    /// The only helper a usable browser can miss: Chromium starts without <c>winldd</c>, and a Firefox
    /// without it is not told as installed (<see cref="IsUsable"/>).
    /// </remarks>
    private string AboutTheRecorder(string browser, BrowsersManifest manifest, bool running, InstallAttempt? attempt)
    {
        if (!MissingHelpers(manifest).Contains(ProvisionedBrowsers.Recorder))
        {
            return string.Empty;
        }

        var missing = browser is ProvisionedBrowsers.Chromium
            ? $" Recording a video as '.webm' needs {ProvisionedBrowsers.Recorder} as well; a recording without a 'filename', or with one that ends in '.mp4', does not. {ProvisionedBrowsers.Recorder} is not installed"
            : $" Recording a video needs {ProvisionedBrowsers.Recorder} as well, which is not installed";

        return running
            ? $"{missing} yet and is being downloaded."
            : attempt is not null && Result(attempt) is { Succeeded: false } result
                ? $"{missing}: {result.Detail}"
                : $"{missing}.";
    }

    /// <summary>The shared helpers that are not complete.</summary>
    /// <remarks>
    /// Upstream installs them after the browser and marks each by itself, so a browser can be complete while
    /// one of them is still to come, or never came.
    /// </remarks>
    private List<string> MissingHelpers(BrowsersManifest manifest) =>
        [.. ProvisionedBrowsers.SharedComponents.Where(helper => !IsComplete(Path.Combine(BrowsersDirectory, manifest.For(helper).DirectoryName)))];

    /// <summary>Whether a family can be started: the browser is complete, and so is the helper it needs to start.</summary>
    private bool IsUsable(string browser, BrowsersManifest manifest) =>
        IsComplete(Path.Combine(BrowsersDirectory, manifest.For(browser).DirectoryName))
        && (ProvisionedBrowsers.NeededToStart(browser) is not { } helper || !MissingHelpers(manifest).Contains(helper));

    /// <summary>Whether a family's browser and every shared helper are complete, so that nothing is left to download.</summary>
    private bool IsWhole(string browser, BrowsersManifest manifest) =>
        IsComplete(Path.Combine(BrowsersDirectory, manifest.For(browser).DirectoryName)) && MissingHelpers(manifest).Count is 0;

    /// <summary>What is left of the pause after an attempt that has ended, or <see langword="null"/> once it is over.</summary>
    private TimeSpan? LeftOfThePause(InstallAttempt attempt)
    {
        var left = _timers.RetryPause - _timers.Clock.GetElapsedTime(attempt.Phase.Ended);

        return left > TimeSpan.Zero ? left : null;
    }

    /// <summary>Whether a call starts a new install where this process has made one before.</summary>
    /// <remarks>
    /// An attempt that failed is told first, or nobody would ever hear why, and then waits out
    /// <see cref="ProvisioningTimers.RetryPause"/>. One that succeeded starts again as soon as the browser is
    /// gone, or the helper that this call needs. Another helper that is missing beside a browser that works
    /// waits out the pause, because no call waits for it.
    /// </remarks>
    private bool MayStartAgain(string browser, string? alsoNeeds, InstallAttempt existing, BrowsersManifest manifest)
    {
        // The disk is read after the attempt, for the reason in StatusOf.
        if (!existing.Task.IsCompleted || IsWhole(browser, manifest))
        {
            return false;
        }

        var usable = IsUsable(browser, manifest);
        var enough = usable && (alsoNeeds is null || !MissingHelpers(manifest).Contains(alsoNeeds));

        return (Result(existing).Succeeded && !enough)
            || ((usable || existing.Phase.WasTold) && LeftOfThePause(existing) is null);
    }

    /// <summary>Makes sure a family is installed or being installed, and returns at once.</summary>
    /// <remarks>
    /// Safe to call every time: a running download is joined and not started again. A failure in this
    /// answer counts as told, and one from <see cref="PeekAsync"/> does not; see
    /// <see cref="MayStartAgain"/>.
    /// </remarks>
    /// <param name="browser">The family, as upstream names it.</param>
    /// <param name="alsoNeeds">A shared component without which this is not told as installed either, or <see langword="null"/>.</param>
    public async Task<ProvisioningStatus> EnsureAsync(string browser, string? alsoNeeds = null)
    {
        var (status, _, _) = await JoinAsync(browser, alsoNeeds).ConfigureAwait(false);

        return status;
    }

    /// <summary>What <see cref="EnsureAsync"/> does, with the attempt that was joined or started, or none when nothing is left to install.</summary>
    private async Task<(ProvisioningStatus Status, InstallAttempt? Attempt, BrowsersManifest Manifest)> JoinAsync(string browser, string? alsoNeeds = null)
    {
        ArgumentNullException.ThrowIfNull(browser);

        var manifest = await ManifestAsync().ConfigureAwait(false);

        // Runs at every session start and before every browser call, so it has to stay three metadata reads.
        if (IsWhole(browser, manifest))
        {
            var revision = manifest.For(browser);
            var directory = Path.Combine(BrowsersDirectory, revision.DirectoryName);

            return (new ProvisioningStatus(browser, ProvisioningState.Installed, directory, InstalledAt(revision, directory)), null, manifest);
        }

        InstallAttempt attempt;

        // A lock and not AddOrUpdate, whose factories may run several times for one key: each run would start
        // an install, and all but one would go on without anybody to see how they end.
        lock (_joining)
        {
            if (!_attempts.TryGetValue(browser, out var existing) || MayStartAgain(browser, alsoNeeds, existing, manifest))
            {
                existing = Start(browser, manifest);
                _attempts[browser] = existing;
            }

            attempt = existing;
        }

        var status = StatusOf(browser, manifest, attempt, alsoNeeds);

        if (status.State is ProvisioningState.Failed)
        {
            attempt.Phase.Tell();
        }

        return (status, attempt, manifest);
    }

    /// <summary>
    /// Waits until a family can be started, or until the install that was to bring it has ended without
    /// it. A browser call waits here.
    /// </summary>
    /// <remarks>
    /// It waits for one attempt and not for the browser, so an install that fails is told and not started
    /// again under the same call. It does not wait for the removal of old revisions, which comes after the
    /// browser, nor for the recorder unless the call records a video with it.
    /// </remarks>
    /// <param name="browser">The family, as upstream names it.</param>
    /// <param name="alsoNeeds">The shared component the call needs as well, or <see langword="null"/>.</param>
    /// <param name="standing">Told where the install stands, once before the wait and at every look.</param>
    /// <param name="cancellationToken">Ends the wait and not the install.</param>
    /// <returns>Installed, or failed with what the install said.</returns>
    public async Task<ProvisioningStatus> WaitUntilUsableAsync(string browser, string? alsoNeeds, Action<ProvisioningStatus> standing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(standing);

        var (status, attempt, manifest) = await JoinAsync(browser, alsoNeeds).ConfigureAwait(false);

        if (attempt is null || status.State is not ProvisioningState.Provisioning)
        {
            return status;
        }

        using var poll = new PeriodicTimer(_timers.Poll, _timers.Clock);

        while (status.State is ProvisioningState.Provisioning)
        {
            standing(status);

            // Only the end of the attempt leaves this wait unfinished, and then the loop is over: a PeriodicTimer
            // allows one wait at a time.
            _ = await Task.WhenAny(attempt.Task, WaitForNextPollAsync(poll, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            status = StatusOf(browser, manifest, attempt, alsoNeeds);
        }

        if (status.State is ProvisioningState.Failed)
        {
            attempt.Phase.Tell();
        }

        return status;
    }

    /// <summary>Waits until a family's install has ended, helpers and all, for a caller that asked for the install itself.</summary>
    public async Task<ProvisioningStatus> WaitAsync(string browser, CancellationToken cancellationToken = default)
    {
        var (status, attempt, manifest) = await JoinAsync(browser).ConfigureAwait(false);

        return await StandingAfterAsync(attempt?.Task, status, () => StatusOf(browser, manifest, attempt), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What a caller hears that waits for an install to end: where the browser stands once it has.</summary>
    /// <param name="install">The install, or <see langword="null"/> when nothing was left to do.</param>
    /// <param name="before">Where the browser stood when the install was joined. The answer only when there is no install.</param>
    /// <param name="now">Where the browser stands now.</param>
    /// <param name="cancellationToken">Ends the wait and not the install.</param>
    /// <returns>Where it stands.</returns>
    internal static async Task<ProvisioningStatus> StandingAfterAsync(
        Task? install,
        ProvisioningStatus before,
        Func<ProvisioningStatus> now,
        CancellationToken cancellationToken)
    {
        if (install is null)
        {
            return before;
        }

        // Looked at again after the end, also for an install that has ended already: it can have ended after
        // that first look, which then still says that it runs.
        await install.WaitAsync(cancellationToken).ConfigureAwait(false);
        return now();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // Makes the watching loop stop the installer, so that no download outlives the process that wanted it.
        _stopping.Cancel();
        _stopping.Dispose();
    }

    private static bool IsComplete(string directory) =>
        File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker));

    /// <summary>How a finished attempt ended.</summary>
    /// <remarks>Read from the attempt, which records it as its last step, because the build refuses a task's <c>Result</c>.</remarks>
    private static ProvisioningResult Result(InstallAttempt attempt) =>
        attempt.Task.IsCompletedSuccessfully && attempt.Phase.Outcome is { } outcome
            ? outcome
            : new ProvisioningResult(false, "The provisioning task itself failed.");

    /// <summary>The status of an install that has not ended, with the sentence that says what it is doing and what a browser call does meanwhile.</summary>
    /// <param name="browser">The family.</param>
    /// <param name="directory">Where the browser is, or will be.</param>
    /// <param name="revision">Its revision.</param>
    /// <param name="attempt">The install.</param>
    /// <param name="missing">The one shared component that is still missing beside a complete browser, or <see langword="null"/>.</param>
    private static ProvisioningStatus Provisioning(
        string browser,
        string directory,
        BrowserRevision revision,
        InstallAttempt attempt,
        string? missing) =>
        new(
            browser,
            ProvisioningState.Provisioning,
            directory,
            attempt.Phase.IsWaitingForAnotherProcess

                // It does not say "is being downloaded": this process cannot see whether the other one downloads,
                // unpacks or removes old revisions. See AttemptPhase.
                ? $"Another BrowserAI process holds the provisioning lock for {browser}; this one is watching for its completion marker into '{directory}', not starting a second copy, and has been since {attempt.Started.ToString("O", CultureInfo.InvariantCulture)}. {ABrowserToolWaits}"
                : attempt.Phase.IsWaitingForItsTurn
                    ? $"{missing ?? revision.Description} waits for the install of another browser to end, because BrowserAI installs one at a time, and is downloaded after it; asked for at {attempt.Started.ToString("O", CultureInfo.InvariantCulture)}. {ABrowserToolWaits}"
                    : $"{Coming(revision, directory, missing)}; started {attempt.Started.ToString("O", CultureInfo.InvariantCulture)}. {ABrowserToolWaits}")
        {
            Progress = attempt.Phase.Reading(DownloadBytesFor(browser)),
            OnlyMissing = missing,
            ByAnotherProcess = attempt.Phase.IsWaitingForAnotherProcess,
            WaitsForItsTurn = attempt.Phase.IsWaitingForItsTurn,
        };

    /// <summary>What a session's first browser call does while its browser is on its way.</summary>
    private const string ABrowserToolWaits = "Use the browser tools as usual: one that is called now waits until the browser is there and then runs.";

    /// <summary>
    /// The shared component that is still missing beside a complete browser: the one it needs to start, or
    /// else the one asked for as well. <see langword="null"/> when neither is, or the browser is not there
    /// itself.
    /// </summary>
    private string? OnlyMissingBeside(string browser, string directory, BrowsersManifest manifest, string? alsoNeeds)
    {
        if (!IsComplete(directory))
        {
            return null;
        }

        var missing = MissingHelpers(manifest);

        return ProvisionedBrowsers.NeededToStart(browser) is { } toStart && missing.Contains(toStart) ? toStart
            : alsoNeeds is not null && missing.Contains(alsoNeeds) ? alsoNeeds
            : null;
    }

    /// <summary>What is on its way: the browser, or the one component a complete one still misses.</summary>
    private static string Coming(BrowserRevision revision, string directory, string? missing) =>
        missing is not null
            ? $"{revision.Description} is at '{directory}', and {missing}, {WhatItIsFor(missing)}, is being downloaded beside it"
            : $"{revision.Description} is being downloaded into '{directory}'";

    /// <summary>What a shared component is there for, as the middle of a sentence about it.</summary>
    private static string WhatItIsFor(string helper) =>
        helper is ProvisionedBrowsers.Recorder ? "which this recording needs" : "which it needs to start";

    /// <summary>How many bytes one family's first download moves, or <c>0</c> when nobody has measured it, which gives a progress without a percentage.</summary>
    public static long DownloadBytesFor(string browser)
    {
        ArgumentNullException.ThrowIfNull(browser);

        return FirstRunDownloadBytes.TryGetValue(browser, out var bytes) ? bytes : 0;
    }

    /// <summary>The payload's manifest, read once.</summary>
    private async Task<BrowsersManifest> ManifestAsync() => _manifest ??= await BrowsersManifest.ReadAsync(_payload).ConfigureAwait(false);

    /// <summary>A byte count in decimal megabytes, the unit the download sizes are quoted in.</summary>
    internal static string Megabytes(long bytes) =>
        $"{(bytes / 1_000_000d).ToString("F1", CultureInfo.InvariantCulture)} MB";
}

