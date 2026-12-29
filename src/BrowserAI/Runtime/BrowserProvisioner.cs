// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>Where a browser family stands on this machine now.</summary>
internal enum ProvisioningState
{
    /// <summary>The browser is there and complete: its folder carries upstream's completion marker, which upstream itself does not check at a launch.</summary>
    Installed,

    /// <summary>
    /// The browser is being made ready, here or in another BrowserAI process. Browser calls wait for it
    /// (<see cref="BrowserProvisioner.WaitUntilUsableAsync"/>).
    /// </summary>
    /// <remarks>
    /// It may be waiting for another process or for the install of another browser, removing what a broken
    /// install left, downloading, unpacking or removing old revisions. The sentence beside the state says
    /// which, as far as this process knows.
    /// </remarks>
    Provisioning,

    /// <summary>The last attempt ended badly, or there was none. The detail says which.</summary>
    Failed,
}

/// <summary>What the browsers root holds for one family, and why.</summary>
/// <param name="Browser">The family asked about.</param>
/// <param name="State">Where it stands.</param>
/// <param name="Directory">Where the browser is, or would be.</param>
/// <param name="Detail">A sentence that a person or a model can act on.</param>
internal sealed record ProvisioningStatus(string Browser, ProvisioningState State, string Directory, string Detail)
{
    /// <summary>How far a running install is, or <see langword="null"/> when none runs or none has been measured yet.</summary>
    /// <remarks>Numbers and not a sentence, because <c>SessionErrors.WaitsForTheDownload</c> writes its own.</remarks>
    public ProvisioningProgress? Progress { get; init; }

    /// <summary>
    /// When the browser itself is complete and this is not told as installed: the shared component that is
    /// missing, which the browser cannot start without, or which the caller asked for as well.
    /// </summary>
    public string? OnlyMissing { get; init; }

    /// <summary>
    /// Whether the install is another BrowserAI process's, which this one waits for. It has started no
    /// download, and <see cref="Progress"/> counts from the moment it began to wait.
    /// </summary>
    public bool ByAnotherProcess { get; init; }

    /// <summary>Whether the install waits for the install of another browser to end, and has started no download yet.</summary>
    public bool WaitsForItsTurn { get; init; }

    /// <summary>
    /// On a <see cref="ProvisioningState.Failed"/> answer: how long BrowserAI still waits before a browser
    /// call starts the next install, or <see langword="null"/> when the next one starts it.
    /// </summary>
    public TimeSpan? NextAttemptIn { get; init; }
}

/// <summary>How far an install is, measured on the disk.</summary>
/// <remarks>
/// Bytes on disk are the only sign there is: <c>@playwright/mcp</c> sends no progress, and the
/// installer's own percentages are switched off with <c>--no-progress</c>. The number behind it falls
/// once, when upstream removes the archive it has unpacked.
/// </remarks>
/// <param name="Written">
/// What this attempt has added to the two folders that are this family's own, the one it downloads into
/// and the browser's. The rest of the browsers root is left out, because another family can grow or be
/// removed there at the same time. Counted from the first look, because an install that broke off may have
/// left something in them.
/// </param>
/// <param name="DownloadBytes">What this family's download costs in total, or 0 when nobody has measured it.</param>
/// <param name="Elapsed">How long this attempt has been running.</param>
/// <param name="Extracting">Whether the browser's folder has appeared, which is when unpacking begins.</param>
internal sealed record ProvisioningProgress(long Written, long DownloadBytes, TimeSpan Elapsed, bool Extracting);

/// <summary>The times an install runs against, in one place so that a test can shorten them.</summary>
/// <remarks>
/// Upstream's own timeout per socket is not among them, because BrowserAI leaves it as it is; see
/// <see cref="BrowserProvisioner.UpstreamStallTimeout"/>.
/// </remarks>
internal sealed record ProvisioningTimers
{
    /// <summary>How long an install may write nothing at all under the browsers root before it is stopped.</summary>
    /// <remarks>
    /// <para>
    /// A cap on standing still and not on the total, because a total stops only a slow link that works. A
    /// download that has died is ended by upstream's own timeout long before this.
    /// </para>
    /// <para>
    /// It must stay above 470 seconds. Upstream has a lock of its own on the browsers root, and an installer
    /// that meets it waits that long without writing anything and then fails. BrowserAI never starts two
    /// installers over one root, but a BrowserAI of before that rule can still have one running there. The
    /// download is counted too, because it goes into
    /// <see cref="BrowserProvisioner.DownloadDirectoryName"/> inside the root (internals/kb/playwright.md).
    /// </para>
    /// </remarks>
    public TimeSpan StallCap { get; init; } = SessionTimes.ProvisioningStallCap;

    /// <summary>How long everything after the browser's own folder first appears may take: unpacking it, and the small helpers after it.</summary>
    /// <remarks>
    /// Upstream makes that folder when it starts to unpack. Generous, because the installer runs at low
    /// disk priority, and Windows may serve it only once in 500 ms while other programs keep the disk
    /// busy. Past the cap an incomplete browser is thrown away, so a cap that is too short would never let
    /// such a machine have one. An unpacking that stands still is ended by <see cref="StallCap"/>; this one
    /// is for an unpacking that never ends.
    /// </remarks>
    public TimeSpan ExtractionCap { get; init; } = SessionTimes.ProvisioningExtractionCap;

    /// <summary>How often a running install is looked at.</summary>
    public TimeSpan Poll { get; init; } = SessionTimes.ProvisioningPoll;

    /// <summary>The most time that counts for <see cref="StallCap"/> and <see cref="ExtractionCap"/> between two looks, however long it was.</summary>
    /// <remarks>
    /// The clock goes on while the computer sleeps and the installer does not, so without this the first
    /// look after a night would stop a working install.
    /// </remarks>
    public TimeSpan LongestLook { get; init; } = SessionTimes.ProvisioningLongestLook;

    /// <summary>How long after an install that failed the next one may start, so that an agent that keeps calling does not download again and again.</summary>
    public TimeSpan RetryPause { get; init; } = SessionTimes.ProvisioningRetryPause;

