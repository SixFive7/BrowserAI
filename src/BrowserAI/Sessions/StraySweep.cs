// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Sessions;

/// <summary>One pass over the machine for browsers that BrowserAI started and no session accounts for. It ends those it is sure about.</summary>
/// <remarks>
/// <para>
/// A background makes one pass when it starts, and <c>BrowserAI.exe --sweep</c> makes one. Passes of two
/// installs can meet, so a machine-wide mutex lets one run, and the others skip: they would look at the same
/// machine.
/// </para>
/// <para>
/// Two checks must agree before anything is ended. The process runs a browser BrowserAI installed, by its full
/// image path, and the session directory it belongs to has a <c>browserai.lock</c> this sweep can take. The
/// second is the safety boundary: Chrome's message windows, which name the directory, are undocumented,
/// belong to other programs too, and can be forged by any process. When the directory cannot be found, the
/// sweep reports the process and leaves it alone.
/// </para>
/// <para>
/// Nothing waits for the sweep, and a failure in it is a log line. It must not write to <c>stdout</c>.
/// </para>
/// </remarks>
internal sealed class StraySweep
{
    private readonly IReadOnlyList<string> _images;
    private readonly IReadOnlyCollection<string> _profileLockImages;
    private readonly SessionIndex? _index;
    private readonly string? _liveInstallRoot;
    private readonly ILogger _logger;
    private readonly ServerRegistryResidue? _residue;

    /// <summary>Creates a sweep over one set of browser executables.</summary>
    /// <param name="browserImages">The absolute executable paths that count as ours, from <see cref="Runtime.ProvisionedBrowsers.ExecutablesAsync"/>.</param>
    /// <param name="index">The session index to clean, or <see langword="null"/> to skip that part.</param>
    /// <param name="logger">Where the pass is recorded.</param>
    /// <param name="profileLockImages">Those of <paramref name="browserImages"/> that are Firefox, whose profile is found through <c>parent.lock</c>. When empty, a Firefox is only reported.</param>
    /// <param name="liveInstallRoot">
    /// The install root whose stale live markers this pass removes, or <see langword="null"/> to skip that part.
    /// It is not the data root that the browsers and the index come from.
    /// </param>
    /// <param name="residue">Removes what older BrowserAI versions left in Playwright's server registry, or <see langword="null"/> to skip that part.</param>
    public StraySweep(
        IReadOnlyList<string> browserImages,
        SessionIndex? index,
        ILogger logger,
        IReadOnlyCollection<string>? profileLockImages = null,
        string? liveInstallRoot = null,
        ServerRegistryResidue? residue = null)
    {
        ArgumentNullException.ThrowIfNull(browserImages);
        ArgumentNullException.ThrowIfNull(logger);

        _images = browserImages;
        _profileLockImages = profileLockImages ?? [];
        _index = index;
        _liveInstallRoot = liveInstallRoot;
        _logger = logger;
        _residue = residue;
    }

    /// <summary>Runs one pass on the thread pool and returns immediately. Nothing awaits it, and no exception leaves it, because one would end the server.</summary>
    /// <param name="create">Produces the sweep. It runs inside the catch as well, because it can fail on a broken install.</param>
    /// <param name="logger">Where a failure is reported.</param>
    /// <param name="afterwards">
    /// What runs once the pass is over, whatever it found or threw. Removing old browser revisions belongs here,
    /// because a browser the pass ended no longer holds its files.
    /// </param>
    public static void StartInBackground(Func<Task<StraySweep>> create, ILogger logger, Func<Task>? afterwards = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(logger);

        _ = Task.Run(async () =>
        {
            try
            {
                // RunAsync logs the result itself.
                _ = await (await create().ConfigureAwait(false)).RunAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Nothing the sweep does may end the process.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                Report(logger, failure);
            }

            if (afterwards is null)
            {
                return;
            }

            try
            {
                await afterwards().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Nothing that runs after the pass may end the process either.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                Report(logger, failure);
            }
        });
    }

