// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <content>One install: the wait for another process, the turn, the run of the installer and the caps on it.</content>
internal sealed partial class BrowserProvisioner
{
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

    private InstallAttempt Start(string browser, BrowsersManifest manifest)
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

        return new InstallAttempt(task, started, phase);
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

            try
            {
                if (held.Acquisition is MutexAcquisition.AcquiredAbandoned && !IsComplete(directory))
                {
                    // The holder died in the middle of its install. Said and not deleted here: what it left goes
                    // where every install clears its folder, once it is certain that no session lies in it.
                    ProvisioningLog.AbandonedInstallFound(_logger, browser, directory);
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
        var own = await WeighOwnAsync(browser, directory, 0).ConfigureAwait(false);
        var root = await RootWeight.StartAsync(WeighAsync, watched).ConfigureAwait(false);

        phase.Observed(own, deadline.Elapsed, extracting: false);

        using var poll = new PeriodicTimer(_timers.Poll, _timers.Clock);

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

            var now = await root.LookAsync().ConfigureAwait(false);

            own = await WeighOwnAsync(browser, directory, own).ConfigureAwait(false);
            phase.Observed(own, deadline.Elapsed, Directory.Exists(directory));

            if (now - root.LastChange > _timers.StallCap)
            {
                // The holder lives and has written nothing for the whole cap. It belongs to another process and
                // cannot be stopped from here, so only the waiting ends.
                ProvisioningLog.HolderStalled(_logger, browser, (int)_timers.StallCap.TotalMinutes);

                return (
                    new ProvisioningResult(
                        false,
                        $"Another BrowserAI process still holds the provisioning lock for {browser} and has written nothing at all under '{BrowsersDirectory}' for {Minutes(_timers.StallCap)} minutes; the root has weighed {Bytes(root.Bytes)} since {Seconds(root.LastChange)} s in, out of {Seconds(now)} s of waiting. Nothing was downloaded here, and nothing was stopped -- that install belongs to another process. Close it, or wait for it."),
                    null);
            }

            if (_stopping.IsCancellationRequested)
            {
                return (
                    new ProvisioningResult(false, $"BrowserAI is shutting down; the wait for another process to finish provisioning {browser} was abandoned."),
                    null);
            }

            await WaitForNextPollAsync(poll, _stopping.Token).ConfigureAwait(false);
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
        var root = await RootWeight.StartAsync(WeighAsync, new WatchedTime(AttemptClock.Start(_timers.Clock), _timers.LongestLook)).ConfigureAwait(false);

        using var poll = new PeriodicTimer(_timers.Poll, _timers.Clock);

        while (true)
        {
            var held = await turn.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

            if (held.Held)
            {
                return (null, held);
            }

            if (await root.LookAsync().ConfigureAwait(false) - root.LastChange > patience)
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

            await WaitForNextPollAsync(poll, _stopping.Token).ConfigureAwait(false);
        }
    }

    private async Task<ProvisioningResult> RunInstallerAloneAsync(string browser, BrowsersManifest manifest, string directory, AttemptPhase phase)
    {
        var revision = manifest.For(browser);
        var deadline = AttemptClock.Start(_timers.Clock);

        _ = await FileSystemThread.CreateDirectoryAsync(BrowsersDirectory).ConfigureAwait(false);

        // Asked once, because the marker can go while this runs.
        var isThere = IsComplete(directory);

        if (await ASessionInTheWayAsync(manifest, isThere ? [] : [directory]).ConfigureAwait(false) is { } inTheWay)
        {
            return new ProvisioningResult(false, $"{revision.Description} was not downloaded: {inTheWay}");
        }

        if (isThere)
        {
            var helpers = string.Join(", ", MissingHelpers(manifest));

            ProvisioningLog.FetchingHelpers(_logger, browser, revision.Revision, helpers, BrowsersDirectory);
        }
        else
        {
            if (await RemoveLeftoversAsync(browser, directory).ConfigureAwait(false) is { } inUse)
            {
                return new ProvisioningResult(false, $"{revision.Description} was not downloaded: {inUse}");
            }

            ProvisioningLog.Downloading(_logger, browser, revision.Revision, BrowsersDirectory);
        }

        // A browser that is there may be running, and nobody looked. Asked for it by name, Playwright empties its folder
        // when the marker has gone by then, so it is asked for the helpers alone.
        var target = isThere ? ProvisionedBrowsers.SharedInstallTarget : browser;
        var leftover = isThere ? null : MadeAt(directory);

        using var run = await StartInstaller(target, BrowsersDirectory).ConfigureAwait(false);

        var failure = await WatchAsync(run, target, directory, leftover, deadline, phase).ConfigureAwait(false);

        if (failure is not null)
        {
            // Closes the job: ending the installer alone would leave the process that downloads running.
            run.Stop();

            // What is left is of no use, takes up to 400 MB, and would be counted by the next attempt.
            var (isComplete, stays) = await RemoveUnlessCompleteAsync(directory).ConfigureAwait(false);

            return new ProvisioningResult(
                false,
                isComplete
                    ? $"{failure} {Kept(revision, directory, MissingHelpers(manifest))}"
                    : $"{failure} {stays ?? "Nothing usable was left on disk."}");
        }

        // The process can be gone before the last of its output has been read, and its last lines are the ones
        // that name the error.
        await run.OutputEndedAsync().ConfigureAwait(false);

        var exitCode = run.ExitCode;
        var output = run.Network.Quotable(run.Output);

        // The markers as well as the exit code: an installer can exit with 0 without them, and a browser
        // without its marker fails to start with "spawn EFTYPE".
        if (exitCode is not 0 || !IsComplete(directory) || MissingHelpers(manifest).Count is not 0)
        {
            var said = Said(output) + (run.Network.Explain(output) is { } way ? $"\n{way}" : string.Empty);
            var exited = $"The installer for {revision.Description} exited with code {exitCode.ToString(CultureInfo.InvariantCulture)}";

            ProvisioningLog.InstallerRefused(_logger, browser, exitCode, said);

            var (isComplete, stays) = await RemoveUnlessCompleteAsync(directory).ConfigureAwait(false);

            return new ProvisioningResult(
                false,
                isComplete
                    ? $"{exited}. {Kept(revision, directory, MissingHelpers(manifest))} {said}"
                    : $"{exited} and left no '{BrowsersManifest.InstallationCompleteMarker}' in '{directory}'. {(stays is null ? string.Empty : $"{stays} ")}{said}");
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            var said = output.Trim();
            ProvisioningLog.InstallerSaid(_logger, browser, said);
        }

        ProvisioningLog.Installed(_logger, browser, revision.Revision, (int)deadline.Elapsed.TotalSeconds, directory);

        return new ProvisioningResult(true, $"{revision.Description} was downloaded into '{directory}' in {deadline.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s.");
    }

    /// <summary>
    /// Why an installer may not run now, because a folder that it empties has a session in it, or <see langword="null"/>
    /// when none has. It empties the given folders, and those of the helpers that are missing.
    /// </summary>
    /// <remarks>
    /// Older versions of BrowserAI let a session be made there, and nothing but the person may delete that one. Whatever
    /// deletes keeps a session all the same, but a browser would then be downloaded and unpacked around it.
    /// </remarks>
    /// <param name="manifest">The payload's manifest.</param>
    /// <param name="directories">The folders beside those of the helpers.</param>
    private async Task<string?> ASessionInTheWayAsync(BrowsersManifest manifest, IReadOnlyList<string> directories)
    {
        foreach (var folder in directories.Union(MissingHelpers(manifest).Select(helper => Path.Combine(BrowsersDirectory, manifest.For(helper).DirectoryName))))
        {
            if (await ASessionIsInAsync(folder).ConfigureAwait(false) is { } inTheWay)
            {
                return inTheWay;
            }
        }

        return null;
    }

    private static async Task<string?> ASessionIsInAsync(string directory) =>
        await FileSystemThread.RunAsync(() => SessionLayout.HoldsASessionHere(directory)).ConfigureAwait(false)
            ? $"there is a BrowserAI session in '{directory}', or that folder could not be looked through, and an install empties it. The session's folder has to be moved to another place first, such as the project it belongs to, once its browser is closed and the conversation that used it has ended."
            : null;

    /// <summary>
    /// Why a browser's folder that counts as incomplete may not be emptied, because a program runs from it, or
    /// <see langword="null"/> when it may.
    /// </summary>
    /// <remarks>
    /// A browser goes on when its folder loses the marker, and Windows would let every file go that it does not hold
    /// open. A process that Windows does not name stops a reinstall and not this: there is no browser here yet, and one
    /// such process would keep it away for as long as it runs. The same goes for a question that Windows does not answer.
    /// </remarks>
    /// <param name="directory">The browser's folder.</param>
    /// <param name="census">What finds the programs that run from a folder: <see cref="BrowserProcesses.RunningFrom"/>, or a test's own.</param>
    internal static string? WhoRunsFrom(string directory, Func<string, IReadOnlyList<RunningImage>> census)
    {
        List<RunningImage> running;

        try
        {
            running = [.. census(directory).Where(static one => one.ImagePath is not RunningImage.UnknownProgram)];
        }
        catch (Win32Exception)
        {
            return null;
        }

        var pids = string.Join(", ", running.Select(static one => one.ProcessId.ToString(CultureInfo.InvariantCulture)));

        return running.Count is 0
            ? null
            : $"something still runs from '{directory}' (pid {pids}), and an install empties that folder first. When it is the browser of an open session, call {SessionToolSurface.Close} on that session. Anything else has to be closed by the person.";
    }

    /// <summary>
    /// Deletes a browser's folder that counts as incomplete, unless a program runs from it. Every such delete of an install
    /// goes through here, so that none goes without that question: a browser starts before its helpers have come, and can
    /// lose the marker while they do.
    /// </summary>
    /// <param name="directory">The browser's folder.</param>
    /// <param name="failures">As for <see cref="TreeDelete.RemoveAsync"/>.</param>
    /// <returns>What <see cref="WhoRunsFrom"/> says when nothing was deleted, or <see langword="null"/>.</returns>
    private static async Task<string?> EmptyAsync(string directory, List<string> failures)
    {
        if (WhoRunsFrom(directory, BrowserProcesses.RunningFrom) is { } inUse)
        {
            return inUse;
        }

        await TreeDelete.RemoveAsync(directory, failures).ConfigureAwait(false);
        return null;
    }

    /// <summary>Removes the folder an earlier install that broke off left for a browser, before the next one downloads.</summary>
    /// <remarks>
    /// The folder's appearance is what tells that unpacking has begun, so one that is there already would
    /// run out the time for unpacking during the download. Upstream removes it too, but only when it has
    /// downloaded. What will not go stays and is logged, and <see cref="WatchAsync"/> is told of it.
    /// </remarks>
    /// <returns>Why nothing was removed, as <see cref="EmptyAsync"/> says it, or <see langword="null"/>.</returns>
    private async Task<string?> RemoveLeftoversAsync(string browser, string directory)
    {
        var failures = new List<string>();
        var inUse = await EmptyAsync(directory, failures).ConfigureAwait(false);

        if (failures.Count is not 0)
        {
            var kept = string.Join(Environment.NewLine, failures);
            ProvisioningLog.LeftoversStay(_logger, browser, directory, kept);
        }

        return inUse;
    }

    /// <summary>Removes what an install that did not finish left in a browser's folder, but leaves a complete browser as it is.</summary>
    /// <remarks>
    /// Upstream marks the browser as soon as it is unpacked and fetches the helpers after it, so an install
    /// that failed on a helper has left a complete browser, which sessions may already be using.
    /// </remarks>
    /// <param name="directory">The browser's folder.</param>
    /// <returns>
    /// Whether the browser is complete and still there. When it is not, what a failed install says of a program that runs
    /// from the folder, or of a session that came into it meanwhile, or <see langword="null"/>.
    /// </returns>
    private static async Task<(bool IsComplete, string? Stays)> RemoveUnlessCompleteAsync(string directory)
    {
        if (IsComplete(directory))
        {
            return (true, null);
        }

        var inTheWay = await EmptyAsync(directory, []).ConfigureAwait(false) ?? await ASessionIsInAsync(directory).ConfigureAwait(false);

        return (false, inTheWay is null ? null : $"Before the next download: {inTheWay}");
    }

    /// <summary>What a failed install says when the browser itself is complete.</summary>
    private static string Kept(BrowserRevision revision, string directory, List<string> missing) =>
        $"{revision.Description} itself is complete in '{directory}' and stays."
        + (missing.Count is 0 ? string.Empty : $" Still missing beside it: {string.Join(", ", missing)}.");

    /// <summary>Watches one run of the installer against the two caps.</summary>
    /// <remarks>What the progress counts is part of what the caps weigh, so a caller is never told of progress in an install that is stopped for having none.</remarks>
    /// <param name="run">The installer.</param>
    /// <param name="browser">What it was asked for: the family, or the helpers beside it.</param>
    /// <param name="directory">The browser's folder, whose appearance starts the second cap.</param>
    /// <param name="leftover">When that folder was made, for one that an earlier install left there, or <see langword="null"/>. The next one counts.</param>
    /// <param name="deadline">The clock of this attempt.</param>
    /// <param name="phase">Where the progress goes.</param>
    /// <returns>Why the installer has to be stopped, or <see langword="null"/> when it exited by itself.</returns>
    private async Task<string?> WatchAsync(IInstallerRun run, string browser, string directory, DateTime? leftover, AttemptClock deadline, AttemptPhase phase)
    {
        // Both caps read this and not the clock, so that the hours a computer slept do not count.
        var watched = new WatchedTime(deadline, _timers.LongestLook);
        var extraction = default(TimeSpan?);
        var own = await WeighOwnAsync(browser, directory, 0).ConfigureAwait(false);
        var root = await RootWeight.StartAsync(WeighAsync, watched).ConfigureAwait(false);

        // What was counted while this attempt waited for another one is not this download's.
        phase.CountFromHere();
        phase.Observed(own, deadline.Elapsed, extracting: false);

        using var poll = new PeriodicTimer(_timers.Poll, _timers.Clock);

        while (!run.HasExited)
        {
            if (_stopping.IsCancellationRequested)
            {
                return $"BrowserAI is shutting down; the download of {browser} was stopped.";
            }

            // Upstream makes this folder only when it starts to unpack, and removes an older one just before. Both can
            // fall between two looks, so the two are told apart by when they were made (internals/facts/windows.md).
            if (extraction is null && MadeAt(directory) is { } made && made != leftover)
            {
                extraction = watched.Read();
                ProvisioningLog.Extracting(_logger, browser, (int)deadline.Elapsed.TotalSeconds);
            }

            var now = await root.LookAsync().ConfigureAwait(false);

            own = await WeighOwnAsync(browser, directory, own).ConfigureAwait(false);
            phase.Observed(own, deadline.Elapsed, extraction is not null);

            if (now - root.LastChange > _timers.StallCap)
            {
                ProvisioningLog.CapReached(_logger, browser, "stall", (int)_timers.StallCap.TotalMinutes);

                return $"Provisioning {browser} wrote nothing at all under '{BrowsersDirectory}' for {Minutes(_timers.StallCap)} minutes and was stopped; the root has weighed {Bytes(root.Bytes)} since {Seconds(root.LastChange)} s in, out of {Seconds(now)} s elapsed.";
            }

            if (extraction is { } began && now - began > _timers.ExtractionCap)
            {
                ProvisioningLog.CapReached(_logger, browser, "extraction", (int)_timers.ExtractionCap.TotalMinutes);

                return $"Extracting {browser} passed the {Minutes(_timers.ExtractionCap)}-minute cap and was stopped.";
            }

            await WaitForNextPollAsync(poll, _stopping.Token).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>When a folder was made, or <see langword="null"/> when it is not there or could not be looked at.</summary>
    private static DateTime? MadeAt(string directory)
    {
        try
        {
            var made = Directory.GetCreationTimeUtc(directory);

            // What .NET answers for a folder that is not there.
            return made.Year > 1601 ? made : null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Waits for the next look, or for shutdown, which does not fault the wait: the loop looks at that next.</summary>
    /// <remarks>
    /// The timer runs on the clock the caps read, so that a test drives both. It keeps one tick that came
    /// while the loop was not waiting, and the next wait then returns at once.
    /// </remarks>
    private static async Task WaitForNextPollAsync(PeriodicTimer poll, CancellationToken stopping)
    {
        try
        {
            _ = await poll.WaitForNextTickAsync(stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    private static string Bytes(long bytes) =>
        $"{Megabytes(bytes)} ({bytes.ToString("N0", CultureInfo.InvariantCulture)} B)";

    private static string Seconds(TimeSpan span) =>
        span.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);

    private static string Minutes(TimeSpan span) =>
        span.TotalMinutes.ToString(span.TotalMinutes < 1 ? "F2" : "F0", CultureInfo.InvariantCulture);

    /// <summary>How much of what a failed installer wrote is quoted, counted back from its end, and how much of its error line.</summary>
    internal const int InstallerTailCharacters = 800;

    /// <summary>What a failed installer said, as a failure quotes it: its error line, and the end of everything it wrote.</summary>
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
            : $"The installer's error line: {(error.Length > InstallerTailCharacters ? $"{error[..InstallerTailCharacters]} [...]" : error)}\nThe end of what it said: {tail}";
    }

    /// <summary>A line that names an error the way Node and commander print one.</summary>
    [GeneratedRegex(@"^(?:[A-Za-z_$][A-Za-z0-9_$]*)?(?:Error|error)(?: \[[^\]]+\])?: \S", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();

    /// <summary>Weighs the browsers root through <see cref="WeighBrowsersRoot"/>, on the file-system thread.</summary>
    private Task<long> WeighAsync(long previous) => FileSystemThread.RunAsync(() => WeighBrowsersRoot(BrowsersDirectory, previous));

    /// <summary>Weighs the two folders only this family's install writes into, for <see cref="ProvisioningProgress.Written"/>.</summary>
    private Task<long> WeighOwnAsync(string browser, string directory, long previous) =>
        FileSystemThread.RunAsync(() => ObservedBytes([DownloadDirectoryOf(BrowsersDirectory, browser), directory], previous));

    /// <summary>
    /// Every byte under the given folders that is no session's, or the last number when one cannot be read, so that
    /// neither counts as progress.
    /// </summary>
    private static long ObservedBytes(IReadOnlyList<string> folders, long previous) =>
        folders.Aggregate((long?)0, static (sum, folder) => sum + FolderWeight.WithoutSessionsHere(folder)) ?? previous;
}