    /// <summary>The clock behind every time above and behind the wait between two looks, so that a test can drive both.</summary>
    /// <remarks>
    /// The caps look at the bytes on disk as well, so a test that replaces the clock replaces
    /// <see cref="BrowserProvisioner.WeighBrowsersRoot"/> too.
    /// </remarks>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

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
    /// install would wait for a marker that never appears in its own. It is a <c>Global\</c> name, because
    /// a name per logon session would let a Remote Desktop session and the console install into one folder
    /// at once.
    /// </remarks>
    public static string MutexNameFor(string browsersDirectory, string browser)
    {
        ArgumentNullException.ThrowIfNull(browsersDirectory);
        ArgumentNullException.ThrowIfNull(browser);

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{browsersDirectory.ToUpperInvariant()}|{browser.ToUpperInvariant()}"));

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
            // measure them again is in internals/kb/playwright.md, and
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

    private readonly ConcurrentDictionary<string, Attempt> _attempts = new(StringComparer.OrdinalIgnoreCase);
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
    private ProvisioningStatus StatusOf(string browser, BrowsersManifest manifest, Attempt? attempt, string? alsoNeeds = null)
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
                InstalledAt(revision, directory) + AboutTheRecorder(manifest, running, attempt));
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
    /// What an answer about an installed browser adds while <c>ffmpeg</c> is missing: that recording a video
    /// needs it, and what is being done about it.
    /// </summary>
    /// <remarks>
    /// The only helper a usable browser can miss: Chromium starts without <c>winldd</c>, and a Firefox
    /// without it is not told as installed (<see cref="IsUsable"/>).
    /// </remarks>
    private string AboutTheRecorder(BrowsersManifest manifest, bool running, Attempt? attempt)
    {
        if (!MissingHelpers(manifest).Contains(ProvisionedBrowsers.Recorder))
        {
            return string.Empty;
        }

        var missing = $" Recording a video needs {ProvisionedBrowsers.Recorder} as well, which is not installed";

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
    private TimeSpan? LeftOfThePause(Attempt attempt)
    {
        var left = _timers.RetryPause - _timers.Clock.GetElapsedTime(attempt.Phase.Ended);

        return left > TimeSpan.Zero ? left : null;
    }

    /// <summary>Whether a call starts a new install where this process has made one before.</summary>
    /// <remarks>
    /// An attempt that failed is told first, or nobody would ever hear why, and then waits out
    /// <see cref="ProvisioningTimers.RetryPause"/>. One that succeeded starts again as soon as the browser is
    /// gone. A helper missing beside a browser that works waits out the pause, because no call waits for it.
    /// </remarks>
    private bool MayStartAgain(string browser, Attempt existing, BrowsersManifest manifest)
    {
        // The disk is read after the attempt, for the reason in StatusOf.
        if (!existing.Task.IsCompleted || IsWhole(browser, manifest))
        {
            return false;
        }

        var usable = IsUsable(browser, manifest);

        return (Result(existing).Succeeded && !usable)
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
    private async Task<(ProvisioningStatus Status, Attempt? Attempt, BrowsersManifest Manifest)> JoinAsync(string browser, string? alsoNeeds = null)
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

        Attempt attempt;

        // A lock and not AddOrUpdate, whose factories may run several times for one key: each run would start
        // an install, and all but one would go on without anybody to see how they end.
        lock (_joining)
        {
            if (!_attempts.TryGetValue(browser, out var existing) || MayStartAgain(browser, existing, manifest))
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

        using var ticker = new PollTicker(_timers.Clock, _timers.Poll);

        while (status.State is ProvisioningState.Provisioning)
        {
            standing(status);

            _ = await Task.WhenAny(attempt.Task, ticker.WaitForNextPollAsync(cancellationToken)).ConfigureAwait(false);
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

    /// <summary>Deletes a family's browser and installs it again.</summary>
    /// <remarks>
    /// <para>
    /// There is a time without a browser, because Windows does not rename a folder with open programs in it,
    /// so the new one cannot be put in place in one step. The caller makes sure that no browser runs from
    /// the folder.
    /// </para>
    /// <para>
    /// This method makes sure that no install writes into it, by holding the mutex across the delete.
    /// Otherwise a running installer would mark a folder complete from which files were just deleted: every
    /// check would then call it installed, and every launch would fail. The mutex is released before
    /// <see cref="WaitAsync"/>, or the install that this starts would wait for it.
    /// </para>
    /// </remarks>
    /// <param name="browser">The family, as upstream names it.</param>
    /// <param name="begins">Called when no install is in the way and the delete begins.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>What was removed, what would not go, and where the new browser stands.</returns>
    public async Task<ReinstallOutcome> ReinstallAsync(string browser, Action? begins = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(browser);

        var revision = (await ManifestAsync().ConfigureAwait(false)).For(browser);
        var directory = Path.Combine(BrowsersDirectory, revision.DirectoryName);

        var (removed, untouched, removedBytes, failures) = await RemoveForReinstallAsync(browser, directory, begins).ConfigureAwait(false);

        if (!removed)
        {
            // An install is running, so nothing was deleted, and the answer has to say so.
            ProvisioningLog.ReinstallDeferred(_logger, browser, directory);

            return new ReinstallOutcome(
                browser,
                directory,
                Deleted: false,
                RemovedBytes: 0,
                Failures: [],
                new ProvisioningStatus(
                    browser,
                    ProvisioningState.Failed,
                    directory,
                    $"{browser} is being provisioned into '{directory}' right now, so nothing was deleted and nothing was downloaded. "
                    + "Deleting a tree an installer is extracting into produces a directory that is neither the old install nor the new one, and upstream then marks it complete."));
        }

        if (failures.Count is not 0)
        {
            // Installing over what is left would mark a mix of the old and the new browser complete.
            return new ReinstallOutcome(
                browser,
                directory,
                Deleted: true,
                removedBytes,
                failures,
                new ProvisioningStatus(
                    browser,
                    ProvisioningState.Failed,
                    directory,
                    $"'{directory}' was not fully removed, so nothing was re-downloaded on top of it."))
            {
                Untouched = untouched,
            };
        }

        var status = await WaitAsync(browser, cancellationToken).ConfigureAwait(false);

        if (status.State is ProvisioningState.Failed)
        {
            // The answer to this call tells the failure. So it is not kept for the next call to hear, and does
            // not hold the next download back.
            _ = _attempts.TryRemove(browser, out _);
        }

        return new ReinstallOutcome(browser, directory, Deleted: true, removedBytes, failures, status);
    }

    /// <summary>Where each shared component is, or would be, in the order of <see cref="ProvisionedBrowsers.SharedComponents"/>.</summary>
    public async Task<IReadOnlyList<string>> SharedComponentDirectoriesAsync()
    {
        var manifest = await ManifestAsync().ConfigureAwait(false);

        return [.. ProvisionedBrowsers.SharedComponents.Select(component => Path.Combine(BrowsersDirectory, manifest.For(component).DirectoryName))];
    }

    /// <summary>Deletes every shared component and downloads them again.</summary>
    /// <remarks>
    /// <para>
    /// It holds three mutexes, both families' and one of its own, from the delete to the end of the install,
    /// because an install of either family writes into the same folders. It waits for none of them, so it
    /// cannot deadlock with a process that takes them in another order: it lets go of what it has and says
    /// that an install is running.
    /// </para>
    /// <para>
    /// Upstream's own lock on the browsers root does not make this unnecessary. It keeps two installs apart,
    /// and knows nothing of the delete that comes first here.
    /// </para>
    /// </remarks>
    /// <param name="begins">Called when no install is in the way and the delete begins.</param>
    /// <param name="cancellationToken">
    /// The caller's token. It is listened to until the delete begins and not after it: the caller holds the
    /// claim that keeps sessions away until this returns, and a session needs these components.
    /// </param>
    /// <returns>What was removed, what would not go, and where the components stand.</returns>
    public async Task<ReinstallOutcome> ReinstallSharedAsync(Action? begins = null, CancellationToken cancellationToken = default)
    {
        var directories = await SharedComponentDirectoriesAsync().ConfigureAwait(false);

        return await ReinstallSharedHeldAsync(directories, begins, cancellationToken).ConfigureAwait(false);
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

    /// <summary>The deleting half of <see cref="ReinstallAsync"/>, with the machine-wide mutex held.</summary>
    /// <remarks>
    /// It does not wait for the mutex: while an install runs it deletes nothing and says so, and the tool
    /// asks again. A mutex whose holder died counts as taken, or one crashed installer would stop every
    /// reinstall until the machine restarts.
    /// </remarks>
    /// <param name="browser">The family.</param>
    /// <param name="directory">Its revision directory.</param>
    /// <param name="begins">Called once the mutex is held.</param>
    /// <returns>
    /// Whether an install was out of the way, whether the browser is still as it was, what was there, and
    /// what would not go.
    /// </returns>
    private async Task<(bool Removed, bool Untouched, long RemovedBytes, List<string> Failures)> RemoveForReinstallAsync(string browser, string directory, Action? begins)
    {
        using var mutex = MachineMutex.Create(MutexNameFor(BrowsersDirectory, browser));

        var held = await mutex.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

        try
        {
            if (!held.Held)
            {
                return (false, true, 0, []);
            }

            begins?.Invoke();

            var removedBytes = await SizeOfAsync(directory).ConfigureAwait(false);
            var failures = new List<string>();

            ProvisioningLog.Reinstalling(_logger, browser, directory);

            var untouched = !await FileSystemThread.RunAsync(() => TreeDelete.RemoveMarkedHere(directory, BrowsersManifest.InstallationCompleteMarker, failures)).ConfigureAwait(false);

            // Or the finished attempt would make EnsureAsync believe that the browser is still there.
            _ = _attempts.TryRemove(browser, out _);

            return (true, untouched, removedBytes, failures);
        }
        finally
        {
            await held.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The whole of <see cref="ReinstallSharedAsync"/>, which takes the three mutexes and holds them.</summary>
    private async Task<ReinstallOutcome> ReinstallSharedHeldAsync(IReadOnlyList<string> directories, Action? begins, CancellationToken cancellationToken)
    {
        // Two lists, because the one that was opened and not taken has to be disposed and must not be
        // released.
        var created = new List<MachineMutex>();
        var acquired = new List<MutexHold>();

        try
        {
            foreach (var name in ProvisionedBrowsers.Families.Append(ProvisionedBrowsers.Shared))
            {
                var mutex = MachineMutex.Create(MutexNameFor(BrowsersDirectory, name));
                created.Add(mutex);

                // A mutex whose holder died counts as taken, as for a family.
                var held = await mutex.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

                if (!held.Held)
                {
                    var kept = string.Join(", ", directories);

                    ProvisioningLog.ReinstallDeferred(_logger, name, kept);

                    return Unchanged(
                        directories,
                        $"{name} is being provisioned right now, and a {name} install also writes the shared components -- so nothing was deleted and nothing was downloaded. "
                        + "Deleting a tree an installer is extracting into produces a directory that is neither the old install nor the new one, and upstream then marks it complete.");
                }

                acquired.Add(held);
            }

            cancellationToken.ThrowIfCancellationRequested();
            begins?.Invoke();

            return await RebuildSharedAsync(directories).ConfigureAwait(false);
        }
        finally
        {
            for (var index = acquired.Count - 1; index >= 0; index--)
            {
                await acquired[index].DisposeAsync().ConfigureAwait(false);
            }

            for (var index = created.Count - 1; index >= 0; index--)
            {
                created[index].Dispose();
            }
        }
    }

    /// <summary>The delete and the install of the shared components, with every mutex held.</summary>
    /// <remarks>One run of the installer brings every component that is missing, and each is then checked by its own marker.</remarks>
    private async Task<ReinstallOutcome> RebuildSharedAsync(IReadOnlyList<string> directories)
    {
        var sizes = await FileSystemThread.RunAsync(() => directories.Select(SizeOfHere).ToList()).ConfigureAwait(false);
        var removedBytes = sizes.Contains(-1) ? -1 : sizes.Sum();
        var failures = new List<string>();
        var touched = false;

        foreach (var directory in directories)
        {
            ProvisioningLog.Reinstalling(_logger, ProvisionedBrowsers.Shared, directory);

            if (!await FileSystemThread.RunAsync(() => TreeDelete.RemoveMarkedHere(directory, BrowsersManifest.InstallationCompleteMarker, failures)).ConfigureAwait(false))
            {
                break;
            }

            touched = true;
        }

        if (failures.Count is not 0)
        {
            return new ReinstallOutcome(
                ProvisionedBrowsers.Shared,
                directories[0],
                Deleted: true,
                removedBytes,
                failures,
                new ProvisioningStatus(
                    ProvisionedBrowsers.Shared,
                    ProvisioningState.Failed,
                    directories[0],
                    "The shared components were not fully removed, so nothing was re-downloaded on top of them."))
            {
                Directories = directories,
                Untouched = !touched,
            };
        }

        var manifest = await ManifestAsync().ConfigureAwait(false);
        var revision = manifest.For(ProvisionedBrowsers.SharedInstallTarget);
        var target = Path.Combine(BrowsersDirectory, revision.DirectoryName);
        var result = await RunInstallerAsync(ProvisionedBrowsers.SharedInstallTarget, manifest, target, new AttemptPhase()).ConfigureAwait(false);

        // Every component's own marker, and not the exit code alone: an install that left one out would
        // otherwise be told as a success.
        var incomplete = directories.Where(directory => !IsComplete(directory)).ToList();

        var status = result.Succeeded && incomplete.Count is 0
            ? new ProvisioningStatus(
                ProvisionedBrowsers.Shared,
                ProvisioningState.Installed,
                target,
                $"The shared components ({string.Join(", ", ProvisionedBrowsers.SharedComponents)}) were downloaded again into '{BrowsersDirectory}'. {result.Detail}")
            : new ProvisioningStatus(
                ProvisionedBrowsers.Shared,
                ProvisioningState.Failed,
                target,
                incomplete.Count is 0
                    ? result.Detail
                    : $"{result.Detail} These are still incomplete and carry no '{BrowsersManifest.InstallationCompleteMarker}': {string.Join(", ", incomplete)}.");

        return new ReinstallOutcome(ProvisionedBrowsers.Shared, target, Deleted: true, removedBytes, failures, status)
        {
            Directories = directories,
        };
    }

    /// <summary>An outcome of the shared components that changed nothing, with the reason.</summary>
    private static ReinstallOutcome Unchanged(IReadOnlyList<string> directories, string detail) =>
        new(
            ProvisionedBrowsers.Shared,
            directories[0],
            Deleted: false,
            RemovedBytes: 0,
            Failures: [],
            new ProvisioningStatus(ProvisionedBrowsers.Shared, ProvisioningState.Failed, directories[0], detail))
        {
            Directories = directories,
        };

    private static bool IsComplete(string directory) =>
        File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker));

    /// <summary>Whether a mutex whose holder died is a reason to delete the browser: only when the browser is not marked complete.</summary>
    /// <remarks>
    /// The holder keeps the mutex through <see cref="PruneAsync"/>, which is slow on a busy machine, so it
    /// may well have died after the browser was complete. Deleting then would take a browser away from under
    /// the sessions that use it.
    /// </remarks>
    internal static bool AbandonedTreeIsUnusable(MutexAcquisition acquisition, string directory) =>
        acquisition is MutexAcquisition.AcquiredAbandoned && !IsComplete(directory);

    /// <summary>How a finished attempt ended.</summary>
    /// <remarks>Read from the attempt, which records it as its last step, because the build refuses a task's <c>Result</c>.</remarks>
    private static ProvisioningResult Result(Attempt attempt) =>
        attempt.Task.IsCompletedSuccessfully && attempt.Phase.Outcome is { } outcome
            ? outcome
            : new ProvisioningResult(false, "The provisioning task itself failed.");

    private static Task<long> SizeOfAsync(string directory) => FileSystemThread.RunAsync(() => SizeOfHere(directory));

    private static long SizeOfHere(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                ? FileSystemThread.Here.Files(directory, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length)
                : 0;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Unknown, and not zero, which would say that nothing was there.
            return -1;
        }
    }

    /// <summary>Weighs the browsers root through <see cref="WeighBrowsersRoot"/>, on the file-system thread.</summary>
    private Task<long> WeighAsync(long previous) => FileSystemThread.RunAsync(() => WeighBrowsersRoot(BrowsersDirectory, previous));

    /// <summary>Weighs the two folders only this family's install writes into, for <see cref="ProvisioningProgress.Written"/>.</summary>
    private Task<long> WeighOwnAsync(string browser, string directory, long previous) =>
        FileSystemThread.RunAsync(() => ObservedBytes([DownloadDirectoryOf(BrowsersDirectory, browser), directory], previous));

    /// <summary>Every byte under the given folders, or the last number when they cannot be read.</summary>
    /// <remarks>
    /// The installer writes and deletes there while this counts, so files that vanish have to be tolerated.
    /// The last number, so that a failure does not count as progress.
    /// </remarks>
    private static long ObservedBytes(IReadOnlyList<string> folders, long previous)
    {
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };

            return folders
                .Where(static folder => new DirectoryInfo(folder).Exists)
                .Sum(folder => FileSystemThread.Here.FilesWithSizes(folder, "*", options).Sum(file => file.Length));
        }
#pragma warning disable CA1031 // A failed measurement must not fail the install it measures.
        catch (Exception)
#pragma warning restore CA1031
        {
            return previous;
        }
    }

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
        Attempt attempt,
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

    /// <summary>Removes browser revisions that nothing needs any more. It never fails.</summary>
    /// <remarks>
    /// BrowserAI does this itself, because it switches upstream's own clean-up off with
    /// <c>PLAYWRIGHT_SKIP_BROWSER_GC</c>. The caller holds the family's mutex, and the prune is told so,
    /// because it could not take that mutex a second time. Without the catch, a prune that throws would be
    /// logged as a failed install.
    /// </remarks>
    private async Task PruneAsync(string browser)
    {
        try
        {
            await PruneRevisions(browser).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Freeing disk space is no reason to fail an install that succeeded.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PruneLog.PassFailed(_logger, failure);
        }
    }

    private Attempt Start(string browser, BrowsersManifest manifest)
    {
        var started = DateTimeOffset.Now;
        var phase = new AttemptPhase();

        // Queued, so that the caller returns at once. The attempt records the outcome as its last step, where
        // Result reads it.
        var task = Task.Run(async () =>
        {
            var result = await InstallAsync(browser, manifest, phase).ConfigureAwait(false);

            phase.Finish(result, _timers.Clock.GetTimestamp());
            return result;
        });

        return new Attempt(task, started, phase);
    }

    private async Task<ProvisioningResult> InstallAsync(string browser, BrowsersManifest manifest, AttemptPhase phase)
    {
        var revision = manifest.For(browser);
        var directory = Path.Combine(BrowsersDirectory, revision.DirectoryName);

        try
        {
            using var mutex = MachineMutex.Create(MutexNameFor(BrowsersDirectory, browser));

            // No wait: a process that does not get the mutex watches for the other one's marker and starts no
            // second download.
            var held = await mutex.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

            if (!held.Held)
            {
                ProvisioningLog.AnotherProcessIsInstalling(_logger, browser);

                // So that the sentence a caller reads says that this process waits.
                phase.EnterWait();

                try
                {
                    var (finished, taken) = await WaitForAnotherProcessAsync(browser, manifest, directory, mutex, phase).ConfigureAwait(false);

                    if (finished is not null)
                    {
                        return finished;
                    }

                    held = taken!;
                }
                finally
                {
                    phase.LeaveWait();
                }
            }

            var acquisition = held.Acquisition;

            try
            {
                if (AbandonedTreeIsUnusable(acquisition, directory))
                {
                    // The holder died in the middle of its install. Installing over what it left would not repair it.
                    ProvisioningLog.AbandonedInstallFound(_logger, browser, directory);
                    await TreeDelete.RemoveAsync(directory, []).ConfigureAwait(false);
                }

                // Looked at again, because another process may have finished in the meantime. The installer skips what
                // carries its marker, so for a missing helper it fetches only that.
                var result = IsWhole(browser, manifest)
                    ? AlreadyInstalled(revision, directory)
                    : await RunInstallerAsync(browser, manifest, directory, phase).ConfigureAwait(false);

                if (result.Succeeded)
                {
                    // A new revision has landed, so an older one may not be needed any more. The background does the same
                    // at every start; see RevisionPrune.
                    await PruneAsync(browser).ConfigureAwait(false);
                }

                return result;
            }
            finally
            {
                await held.DisposeAsync().ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // A failed install is told as a state with a reason and must not end the process.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            ProvisioningLog.Failed(_logger, browser, failure);
            // The failure's own words without its .NET type, because a model reads them. The log has the type.
            return new ProvisioningResult(false, $"Installing {browser} failed: {failure.Message}");
        }
    }

    /// <summary>
    /// Waits for the process that holds the mutex, and looks for both ways out: the marker it writes, and
    /// the mutex it lets go of.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The marker alone is not enough. The holder may be past its download and only be removing old
    /// revisions, and then no marker will come for a browser that was deleted in the meantime. The marker is
    /// looked at first, so that no second download starts beside a complete browser.
    /// </para>
    /// <para>
    /// The holder writes into the same root, so its progress can be seen from here, and
    /// <see cref="ProvisioningTimers.StallCap"/> ends the wait for one that stands still.
    /// </para>
    /// </remarks>
    /// <param name="browser">The family.</param>
    /// <param name="manifest">The payload's manifest, for the helpers a complete install brings as well.</param>
    /// <param name="directory">The folder that a complete install marks.</param>
    /// <param name="mutex">The mutex, which this install does not hold.</param>
    /// <param name="phase">Where the progress goes.</param>
    /// <returns>A finished result, or none and the hold this install now has.</returns>
    private async Task<(ProvisioningResult? Finished, MutexHold? Held)> WaitForAnotherProcessAsync(
        string browser,
        BrowsersManifest manifest,
        string directory,
        MachineMutex mutex,
        AttemptPhase phase)
    {
        var deadline = AttemptClock.Start(_timers.Clock);
        var watched = new WatchedTime(deadline, _timers.LongestLook);
        var bytes = await WeighAsync(0).ConfigureAwait(false);
        var own = await WeighOwnAsync(browser, directory, 0).ConfigureAwait(false);
        var lastChange = watched.Read();

        phase.Observed(own, deadline.Elapsed, extracting: false);

        using var ticker = new PollTicker(_timers.Clock, _timers.Poll);

        while (true)
        {
            if (IsWhole(browser, manifest))
            {
                return (
                    new ProvisioningResult(true, $"{browser} was provisioned by another BrowserAI process into '{directory}'."),
                    null);
            }

            // The holder let go and left no complete browser, so this install goes on. No wait: a holder that is
            // still at work keeps the mutex, and the loop keeps looking.
            var held = await mutex.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

            if (held.Held)
            {
                ProvisioningLog.TheOtherProcessLetGoWithoutInstalling(_logger, browser, directory);
                return (null, held);
            }

            var sample = await WeighAsync(bytes).ConfigureAwait(false);
            var now = watched.Read();

            if (sample != bytes)
            {
                bytes = sample;
                lastChange = now;
            }

            own = await WeighOwnAsync(browser, directory, own).ConfigureAwait(false);
            phase.Observed(own, deadline.Elapsed, Directory.Exists(directory));

            if (now - lastChange > _timers.StallCap)
            {
                // The holder lives and has written nothing for the whole cap. It belongs to another process and
                // cannot be stopped from here, so only the waiting ends.
                ProvisioningLog.HolderStalled(_logger, browser, (int)_timers.StallCap.TotalMinutes);

                return (
                    new ProvisioningResult(
                        false,
                        $"Another BrowserAI process still holds the provisioning lock for {browser} and has written nothing at all under '{BrowsersDirectory}' for {Minutes(_timers.StallCap)} minutes; the root has weighed {Bytes(bytes)} since {Seconds(lastChange)} s in, out of {Seconds(now)} s of waiting. Nothing was downloaded here, and nothing was stopped -- that install belongs to another process. Close it, or wait for it."),
                    null);
            }

            if (_stopping.IsCancellationRequested)
            {
                return (
                    new ProvisioningResult(false, $"BrowserAI is shutting down; the wait for another process to finish provisioning {browser} was abandoned."),
                    null);
            }

            await ticker.WaitForNextPollAsync(_stopping.Token).ConfigureAwait(false);
        }
    }

    private static ProvisioningResult AlreadyInstalled(BrowserRevision revision, string directory) =>
        new(true, $"{revision.Description} was already installed at '{directory}'.");

    /// <summary>Runs the installer once no other one works in this browsers root.</summary>
    /// <param name="browser">The family, whose own mutex the caller holds.</param>
    /// <param name="manifest">The payload's manifest.</param>
    /// <param name="directory">The browser's folder.</param>
    /// <param name="phase">Where the wait and the progress go.</param>
    /// <returns>How it ended.</returns>
    private async Task<ProvisioningResult> RunInstallerAsync(string browser, BrowsersManifest manifest, string directory, AttemptPhase phase)
    {
        using var turn = MachineMutex.Create(MutexNameFor(BrowsersDirectory, InstallerTurn));

        // Whether the last holder died is of no importance here: this mutex guards no folder, and the installer
        // of a BrowserAI that died has gone with its job.
        var held = await turn.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);
        var waited = !held.Held;

        if (waited)
        {
            ProvisioningLog.WaitsForItsTurn(_logger, browser, BrowsersDirectory);
            phase.EnterQueue();

            try
            {
                var (refused, taken) = await WaitForTheTurnAsync(browser, turn).ConfigureAwait(false);

                if (refused is not null)
                {
                    return refused;
                }

                held = taken!;
            }
            finally
            {
                phase.LeaveQueue();
            }
        }

        try
        {
            // The other install brought the helpers, and they may have been all that was missing here.
            return waited && IsWhole(browser, manifest)
                ? AlreadyInstalled(manifest.For(browser), directory)
                : await RunInstallerAloneAsync(browser, manifest, directory, phase).ConfigureAwait(false);
        }
        finally
        {
            await held.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Waits until no other installer works in this browsers root.</summary>
    /// <remarks>
    /// The other install has caps of its own that end it. This wait ends only when the root has stood still
    /// for longer than those allow, which means that nobody watches that install any more.
    /// </remarks>
    /// <param name="browser">The family that waits.</param>
    /// <param name="turn">The mutex, which this install does not hold.</param>
    /// <returns>Why the wait ended without a turn, or none and the hold this install now has.</returns>
    private async Task<(ProvisioningResult? Refused, MutexHold? Held)> WaitForTheTurnAsync(string browser, MachineMutex turn)
    {
        var patience = _timers.StallCap + _timers.LongestLook;
        var watched = new WatchedTime(AttemptClock.Start(_timers.Clock), _timers.LongestLook);
        var bytes = await WeighAsync(0).ConfigureAwait(false);
        var lastChange = watched.Read();

        using var ticker = new PollTicker(_timers.Clock, _timers.Poll);

        while (true)
        {
            var held = await turn.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

            if (held.Held)
            {
                return (null, held);
            }

            var sample = await WeighAsync(bytes).ConfigureAwait(false);
            var now = watched.Read();

            if (sample != bytes)
            {
                bytes = sample;
                lastChange = now;
            }

            if (now - lastChange > patience)
            {
                ProvisioningLog.TurnNeverCame(_logger, browser, BrowsersDirectory, (int)patience.TotalMinutes);

                return (
                    new ProvisioningResult(
                        false,
                        $"{browser} was not downloaded: it waited for the install of another browser to end, and that one has written nothing at all under '{BrowsersDirectory}' for {Minutes(patience)} minutes. It belongs to another BrowserAI process, so it was not stopped from here."),
                    null);
            }

            if (_stopping.IsCancellationRequested)
            {
                return (
                    new ProvisioningResult(false, $"BrowserAI is shutting down; {browser} still waited for the install of another browser, and nothing of it was downloaded."),
                    null);
            }

            await ticker.WaitForNextPollAsync(_stopping.Token).ConfigureAwait(false);
        }
    }

    private async Task<ProvisioningResult> RunInstallerAloneAsync(string browser, BrowsersManifest manifest, string directory, AttemptPhase phase)
    {
        var revision = manifest.For(browser);
        var deadline = AttemptClock.Start(_timers.Clock);

        _ = await FileSystemThread.CreateDirectoryAsync(BrowsersDirectory).ConfigureAwait(false);

        foreach (var folder in MissingHelpers(manifest)
            .Select(helper => Path.Combine(BrowsersDirectory, manifest.For(helper).DirectoryName))
            .Prepend(directory)
            .Where(static folder => !IsComplete(folder)))
        {
            if (await ASessionIsInAsync(folder).ConfigureAwait(false) is { } inTheWay)
            {
                return new ProvisioningResult(false, $"{revision.Description} was not downloaded: {inTheWay}");
            }
        }

        if (IsComplete(directory))
        {
            var helpers = string.Join(", ", MissingHelpers(manifest));

            ProvisioningLog.FetchingHelpers(_logger, browser, revision.Revision, helpers, BrowsersDirectory);
        }
        else
        {
            await RemoveLeftoversAsync(browser, directory).ConfigureAwait(false);
            ProvisioningLog.Downloading(_logger, browser, revision.Revision, BrowsersDirectory);
        }

        var isLeftover = !IsComplete(directory) && Directory.Exists(directory);

        using var run = await StartInstaller(browser, BrowsersDirectory).ConfigureAwait(false);

        var failure = await WatchAsync(run, browser, directory, isLeftover, deadline, phase).ConfigureAwait(false);

        if (failure is not null)
        {
            // Closes the job: ending the installer alone would leave the process that downloads running.
            run.Stop();

            // What is left is of no use, takes up to 400 MB, and would be counted by the next attempt.
            return new ProvisioningResult(
                false,
                await RemoveUnlessCompleteAsync(directory).ConfigureAwait(false)
                    ? $"{failure} Nothing usable was left on disk."
                    : $"{failure} {Kept(revision, directory, MissingHelpers(manifest))}");
        }

        // The process can be gone before the last of its output has been read, and its last lines are the ones
        // that name the error.
        await run.OutputEndedAsync().ConfigureAwait(false);

        var exitCode = run.ExitCode;

        // The markers as well as the exit code: an installer can exit with 0 without them, and a browser
        // without its marker fails to start with "spawn EFTYPE".
        if (exitCode is not 0 || !IsComplete(directory) || MissingHelpers(manifest).Count is not 0)
        {
            var said = Said(run.Output) + (run.Network.Explain(run.Output) is { } way ? $"\n{way}" : string.Empty);
            var exited = $"The installer for {revision.Description} exited with code {exitCode.ToString(CultureInfo.InvariantCulture)}";

            ProvisioningLog.InstallerRefused(_logger, browser, exitCode, said);

            return new ProvisioningResult(
                false,
                await RemoveUnlessCompleteAsync(directory).ConfigureAwait(false)
                    ? $"{exited} and left no '{BrowsersManifest.InstallationCompleteMarker}' in '{directory}'. {said}"
                    : $"{exited}. {Kept(revision, directory, MissingHelpers(manifest))} {said}");
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            var said = run.Output.Trim();
            ProvisioningLog.InstallerSaid(_logger, browser, said);
        }

        ProvisioningLog.Installed(_logger, browser, revision.Revision, (int)deadline.Elapsed.TotalSeconds, directory);

        return new ProvisioningResult(true, $"{revision.Description} was downloaded into '{directory}' in {deadline.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s.");
    }

    /// <summary>Why nothing may be installed into a browser's folder that has a session in it, or <see langword="null"/> when it has none.</summary>
    /// <remarks>
    /// An install empties the folder. Older versions of BrowserAI let a session be made there, and nothing but
    /// the person may delete that one.
    /// </remarks>
    /// <param name="directory">The browser's folder.</param>
    public static async Task<string?> ASessionIsInAsync(string directory) =>
        await FileSystemThread.RunAsync(() => SessionLayout.HoldsASessionHere(directory)).ConfigureAwait(false)
            ? $"there is a BrowserAI session in '{directory}', or that folder could not be looked through, and an install empties it. The session's folder has to be moved to another place first, such as the project it belongs to."
            : null;

    /// <summary>Removes the folder an earlier install that broke off left for a browser, before the next one downloads.</summary>
    /// <remarks>
    /// The folder's appearance is what tells that unpacking has begun, so one that is there already would
    /// run out the time for unpacking during the download. Upstream removes it too, but only when it has
    /// downloaded. What will not go stays and is logged, and <see cref="WatchAsync"/> is told of it.
    /// </remarks>
    private async Task RemoveLeftoversAsync(string browser, string directory)
    {
        var failures = new List<string>();

        await TreeDelete.RemoveAsync(directory, failures).ConfigureAwait(false);

        if (failures.Count is not 0)
        {
            var kept = string.Join(Environment.NewLine, failures);
            ProvisioningLog.LeftoversStay(_logger, browser, directory, kept);
        }
    }

    /// <summary>Removes what an install that did not finish left in a browser's folder, but leaves a complete browser as it is.</summary>
    /// <remarks>
    /// Upstream marks the browser as soon as it is unpacked and fetches the helpers after it, so an install
    /// that failed on a helper has left a complete browser, which sessions may already be using.
    /// </remarks>
    /// <param name="directory">The browser's folder.</param>
    /// <returns>Whether it was removed; <see langword="false"/> means that it is complete and still there.</returns>
    private static async Task<bool> RemoveUnlessCompleteAsync(string directory)
    {
        if (IsComplete(directory))
        {
            return false;
        }

        await TreeDelete.RemoveAsync(directory, []).ConfigureAwait(false);
        return true;
    }

    /// <summary>What a failed install says when the browser itself is complete.</summary>
    private static string Kept(BrowserRevision revision, string directory, List<string> missing) =>
        $"{revision.Description} itself is complete in '{directory}' and stays."
        + (missing.Count is 0 ? string.Empty : $" Still missing beside it: {string.Join(", ", missing)}.");

    /// <summary>Watches one run of the installer against the two caps.</summary>
    /// <remarks>What the progress counts is part of what the caps weigh, so a caller is never told of progress in an install that is stopped for having none.</remarks>
    /// <param name="run">The installer.</param>
    /// <param name="browser">The family.</param>
    /// <param name="directory">The browser's folder, whose appearance starts the second cap.</param>
    /// <param name="isLeftover">Whether that folder was there before the installer started and is an earlier install's. The next one counts.</param>
    /// <param name="deadline">The clock of this attempt.</param>
    /// <param name="phase">Where the progress goes.</param>
    /// <returns>Why the installer has to be stopped, or <see langword="null"/> when it exited by itself.</returns>
    private async Task<string?> WatchAsync(IInstallerRun run, string browser, string directory, bool isLeftover, AttemptClock deadline, AttemptPhase phase)
    {
        // Both caps read this and not the clock, so that the hours a computer slept do not count.
        var watched = new WatchedTime(deadline, _timers.LongestLook);
        var extraction = default(TimeSpan?);
        var bytes = await WeighAsync(0).ConfigureAwait(false);
        var own = await WeighOwnAsync(browser, directory, 0).ConfigureAwait(false);
        var lastChange = watched.Read();

        // What was counted while this attempt waited for another one is not this download's.
        phase.CountFromHere();
        phase.Observed(own, deadline.Elapsed, extracting: false);

        using var ticker = new PollTicker(_timers.Clock, _timers.Poll);

        while (!run.HasExited)
        {
            if (_stopping.IsCancellationRequested)
            {
                return $"BrowserAI is shutting down; the download of {browser} was stopped.";
            }

            // Upstream makes this folder only when it starts to unpack, and removes an older one just before.
            isLeftover = isLeftover && Directory.Exists(directory);

            if (extraction is null && !isLeftover && Directory.Exists(directory))
            {
                extraction = watched.Read();
                ProvisioningLog.Extracting(_logger, browser, (int)deadline.Elapsed.TotalSeconds);
            }

            var sample = await WeighAsync(bytes).ConfigureAwait(false);
            var now = watched.Read();

            if (sample != bytes)
            {
                // Any change counts, a smaller number too: upstream removes the archive once it is unpacked.
                bytes = sample;
                lastChange = now;
            }

            own = await WeighOwnAsync(browser, directory, own).ConfigureAwait(false);
            phase.Observed(own, deadline.Elapsed, extraction is not null);

            if (now - lastChange > _timers.StallCap)
            {
                ProvisioningLog.CapReached(_logger, browser, "stall", (int)_timers.StallCap.TotalMinutes);

                return $"Provisioning {browser} wrote nothing at all under '{BrowsersDirectory}' for {Minutes(_timers.StallCap)} minutes and was stopped; the root has weighed {Bytes(bytes)} since {Seconds(lastChange)} s in, out of {Seconds(now)} s elapsed.";
            }

            if (extraction is { } began && now - began > _timers.ExtractionCap)
            {
                ProvisioningLog.CapReached(_logger, browser, "extraction", (int)_timers.ExtractionCap.TotalMinutes);

                return $"Extracting {browser} passed the {Minutes(_timers.ExtractionCap)}-minute cap and was stopped.";
            }

            await ticker.WaitForNextPollAsync(_stopping.Token).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>A byte count in decimal megabytes, the unit the download sizes are quoted in.</summary>
    internal static string Megabytes(long bytes) =>
        $"{(bytes / 1_000_000d).ToString("F1", CultureInfo.InvariantCulture)} MB";

    private static string Bytes(long bytes) =>
        $"{Megabytes(bytes)} ({bytes.ToString("N0", CultureInfo.InvariantCulture)} B)";

    private static string Seconds(TimeSpan span) =>
        span.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);

    private static string Minutes(TimeSpan span) =>
        span.TotalMinutes.ToString(span.TotalMinutes < 1 ? "F2" : "F0", CultureInfo.InvariantCulture);

    /// <summary>How much of what a failed installer wrote is quoted, counted back from its end.</summary>
    internal const int InstallerTailCharacters = 800;

    /// <summary>What a failed installer said, as a failure quotes it: its error line whole, and the end of everything it wrote.</summary>
    /// <remarks>
    /// Node prints the error line first and a long stack under it, so the end alone can miss the line that
    /// names the error. The error line is quoted only when the end does not already hold it.
    /// </remarks>
    internal static string Said(string output)
    {
        var text = output.Trim();

        if (text.Length is 0)
        {
            return "The installer wrote nothing.";
        }

        var tail = text.Length > InstallerTailCharacters ? text[^InstallerTailCharacters..] : text;
        var error = text.Split('\n')
            .Select(line => line.Trim())
            .LastOrDefault(line => ErrorLine().IsMatch(line));

        // A line break and not a space: Node's error line ends without a full stop, so with a space it would
        // run on into the next sentence.
        return error is null || tail.Contains(error, StringComparison.Ordinal)
            ? "The installer said: " + tail
            : $"The installer's error line: {error}\nThe end of what it said: {tail}";
    }

    /// <summary>A line that names an error the way Node and commander print one.</summary>
    [GeneratedRegex(@"^(?:[A-Za-z_$][A-Za-z0-9_$]*)?(?:Error|error)(?: \[[^\]]+\])?: \S", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();

    /// <summary>How long an attempt has been running, by the clock a test can replace.</summary>
    /// <param name="Clock">The clock.</param>
    /// <param name="Started">Its timestamp when the attempt began.</param>
    private readonly record struct AttemptClock(TimeProvider Clock, long Started)
    {
        /// <summary>Starts one.</summary>
        public static AttemptClock Start(TimeProvider clock) => new(clock, clock.GetTimestamp());

        /// <summary>How long it has been running.</summary>
        public TimeSpan Elapsed => Clock.GetElapsedTime(Started);
    }

    /// <summary>The time an install has had while somebody was looking: the attempt's clock, with no more than the longest look counted between two reads.</summary>
    /// <remarks>
    /// See <see cref="ProvisioningTimers.LongestLook"/>. A gap looks the same whether the computer
    /// slept, hibernated or had its virtual machine paused.
    /// </remarks>
    /// <param name="clock">The attempt's clock.</param>
    /// <param name="longestLook">The most that is counted between two reads.</param>
    private sealed class WatchedTime(AttemptClock clock, TimeSpan longestLook)
    {
        private TimeSpan _read = clock.Elapsed;
        private TimeSpan _counted = clock.Elapsed;

        /// <summary>Takes one look at the clock and answers the time counted so far.</summary>
        public TimeSpan Read()
        {
            var now = clock.Elapsed;
            var since = now - _read;

            _read = now;
            _counted += since < longestLook ? since : longestLook;

            return _counted;
        }
    }

    /// <summary>The wait between two looks at the browsers root, released by the clock the caps read, so that a test drives both.</summary>
    /// <remarks>
    /// <para>
    /// A tick may come while the loop is not waiting yet. The semaphore keeps it, so the next wait returns at
    /// once instead of missing it.
    /// </para>
    /// <para>
    /// A tick that comes after <see cref="Dispose"/> does nothing. A system timer's <c>Dispose</c> does not
    /// wait for a tick that the thread pool already has, and an <see cref="ObjectDisposedException"/> there
    /// would end the process.
    /// </para>
    /// </remarks>
    internal sealed class PollTicker : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly SemaphoreSlim _tick = new(0, 1);
        private readonly ITimer _timer;
        private bool _disposed;

        /// <summary>Starts the ticker.</summary>
        public PollTicker(TimeProvider clock, TimeSpan period)
        {
            ArgumentNullException.ThrowIfNull(clock);

            _timer = clock.CreateTimer(static state => ((PollTicker)state!).Tick(), this, period, period);
        }

        /// <summary>Waits for the next look, or for shutdown, which does not fault the wait.</summary>
        public async Task WaitForNextPollAsync(CancellationToken stopping)
        {
            try
            {
                await _tick.WaitAsync(stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // Shutdown, which the loop looks at next.
            }
        }

        /// <inheritdoc />
        /// <remarks>The flag is set first, under the lock that a tick takes, so a later tick finds it.</remarks>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            _timer.Dispose();
            _tick.Dispose();
        }

        /// <summary>One tick of the timer: it releases the next look, unless this ticker is disposed.</summary>
        private void Tick()
        {
            lock (_gate)
            {
                if (!_disposed && _tick.CurrentCount is 0)
                {
                    _ = _tick.Release();
                }
            }
        }
    }

    /// <summary>One install in this process.</summary>
    /// <param name="Task">The install, running in the background.</param>
    /// <param name="Started">When it was started.</param>
    /// <param name="Phase">What it is doing now, for the sentence a caller reads.</param>
    private sealed record Attempt(Task<ProvisioningResult> Task, DateTimeOffset Started, AttemptPhase Phase);

    /// <summary>What an attempt is doing, written by the install and read by whoever answers a caller.</summary>
    /// <remarks>
    /// It tells an install of this process apart from a wait for another process, of which this one cannot
    /// know what it is doing, and from a wait for the install of another browser.
    /// </remarks>
    private sealed class AttemptPhase
    {
        private int _waitingForAnotherProcess;
        private int _waitingForItsTurn;

        private long _written;
        private long _elapsedTicks;
        private int _extracting;
        private long _baseline = -1;

        /// <summary>Whether this attempt waits for another process and does not install.</summary>
        public bool IsWaitingForAnotherProcess => Volatile.Read(ref _waitingForAnotherProcess) is not 0;

        /// <summary>Whether this attempt waits for the install of another browser and has not started its own.</summary>
        public bool IsWaitingForItsTurn => Volatile.Read(ref _waitingForItsTurn) is not 0;

        /// <summary>The last look, or <see langword="null"/> before the first one.</summary>
        /// <remarks>Three reads without a lock. They may come from two looks, a second apart, which is of no harm in a progress sentence.</remarks>
        public ProvisioningProgress? Reading(long downloadBytes)
        {
            var elapsed = Volatile.Read(ref _elapsedTicks);

            return elapsed is 0
                ? null
                : new ProvisioningProgress(
                    Volatile.Read(ref _written),
                    downloadBytes,
                    TimeSpan.FromTicks(elapsed),
                    Volatile.Read(ref _extracting) is not 0);
        }

        /// <summary>Makes the next look the one that the progress counts from.</summary>
        public void CountFromHere() => Volatile.Write(ref _baseline, -1);

        /// <summary>Records one look at the family's own folders.</summary>
        public void Observed(long bytes, TimeSpan elapsed, bool extracting)
        {
            if (Volatile.Read(ref _baseline) < 0)
            {
                // The first look is what this attempt counts from, because an install that broke off may have left
                // something in the browser's folder.
                Volatile.Write(ref _baseline, bytes);
            }

            Volatile.Write(ref _written, Math.Max(0, bytes - Volatile.Read(ref _baseline)));
            Volatile.Write(ref _extracting, extracting ? 1 : 0);

            // Last, because it is what makes a reading valid, and never zero, so that the first look counts.
            Volatile.Write(ref _elapsedTicks, Math.Max(1, elapsed.Ticks));
        }

        /// <summary>Records that another process holds the machine-wide mutex.</summary>
        public void EnterWait() => Volatile.Write(ref _waitingForAnotherProcess, 1);

        /// <summary>Records that this attempt no longer waits for another process.</summary>
        public void LeaveWait() => Volatile.Write(ref _waitingForAnotherProcess, 0);

        /// <summary>Records that another browser is being installed first.</summary>
        public void EnterQueue() => Volatile.Write(ref _waitingForItsTurn, 1);

        /// <summary>Records that this attempt no longer waits for another browser's install.</summary>
        public void LeaveQueue() => Volatile.Write(ref _waitingForItsTurn, 0);

        /// <summary>How the attempt ended, or <see langword="null"/> before it has.</summary>
        public ProvisioningResult? Outcome => Volatile.Read(ref _outcome);

        /// <summary>When the attempt ended, as a timestamp of its clock. Valid once it has.</summary>
        public long Ended => Volatile.Read(ref _ended);

        /// <summary>Whether a caller has been told that the attempt failed.</summary>
        public bool WasTold => Volatile.Read(ref _told) is not 0;

        /// <summary>Records that a caller has been told that the attempt failed.</summary>
        public void Tell() => Volatile.Write(ref _told, 1);

        /// <summary>Records how and when the attempt ended. Its last step.</summary>
        public void Finish(ProvisioningResult outcome, long timestamp)
        {
            Volatile.Write(ref _ended, timestamp);
            Volatile.Write(ref _outcome, outcome);
        }

        private ProvisioningResult? _outcome;
        private long _ended;
        private int _told;
    }

    /// <summary>How one attempt ended.</summary>
    private sealed record ProvisioningResult(bool Succeeded, string Detail);
}

/// <summary>One running installer, with no more than the watching loop needs, so that a test's double is enough.</summary>
internal interface IInstallerRun : IDisposable
{
    /// <summary>Whether the installer has finished, however it finished.</summary>
    bool HasExited { get; }

    /// <summary>Its exit code, valid once <see cref="HasExited"/> is true.</summary>
    int ExitCode { get; }

    /// <summary>Everything it has written so far, for a failure message to quote.</summary>
    string Output { get; }

    /// <summary>How it was told to reach the internet.</summary>
    InstallerNetwork Network { get; }

    /// <summary>
    /// Completes once all it wrote is in <see cref="Output"/>. Asked after it has exited, and it never
    /// waits long: a process the installer started can keep the pipes open.
    /// </summary>
    Task OutputEndedAsync();

    /// <summary>Stops it and everything it started.</summary>
    void Stop();
}

/// <summary>The real installer: upstream's own <c>install-browser</c>, run out of the payload, inside a job.</summary>
/// <remarks>
/// The job is needed because upstream downloads in a process of its own, which would go on when only the
/// installer is ended. Both output streams are read from the start, because an installer whose pipe is
/// full stands still, which looks like a dead network.
/// </remarks>
internal sealed class NodeInstallerRun : IInstallerRun
{
    private readonly JobObject _job;
    private readonly LaunchedProcess _process;
    private readonly StringBuilder _output = new();
    private readonly Task _read;
    private int _disposed;

    private NodeInstallerRun(JobObject job, LaunchedProcess process, InstallerNetwork network)
    {
        _job = job;
        _process = process;
        Network = network;

        _read = Task.WhenAll(PumpAsync(_process.StandardOutput), PumpAsync(_process.StandardError));
    }

    /// <summary>Empties the download folder and starts the installer.</summary>
    /// <param name="payload">Where <c>node.exe</c> and <c>cli.js</c> lie.</param>
    /// <param name="browser">The family to install.</param>
    /// <param name="browsersDirectory">The absolute browsers root.</param>
    /// <param name="logger">Told when Windows refuses the low priority, and which way out the installer has.</param>
    /// <param name="windowsProxyFor">Windows' proxy for an address, by default what Windows is set to.</param>
    /// <returns>The running installer.</returns>
    public static async Task<IInstallerRun> StartAsync(
        PayloadLayout payload,
        string browser,
        string browsersDirectory,
        ILogger logger,
        Func<Uri, Uri?>? windowsProxyFor = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(browsersDirectory);

        var downloads = await FileSystemThread.RunAsync(() =>
        {
            payload.Verify();
            return DownloadDirectory(browsersDirectory, browser);
        }).ConfigureAwait(false);

        var network = await InstallerNetwork.ReadAsync(ChildEnvironment.Build(), logger, windowsProxyFor).ConfigureAwait(false);
        var job = JobObject.CreateKillOnCloseAtLowPriority(logger);

        try
        {
            var process = await JobLauncher.Start(
                job,
                payload.NodeExecutable,
                [
                    payload.PlaywrightMcpCli,
                    "install-browser",
                    browser,

                    // The headless shell is never installed, which is why every config names the Chromium channel.
                    "--no-shell",

                    // Nobody reads a progress bar here.
                    "--no-progress",
                ],
                browsersDirectory,

                // The environment every child gets, and the absolute browsers root. No PLAYWRIGHT_DOWNLOAD_HOST, so
                // that upstream's own list of mirrors holds, and no PLAYWRIGHT_DOWNLOAD_CONNECTION_TIMEOUT, so that its
                // timeout per socket holds.
                ChildEnvironment.Build(
                [
                    new KeyValuePair<string, string>(ChildLaunch.BrowsersPathVariable, browsersDirectory),

                    // Node downloads into the temporary folder, which has to lie inside the browsers root for the
                    // progress to be seen; see DownloadDirectoryName. Both names, because Node reads TEMP first and TMP
                    // after it.
                    new KeyValuePair<string, string>("TEMP", downloads),
                    new KeyValuePair<string, string>("TMP", downloads),
                    .. network.Variables,
                ])).ConfigureAwait(false);

            return new NodeInstallerRun(job, process, network);
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    /// <summary>Empties and makes the folder this install downloads into.</summary>
    /// <remarks>
    /// Emptied, because an installer that was stopped leaves its archive there, which would stay on the disk
    /// for nothing. One folder per family, so that the progress of one counts nothing of the other. What
    /// cannot be deleted is ignored.
    /// </remarks>
    private static string DownloadDirectory(string browsersDirectory, string browser)
    {
        var downloads = BrowserProvisioner.DownloadDirectoryOf(browsersDirectory, browser);

        TreeDelete.RemoveHere(downloads, []);
        _ = FileSystemThread.Here.CreateDirectory(downloads);

        return downloads;
    }

    /// <inheritdoc />
    public bool HasExited
    {
        get
        {
            if (!_process.HasExited)
            {
                return false;
            }

            // Kept as soon as it exists, because it cannot be read any more after disposal.
            ExitCode = _process.TryReadExitCode() ?? ExitCode;
            return true;
        }
    }

    /// <inheritdoc />
    public int ExitCode { get; private set; } = -1;

    /// <inheritdoc />
    public string Output
    {
        get
        {
            lock (_output)
            {
                return _output.ToString();
            }
        }
    }

    /// <inheritdoc />
    public InstallerNetwork Network { get; }

    /// <inheritdoc />
    public async Task OutputEndedAsync()
    {
        try
        {
            await _read.WaitAsync(SessionTimes.ChildStandardErrorDrain).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is TimeoutException or IOException)
        {
            // What was read so far is what there is to say.
        }
    }

    /// <inheritdoc />
    public void Stop() => _job.Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        _process.Dispose();

        // Last, because closing the job ends whatever still runs, and the streams should be closed before that.
        _job.Dispose();
    }

    private Task PumpAsync(Stream stream) =>
        Task.Run(async () =>
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);

            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length is 0)
                {
                    continue;
                }

                lock (_output)
                {
                    _ = _output.AppendLine(line);
                }
            }
        });
}

/// <summary>What <c>browserai_reinstall_browser</c> did.</summary>
/// <param name="Browser">The family.</param>
/// <param name="Directory">The folder that was removed and made again.</param>
/// <param name="Deleted">
/// Whether the delete happened at all. An intact browser and one that is gone because its download failed
/// would otherwise look the same.
/// </param>
/// <param name="RemovedBytes">What was there before, or -1 when it could not be measured.</param>
/// <param name="Failures">What would not delete, one line each. Empty on the ordinary path.</param>
/// <param name="Status">Where the family stands now.</param>
internal sealed record ReinstallOutcome(
    string Browser,
    string Directory,
    bool Deleted,
    long RemovedBytes,
    IReadOnlyList<string> Failures,
    ProvisioningStatus Status)
{
    /// <summary>Every folder this call removed and made again: one for a family, two for <see cref="ProvisionedBrowsers.Shared"/>.</summary>
    public IReadOnlyList<string> Directories { get; init; } = [Directory];

    /// <summary>
    /// Whether nothing was deleted because the file that marks the install complete would not go, which is
    /// always the first to go. <see cref="Failures"/> names it.
    /// </summary>
    public bool Untouched { get; init; }

    /// <summary>Those folders as a sentence names them, between the caller's own quotes.</summary>
    public string Named => string.Join("' and '", Directories);
}

/// <summary>The log lines of provisioning.</summary>
/// <remarks>Event ids start at 60, after those of <see cref="Sessions.SessionToolLog"/>.</remarks>
internal static partial class ProvisioningLog
{
    /// <summary>A download has started.</summary>
    [LoggerMessage(
        EventId = 60,
        Level = LogLevel.Information,
        Message = "Provisioning {Browser} revision {Revision} into {Root}. init does not wait for this; browser calls wait until it lands.")]
    public static partial void Downloading(ILogger logger, string browser, string revision, string root);

    /// <summary>The browser's folder appeared, so unpacking has begun.</summary>
    [LoggerMessage(
        EventId = 61,
        Level = LogLevel.Information,
        Message = "Extracting {Browser}; the download took {AfterSeconds} s.")]
    public static partial void Extracting(ILogger logger, string browser, int afterSeconds);

    /// <summary>An install finished, with its markers.</summary>
    [LoggerMessage(
        EventId = 62,
        Level = LogLevel.Information,
        Message = "Provisioned {Browser} revision {Revision} in {Seconds} s into {Directory}.")]
    public static partial void Installed(ILogger logger, string browser, string revision, int seconds, string directory);

    /// <summary>Everything the installer wrote. Its lines are the only record of which mirror each part came from.</summary>
    [LoggerMessage(EventId = 63, Level = LogLevel.Debug, Message = "install-browser {Browser} wrote: {Output}")]
    public static partial void InstallerSaid(ILogger logger, string browser, string output);

    /// <summary>The installer exited badly, or left a marker out.</summary>
    [LoggerMessage(
        EventId = 64,
        Level = LogLevel.Error,
        Message = "The installer for {Browser} exited with code {ExitCode} without completing. {Tail}")]
    public static partial void InstallerRefused(ILogger logger, string browser, int exitCode, string tail);

    /// <summary>One of the caps was reached and the installer was stopped.</summary>
    [LoggerMessage(
        EventId = 65,
        Level = LogLevel.Error,
        Message = "The {Cap} cap of {Minutes} minutes fired while provisioning {Browser}; its job was closed, and the browser's folder is removed unless it was complete.")]
    public static partial void CapReached(ILogger logger, string browser, string cap, int minutes);

    /// <summary>Another process holds the machine-wide mutex.</summary>
    [LoggerMessage(
        EventId = 66,
        Level = LogLevel.Information,
        Message = "Another BrowserAI process is already provisioning {Browser}; watching for its marker, not downloading a second copy.")]
    public static partial void AnotherProcessIsInstalling(ILogger logger, string browser);

    /// <summary>The process that holds the mutex is alive and has written nothing for the whole stall cap.</summary>
    [LoggerMessage(
        EventId = 67,
        Level = LogLevel.Critical,
        Message = "The process provisioning {Browser} still holds the mutex and has written nothing under the browsers root for {Minutes} minutes. This process stopped waiting; it cannot stop that install, which belongs to another process.")]
    public static partial void HolderStalled(ILogger logger, string browser, int minutes);

    /// <summary>The previous holder of the mutex died in the middle of its install.</summary>
    [LoggerMessage(
        EventId = 68,
        Level = LogLevel.Warning,
        Message = "The process that was provisioning {Browser} died holding the mutex; removing whatever it left in {Directory} before starting again.")]
    public static partial void AbandonedInstallFound(ILogger logger, string browser, string directory);

    /// <summary>A reinstall deletes a folder.</summary>
    [LoggerMessage(
        EventId = 69,
        Level = LogLevel.Warning,
        Message = "browserai_reinstall_browser is deleting {Directory} and re-provisioning {Browser}. Nothing on this machine has a browser open from it.")]
    public static partial void Reinstalling(ILogger logger, string browser, string directory);

    /// <summary>An install threw. The caller gets the state, and this line has the cause.</summary>
    [LoggerMessage(
        EventId = 70,
        Level = LogLevel.Error,
        Message = "Provisioning {Browser} failed. The state is reported to the caller; this is the cause.")]
    public static partial void Failed(ILogger logger, string browser, Exception exception);

    /// <summary>The holder of the mutex let go without leaving a complete browser, so this process installs it.</summary>
    [LoggerMessage(
        EventId = 71,
        Level = LogLevel.Information,
        Message = "The process that held the {Browser} provisioning mutex let go without completing {Directory}, so this process is installing it, not waiting for a marker that is not coming.")]
    public static partial void TheOtherProcessLetGoWithoutInstalling(ILogger logger, string browser, string directory);

    /// <summary>A reinstall deleted nothing, because an install is running. At debug level, because the tool asks again every second.</summary>
    [LoggerMessage(
        EventId = 72,
        Level = LogLevel.Debug,
        Message = "browserai_reinstall_browser did not delete {Directory} yet: somebody holds the {Browser} provisioning mutex, so an installer is extracting into that tree right now. Deleting it here would leave a directory that is neither install, which upstream would then mark complete.")]
    public static partial void ReinstallDeferred(ILogger logger, string browser, string directory);

    /// <summary>The browser is complete and a helper beside it is not, so the installer runs for the helper. It skips what carries its marker.</summary>
    [LoggerMessage(
        EventId = 73,
        Level = LogLevel.Information,
        Message = "{Browser} revision {Revision} is complete in {Root}, and {Helpers} beside it is missing; running the installer for what is missing.")]
    public static partial void FetchingHelpers(ILogger logger, string browser, string revision, string helpers, string root);

    /// <summary>Another installer works in this browsers root, so this one has not started yet.</summary>
    [LoggerMessage(
        EventId = 74,
        Level = LogLevel.Information,
        Message = "{Browser} waits for the install of another browser into {Root} to end, because one is installed at a time.")]
    public static partial void WaitsForItsTurn(ILogger logger, string browser, string root);

    /// <summary>The other installer stood still for longer than its own caps allow, and this attempt stopped waiting for it.</summary>
    [LoggerMessage(
        EventId = 75,
        Level = LogLevel.Error,
        Message = "{Browser} was not installed: the install of another browser into {Root} had to end first, and nothing has been written there for {Minutes} minutes.")]
    public static partial void TurnNeverCame(ILogger logger, string browser, string root, int minutes);

    /// <summary>Windows' proxy goes to the installer, which does not look for it itself.</summary>
    [LoggerMessage(
        EventId = 76,
        Level = LogLevel.Information,
        Message = "The browser installer goes out through {Proxy}, the proxy Windows is set to.")]
    public static partial void ThroughWindowsProxy(ILogger logger, string proxy);

    /// <summary>Windows' proxy is of a kind the installer cannot use, so the installer goes out without one.</summary>
    [LoggerMessage(
        EventId = 77,
        Level = LogLevel.Warning,
        Message = "Windows is set to the proxy {Proxy}, which the browser installer cannot use; it goes out without a proxy.")]
    public static partial void WindowsProxyIsOfNoUse(ILogger logger, string proxy);

    /// <summary>Windows did not say which proxy it is set to, so the installer goes out without one.</summary>
    [LoggerMessage(
        EventId = 78,
        Level = LogLevel.Warning,
        Message = "Windows did not say which proxy it is set to; the browser installer goes out without one.")]
    public static partial void WindowsProxyIsUnknown(ILogger logger, Exception failure);

    /// <summary>What an install that broke off left would not all go, so the installer starts beside it and removes it itself.</summary>
    [LoggerMessage(
        EventId = 79,
        Level = LogLevel.Warning,
        Message = "What an earlier install of {Browser} left in {Directory} could not all be removed before the download:\n{Kept}")]
    public static partial void LeftoversStay(ILogger logger, string browser, string directory, string kept);
}