    private static void Report(ILogger logger, Exception failure)
    {
        try
        {
            SweepLog.Failed(logger, failure);
        }
#pragma warning disable CA1031 // A logger that throws must not defeat the catch that reports through it.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Runs one pass, or skips it when another process has the gate. The product calls only this overload.</summary>
    public Task<StraySweepResult> RunAsync() => RunAsync(LockScopes.NeverWaits);

    /// <summary>Runs one pass, waiting up to <paramref name="gatePatience"/> for the gate.</summary>
    /// <remarks>
    /// For tests only, which need their own pass to have run; a test scans the source for it. In the product a
    /// waiting pass would queue for work that the holder of the gate is already doing.
    /// </remarks>
    /// <param name="gatePatience">How long to wait for the gate.</param>
    /// <param name="gate">The gate. Only a test names another one, because any BrowserAI on the machine can take the real one.</param>
    /// <returns>What the pass found and what it did.</returns>
    public async Task<StraySweepResult> RunAsync(TimeSpan gatePatience, string gate = LockScopes.Sweep)
    {
        var clock = Stopwatch.StartNew();

        MachineMutex? mutex = null;

        try
        {
            try
            {
                mutex = MachineMutex.Create(gate);
            }
            catch (Exception failure) when (failure
                is UnauthorizedAccessException
                or WaitHandleCannotBeOpenedException
                or IOException
                or NotSupportedException)
            {
                // A stray nobody finds is better than a BrowserAI that does not start.
                SweepLog.NoSweepLock(_logger, gate, failure);
                return new StraySweepResult { Outcome = StraySweepOutcome.NoLock, Elapsed = clock.Elapsed };
            }

            var held = await mutex.HoldAsync(gatePatience).ConfigureAwait(false);
            var acquisition = held.Acquisition;

            if (acquisition is MutexAcquisition.NotAcquired)
            {
                // Skipped and not queued: the pass that has the gate is looking at the same machine.
                SweepLog.AlreadyRunning(_logger, gate);
                return new StraySweepResult { Outcome = StraySweepOutcome.Skipped, Elapsed = clock.Elapsed };
            }

            if (acquisition is MutexAcquisition.AcquiredAbandoned)
            {
                // An abandoned mutex is acquired. Treating it as a failure would switch the sweep off for good after the
                // first crash inside a pass.
                SweepLog.SweepLockWasAbandoned(_logger, gate);
            }

            try
            {
                var result = await PassAsync(clock).ConfigureAwait(false) with { GateWasAbandoned = acquisition is MutexAcquisition.AcquiredAbandoned };
                SweepLog.Finished(_logger, result.Summary);

                // Nothing else removes these files. Inside the gate, so that one background at a time reads the directory.
                if (_residue is not null)
                {
                    _ = await _residue.RemoveAsync().ConfigureAwait(false);
                }

                return result;
            }
            finally
            {
                await held.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            mutex?.Dispose();
        }
    }

    /// <summary>Whether a window title may be handed to the file system at all: only a path that begins with a local drive letter.</summary>
    /// <remarks>
    /// <para>
    /// Any process can publish such a title, and <c>File.Exists</c> on a dead network share takes about 21 seconds,
    /// which stalls the whole pass. So this runs before every file system call, and before <c>Path.GetFullPath</c>.
    /// </para>
    /// <para>
    /// A drive letter can be mapped to a dead share as well, directly or through <c>subst</c>, and costs the same.
    /// <see cref="VolumeIdentity.Through"/> finds that out without opening anything, in about a millisecond (see
    /// <c>internals/kb/windows.md</c>). Only network drives are refused: refusing more would leave
    /// strays running.
    /// </para>
    /// </remarks>
    public static bool IsRootedLocalDriveLetterPath(string title) =>
        title is { Length: >= 3 }
        && char.IsAsciiLetter(title[0])
        && title[1] is ':'
        && title[2] is '\\' or '/'
        && !title.Contains('\0', StringComparison.Ordinal)
        && VolumeIdentity.Through(title).Kind is not VolumeKind.Network;

    private async Task<StraySweepResult> PassAsync(Stopwatch clock)
    {
        using var scan = BrowserProcesses.ScanFor(_images);
        var walk = MessageWindows.Walk(MessageWindows.ChromiumSingletonClass);

        var attributed = new Dictionary<int, string>();
        var rejected = new List<string>();
        var titled = 0;

        foreach (var window in walk.Windows)
        {
            if (window.ProcessId is 0 || MessageWindows.TitleOf(window.Handle) is not { } title)
            {
                continue;
            }

            titled++;

            // Every title and not only a candidate's: a stranger's network path stalls this loop just as well.
            if (!IsRootedLocalDriveLetterPath(title))
            {
                rejected.Add(title);
                continue;
            }

            attributed[window.ProcessId] = title;
        }

        var terminated = new List<StrayTermination>();
        var spared = new List<StraySpared>();
        var unattributable = new List<StrayCandidate>();

        foreach (var candidate in scan.Candidates)
        {
            if (!attributed.TryGetValue(candidate.ProcessId, out var title))
            {
                unattributable.Add(candidate);
                continue;
            }

            await JudgeAsync(candidate, title, terminated, spared).ConfigureAwait(false);
        }

        // Firefox publishes no message window, so every Firefox arrives here without a directory.
        var byProfileLock = await AttributeByProfileLockAsync(unattributable, terminated, spared).ConfigureAwait(false);

        // Without its own executables' real names a pass finds nothing and looks like one over a clean machine.
        if (scan.ImagesUnresolved.Count is not 0)
        {
            SweepLog.CouldNotResolveImages(
                _logger,
                scan.ImagesUnresolved.Count,
                string.Join(Environment.NewLine, scan.ImagesUnresolved));
        }

        if (unattributable.Count is not 0)
        {
            // Only the process that owns the window names a directory, so the helper processes of a browser that is
            // accounted for are in this list too.
            SweepLog.CouldNotAttribute(
                _logger,
                SessionErrors.StrayCannotBeAttributed(
                    [.. unattributable.Select(candidate => (candidate.ProcessId, candidate.ImagePath))]));
        }

        return new StraySweepResult
        {
            Outcome = StraySweepOutcome.Ran,
            Elapsed = clock.Elapsed,
            ProcessesEnumerated = scan.Enumerated,
            ProcessesOpened = scan.Opened,
            Candidates = scan.Candidates.Count,
            ImagesWatched = scan.ImagesWatched,
            ImagesAliased = scan.ImagesAliased,
            ImagesUnresolved = scan.ImagesUnresolved,
            WindowsWalked = walk.Windows.Count,
            TitledWindows = titled,
            WalkRestarts = walk.Restarts,
            WalkTruncated = walk.Truncated,
            RejectedTitles = rejected,
            Terminated = terminated,
            Spared = spared,
            AttributedByProfileLock = byProfileLock,
            Unattributable = [.. unattributable.Select(candidate => (candidate.ProcessId, candidate.ImagePath))],
            Index = _index is null ? null : await _index.SweepAsync().ConfigureAwait(false),

            // Inside the sweep's gate, and it takes the live set's own gate too: that one keeps out a join, which older
            // BrowserAI versions still make.
            LiveMarkers = _liveInstallRoot is null ? null : await LiveInstances.ReclaimStaleMarkersAsync(_liveInstallRoot, _logger).ConfigureAwait(false),
        };
    }

    /// <summary>Finds the session of a Firefox: asks for each known session which process holds its profile's <c>parent.lock</c>.</summary>
    /// <remarks>
    /// <para>
    /// The search goes from profile to process, because nothing a Firefox process shows names its profile.
    /// </para>
    /// <para>
    /// The Restart Manager answers about any file, a person's own Firefox profile included. So its answer counts
    /// only for a process that is already a candidate, with the same start time. <see cref="ActOnAsync"/> still
    /// checks the session's lock after that.
    /// </para>
    /// </remarks>
    /// <param name="unattributable">The candidates no window claimed. Those this attributes are removed from it.</param>
    /// <param name="terminated">Where a termination is recorded.</param>
    /// <param name="spared">Where a refusal to act is recorded.</param>
    /// <returns>How many candidates this attributed.</returns>
    private async Task<int> AttributeByProfileLockAsync(
        List<StrayCandidate> unattributable,
        List<StrayTermination> terminated,
        List<StraySpared> spared)
    {
        if (_index is null || _profileLockImages.Count is 0)
        {
            return 0;
        }

        // In every spelling, as the scan matched them: with a link above the browsers folder the path Windows reports
        // is another one than the path BrowserAI made.
        var firefoxes = ImageSpellings.Of(_profileLockImages).Matched;
        var pending = unattributable
            .Where(candidate => firefoxes.Contains(candidate.ImagePath))
            .ToList();

        if (pending.Count is 0)
        {
            return 0;
        }

        var attributed = 0;

        // The folders and not their records. Opening a record leaves files beside it, and one that cannot be read says
        // nothing about who holds the profile.
        foreach (var location in await _index.PresentAsync().ConfigureAwait(false))
        {
            if (pending.Count is 0)
            {
                break;
            }

            var profile = Path.Combine(location.FullPath, SessionLayout.ProfileFolderName);

            // The cheap question first: a Restart Manager query takes about 640 ms, because it walks every handle of the
            // machine. Firefox never deletes parent.lock, so without the file no Firefox has run in this profile. With
            // the file, nothing is known yet.
            if (!File.Exists(FirefoxProfile.LockFileIn(profile)))
            {
                continue;
            }

            IReadOnlyList<FileHolder> holders;

            try
            {
                holders = FirefoxProfile.HoldersOf(profile);
            }
            catch (Exception failure) when (failure is Win32Exception or ArgumentException or IOException)
            {
                // No answer is not the same as "nothing holds it". The candidate stays reported and alive.
                SweepLog.ProfileLockUnreadable(_logger, profile, failure);
                continue;
            }

            if (holders.Count is 0)
            {
                continue;
            }

            foreach (var candidate in pending.ToList())
            {
                // The start time as well as the process id, because Windows reuses process ids.
                if (!holders.Any(holder =>
                        holder.ProcessId == candidate.ProcessId
                        && holder.StartedFileTime == candidate.CreatedFileTime))
                {
                    continue;
                }

                attributed++;
                _ = pending.Remove(candidate);
                _ = unattributable.Remove(candidate);

                SweepLog.AttributedByProfileLock(_logger, candidate.ProcessId, location.FullPath);
                await ActOnAsync(candidate, [location], profile, terminated, spared).ConfigureAwait(false);
            }
        }

        return attributed;
    }

    private async Task JudgeAsync(StrayCandidate candidate, string title, List<StrayTermination> terminated, List<StraySpared> spared)
    {
        // Another process published this text, and it is about to decide whether something is ended. A title that is
        // not spelled the way BrowserAI records a path is spared and not resolved.
        var verdict = CanonicalPath.Of(title, PathOrigin.Read, "title");

        if (verdict.Refusal is { } refusal)
        {
            spared.Add(new StraySpared(candidate.ProcessId, title, refusal));
            return;
        }

        var directories = SessionDirectoriesFrom(verdict.Canonical!);

        if (directories.Count is 0)
        {
            spared.Add(new StraySpared(candidate.ProcessId, title, $"'{title}' holds no '{SessionLayout.LockFileName}', so it is not a BrowserAI session directory"));
            return;
        }

        SessionPath[] locations;

        try
        {
            locations = [.. directories.Select(SessionPath.For)];
        }
        catch (ArgumentException failure)
        {
            spared.Add(new StraySpared(candidate.ProcessId, title, failure.Message));
            return;
        }

        await ActOnAsync(candidate, locations, title, terminated, spared).ConfigureAwait(false);
    }

    /// <summary>The last check and the kill, for both ways of finding the session.</summary>
    /// <param name="candidate">The process, with the handle that keeps its process id from being reused.</param>
    /// <param name="locations">Every session directory it can belong to, the likeliest first. One in use spares it.</param>
    /// <param name="published">What the attribution had to work with, for the record.</param>
    /// <param name="terminated">Where a termination is recorded.</param>
    /// <param name="spared">Where a refusal to act is recorded.</param>
    private async Task ActOnAsync(
        StrayCandidate candidate,
        SessionPath[] locations,
        string published,
        List<StrayTermination> terminated,
        List<StraySpared> spared)
    {
        var location = locations[0];
        var holds = new List<SessionDirectoryHold>();

        try
        {
            // The session's lock is held during the whole kill, and taken without writing anything: a normal acquire
            // would put the sweeper into the crashed session's own history.
            foreach (var possible in locations)
            {
                var (refusal, hold) = await SessionLock.TryHoldUnownedAsync(possible).ConfigureAwait(false);

                if (hold is null)
                {
                    spared.Add(new StraySpared(candidate.ProcessId, published, refusal ?? $"'{possible.FullPath}' could not be held"));
                    return;
                }

                holds.Add(hold);
            }

            // Opened before the kill, to be waited on after it.
            using var ending = BrowserProcesses.Hold(candidate.ProcessId, candidate.CreatedFileTime);

            if (candidate.TryTerminate(out var why))
            {
                // A process that was told to end can keep its files open until its disk requests are done. The lock waits
                // for that, or a session resumed meanwhile meets the old browser in its profile.
                if (ending is not null && !await HandleWaits.WhenSignaledAsync(ending, SessionTimes.ChildTreeEnd).ConfigureAwait(false))
                {
                    SweepLog.StillEnding(_logger, candidate.ProcessId, SessionTimes.ChildTreeEnd);
                }

                SweepLog.Terminated(_logger, candidate.ProcessId, candidate.ImagePath, location.FullPath);
                terminated.Add(new StrayTermination(candidate.ProcessId, candidate.ImagePath, location.FullPath));
            }
            else
            {
                spared.Add(new StraySpared(candidate.ProcessId, published, why ?? "it could not be terminated"));
            }
        }
        finally
        {
            holds.ForEach(static hold => hold.Dispose());
        }
    }

    /// <summary>The session directories a published profile path can belong to, the likeliest first.</summary>
    /// <remarks>
    /// BrowserAI's profile is the subfolder <c>profile</c> of the session, so the lock file is one level up. It
    /// looks there only when the folder has exactly that name. The folder itself counts as well when it is a
    /// session: a session can lie in the folder <c>profile</c> of another one, and either can be in use.
    /// </remarks>
    private static List<string> SessionDirectoriesFrom(string full)
    {
        var directories = new List<string>(2);

        if (string.Equals(Path.GetFileName(full), SessionLayout.ProfileFolderName, StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(full) is { Length: > 0 } parent
            && File.Exists(Path.Combine(parent, SessionLayout.LockFileName)))
        {
            directories.Add(parent);
        }

        if (File.Exists(Path.Combine(full, SessionLayout.LockFileName)))
        {
            directories.Add(full);
        }

        return directories;
    }
}

/// <summary>How a pass ended.</summary>
internal enum StraySweepOutcome
{
    /// <summary>It ran.</summary>
    Ran,

    /// <summary>Another process was already sweeping, so nothing was missed.</summary>
    Skipped,

    /// <summary>The machine-wide lock could not be created, so nothing was looked at.</summary>
    NoLock,
}

/// <summary>A process the sweep ended, its binary, and the session directory it was attributed to.</summary>
internal sealed record StrayTermination(int ProcessId, string ImagePath, string Directory);

/// <summary>A candidate the sweep left running, the directory it published, and why it was left alone.</summary>
internal sealed record StraySpared(int ProcessId, string Title, string Why);

/// <summary>What one pass found and what it did.</summary>
internal sealed record StraySweepResult
{
    /// <summary>How the pass ended.</summary>
    public required StraySweepOutcome Outcome { get; init; }

    /// <summary>How long it took, including the wait for the gate.</summary>
    public required TimeSpan Elapsed { get; init; }

    /// <summary>Whether the last holder of the gate died inside its pass.</summary>
    public bool GateWasAbandoned { get; init; }

    /// <summary>How many processes the machine reported.</summary>
    public int ProcessesEnumerated { get; init; }

    /// <summary>How many of them could be opened at all.</summary>
    public int ProcessesOpened { get; init; }

    /// <summary>How many were running one of our binaries.</summary>
    public int Candidates { get; init; }

    /// <summary>How many executables the pass counted as ours.</summary>
    public int ImagesWatched { get; init; }

    /// <summary>How many of them Windows spells differently from the path BrowserAI composed, as under an install root that is a link. No fault.</summary>
    public int ImagesAliased { get; init; }

    /// <summary>Every executable whose real spelling could not be found, one sentence each. No process running one of these can be detected.</summary>
    public IReadOnlyList<string> ImagesUnresolved { get; init; } = [];

    /// <summary>How many message-only windows of the class were walked.</summary>
    public int WindowsWalked { get; init; }

    /// <summary>How many of them carried a name at all. Many windows and no names means that reading the names is broken.</summary>
    public int TitledWindows { get; init; }

    /// <summary>How many times a window destroyed during the walk forced a restart.</summary>
    public int WalkRestarts { get; init; }

    /// <summary>Whether the walk gave up, so that the attribution is incomplete.</summary>
    public bool WalkTruncated { get; init; }

    /// <summary>Titles refused before any file system call touched them.</summary>
    public IReadOnlyList<string> RejectedTitles { get; init; } = [];

    /// <summary>Processes the sweep ended.</summary>
    public IReadOnlyList<StrayTermination> Terminated { get; init; } = [];

    /// <summary>Candidates left running, each with the reason.</summary>
    public IReadOnlyList<StraySpared> Spared { get; init; } = [];

    /// <summary>How many candidates were attributed through a Firefox profile lock.</summary>
    public int AttributedByProfileLock { get; init; }

    /// <summary>Candidates nothing attributed. Reported, never touched.</summary>
    public IReadOnlyList<(int ProcessId, string ImagePath)> Unattributable { get; init; } = [];

    /// <summary>What the cleaning of the index did, when it ran.</summary>
    public SessionIndexSweep? Index { get; init; }

    /// <summary>What the removal of stale live markers did, or <see langword="null"/> when the sweep was given no install root.</summary>
    public LiveMarkerReclaim? LiveMarkers { get; init; }

    /// <summary>One line for the log.</summary>
    public string Summary =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"outcome={Outcome} elapsed={Elapsed.TotalMilliseconds:F1}ms processes={ProcessesEnumerated}/{ProcessesOpened} candidates={Candidates} images={ImagesWatched} aliasedImages={ImagesAliased} unresolvedImages={ImagesUnresolved.Count} windows={WindowsWalked} titled={TitledWindows} restarts={WalkRestarts} truncated={WalkTruncated} terminated={Terminated.Count} spared={Spared.Count} byProfileLock={AttributedByProfileLock} unattributable={Unattributable.Count} rejectedTitles={RejectedTitles.Count} indexRemoved={Index?.Removed.Count ?? 0} liveMarkers=[{LiveMarkers?.Summary ?? "-"}] abandonedGate={GateWasAbandoned}");
}

/// <summary>The stray sweep's log messages.</summary>
internal static partial class SweepLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Stray sweep: {Summary}")]
    public static partial void Finished(ILogger logger, string summary);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Debug,
        Message = "A stray sweep is already running under '{Mutex}', so this process skipped its own. A skipped sweep is not a missed one.")]
    public static partial void AlreadyRunning(ILogger logger, string mutex);

    /// <summary>A warning, because the pass that died may have ended a part of a browser's processes and not the rest.</summary>
    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Warning,
        Message = "'{Mutex}' was abandoned by a previous sweeper that died holding it. It is acquired and this pass is proceeding; the previous pass did not finish.")]
    public static partial void SweepLockWasAbandoned(ILogger logger, string mutex);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Warning,
        Message = "The stray sweep did not run: '{Mutex}' could not be created. BrowserAI is degraded, not broken -- sessions still work, but a browser nothing claims will not be found.")]
    public static partial void NoSweepLock(ILogger logger, string mutex, Exception failure);

    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Warning,
        Message = "Terminated a stray browser: pid={ProcessId} image={ImagePath} session={Directory}. Its session directory was unlocked, so nothing owned it.")]
    public static partial void Terminated(ILogger logger, int processId, string imagePath, string directory);

    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Warning,
        Message = "The stray browser pid={ProcessId} was still ending {Waited} after it was told to. Its profile stays in use until it is gone.")]
    public static partial void StillEnding(ILogger logger, int processId, TimeSpan waited);

    /// <summary>Logs the sentence the error catalogue has for candidates without a session.</summary>
    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "{Report}")]
    public static partial void CouldNotAttribute(ILogger logger, string report);

    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Information,
        Message = "Attributed pid={ProcessId} to session={Directory} through its Firefox profile lock; no message window names a Firefox.")]
    public static partial void AttributedByProfileLock(ILogger logger, int processId, string directory);

    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Warning,
        Message = "Could not ask which process holds the profile lock under {Profile}; nothing was attributed to that session and nothing was terminated.")]
    public static partial void ProfileLockUnreadable(ILogger logger, string profile, Exception failure);

    [LoggerMessage(
        EventId = 10,
        Level = LogLevel.Warning,
        Message = "The stray sweep could not establish what the filesystem calls {Count} of the executables it counts as ours, so nothing running out of them can be detected and a clean-looking census is not evidence of a clean machine:\n{Images}")]
    public static partial void CouldNotResolveImages(ILogger logger, int count, string images);

    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Error,
        Message = "The stray sweep failed. Nothing was terminated and nothing else is affected; the next BrowserAI startup will try again.")]
    public static partial void Failed(ILogger logger, Exception failure);
}
