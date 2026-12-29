// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;
using static BrowserAI.Sessions.CallArguments;
using static BrowserAI.Sessions.SessionAnswers;

namespace BrowserAI.Sessions;

/// <summary>
/// <c>browserai_reinstall_browser</c>, and the wait of a call that needs the browsers while a
/// reinstall has them.
/// </summary>
/// <remarks>
/// Both ask the same question of the claim on the browsers folder: who has it, and does that end by
/// itself.
/// </remarks>
/// <param name="environment">What the sessions need from the process around them.</param>
/// <param name="live">The sessions this process has open, by their key.</param>
/// <param name="index">Where the sessions of this PC are found.</param>
/// <param name="logger">The process log.</param>
/// <param name="claims">Where a refused call is written down.</param>
internal sealed class ReinstallTool(
    SessionEnvironment environment,
    ConcurrentDictionary<string, LiveSession> live,
    SessionIndex index,
    ILogger logger,
    SessionClaims claims)
{
    private readonly SessionEnvironment _environment = environment;
    private readonly ConcurrentDictionary<string, LiveSession> _live = live;
    private readonly SessionIndex _index = index;
    private readonly ILogger _logger = logger;

    /// <summary>
    /// <c>browserai_reinstall_browser</c>: deletes one shared browser tree and downloads it again,
    /// or refuses and says what is using it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The caller has to name the browser. Reinstalling both would delete one that works, and a
    /// default would let a caller with a broken Firefox hear that a reinstall succeeded while its
    /// Firefox is as broken as before.
    /// </para>
    /// <para>
    /// It refuses while any session is open on this machine, whatever its browser. The browsers are
    /// shared, so making room would mean ending browsers that other agents drive, which is also why
    /// there is no argument to force it. What ends by itself is waited for: another reinstall, an
    /// install that is running, and the browser of a session that was closed.
    /// </para>
    /// <para>
    /// The new tree cannot be downloaded beside the old one and swapped in, because Windows does
    /// not rename a folder that holds open executables. So for a while there is no browser
    /// installed, and the answer says so.
    /// </para>
    /// <para>
    /// The claim taken first keeps a peer from opening a session during the delete, see
    /// <see cref="MaintenanceLock"/>. An install that is writing into the tree is met later, under
    /// the provisioning mutex.
    /// </para>
    /// </remarks>
    public async Task<ToolOutcome> ReinstallBrowserAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var target = Browser(arguments, "browser", fallback: null, ProvisionedBrowsers.ReinstallTargets);
        var root = _environment.Paths.BrowsersDirectory;
        BrowsersHeldBy? toldOf = null;
        long? unknownSince = null;

        try
        {
            while (true)
            {
                // First, and held for the whole reinstall. Every open session holds the same file
                // shared, so the kernel refuses this open while any of them lives, in any process
                // on this machine. The provisioning mutexes are taken inside it and never the other
                // way round, or two calls could wait for each other. See MaintenanceLock.
                var claim = await MaintenanceLock.TryTakeExclusiveAsync(root, target).ConfigureAwait(false);
                BrowsersHeldBy? heldBy = BrowsersHeldBy.AnInstall;

                using (var maintenance = claim.Lock)
                {
                    if (maintenance is null)
                    {
                        (var refusal, heldBy) = await WhoHoldsTheRootAsync(claim.Denial, claim.Detail).ConfigureAwait(false);

                        if (refusal is not null)
                        {
                            return new ToolOutcome(refusal, IsError: true);
                        }
                    }
                    else if (await ReinstallAsync(call, target, cancellationToken).ConfigureAwait(false) is { } outcome)
                    {
                        return outcome;
                    }
                }

                // What ends by itself is waited for. The claim is let go first, so that a call that
                // only waits keeps nobody from starting.
                if (heldBy is { } by)
                {
                    unknownSince = null;
                    call.WaitsFor(SessionErrors.WaitsForTheBrowsers(SessionToolSurface.ReinstallBrowser, by, await HowFarItIsAsync(by).ConfigureAwait(false)));

                    if (toldOf != by)
                    {
                        var what = await WhatHoldsThemAsync(by).ConfigureAwait(false);

                        toldOf = by;
                        SessionToolLog.WaitsForTheBrowsers(_logger, SessionToolSurface.ReinstallBrowser, what);
                    }
                }
                else
                {
                    // Mostly a session that is just being opened or closed, which the next look
                    // finds or no longer meets. This wait has an end, because it could be some
                    // other program.
                    unknownSince ??= _environment.Clock.GetTimestamp();

                    if (_environment.Clock.GetElapsedTime(unknownSince.Value) >= SessionTimes.BrowserCloseCap)
                    {
                        return new ToolOutcome(
                            $"{SessionToolSurface.ReinstallBrowser} was not run and nothing was changed: something has '{MaintenanceLock.PathIn(root)}' open, and it is neither a reinstall nor a session BrowserAI knows of. "
                            + $"Every session that is open in any conversation has to be closed first, and when that does not help, the person has to find the program that has the file open. Then call {SessionToolSurface.ReinstallBrowser} again.",
                            IsError: true);
                    }
                }

                if (!await StillThereAfterAMomentAsync(call, cancellationToken).ConfigureAwait(false))
                {
                    return new ToolOutcome(SessionErrors.TheClientWentWhileTheCallWaited(SessionToolSurface.ReinstallBrowser), IsError: true);
                }
            }
        }
        finally
        {
            call.WaitsFor(null);
        }
    }

    /// <summary>
    /// The reinstall itself, with the browsers folder held alone: what is in the way of the delete is
    /// looked for in every folder that would go, and then the provisioner deletes and downloads.
    /// </summary>
    /// <remarks>
    /// <para>
    /// No question about open sessions here: the caller holds the browsers folder alone, and every open
    /// session holds the same file shared. What is looked for is every process that runs an executable out
    /// of a folder, found by its full path and never by its name. Such a process belongs to no session. It
    /// is reported and never ended.
    /// </para>
    /// <para>
    /// For <c>ffmpeg</c> and <c>winldd</c>, which both browsers use, that look is not enough. <c>ffmpeg</c>
    /// runs only while a video is recorded and <c>winldd</c> only while a browser starts, so with ten
    /// sessions open nothing may be running, and the delete would succeed under them. What protects these
    /// folders is the claim on the browsers folder.
    /// </para>
    /// </remarks>
    /// <param name="call">The call, whose wait is over when the delete begins.</param>
    /// <param name="target">What the caller named.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    /// What to tell the caller, or <c>null</c> when an install is running and nothing was done.
    /// </returns>
    private async Task<ToolOutcome?> ReinstallAsync(CallInHand call, string target, CancellationToken cancellationToken)
    {
        var provisioner = _environment.Provisioner;
        var shared = ProvisionedBrowsers.IsShared(target);
        var directories = shared
            ? await provisioner.SharedComponentDirectoriesAsync().ConfigureAwait(false)
            : [await provisioner.DirectoryForAsync(target).ConfigureAwait(false)];
        var (user, tree) = shared ? ("anything", "a tree") : ("a browser", "a browser tree");
        var running = new List<RunningImage>();

        foreach (var directory in directories)
        {
            if (await ASessionIsInTheWayAsync(directory).ConfigureAwait(false) is { } refusal)
            {
                return refusal;
            }

            try
            {
                running.AddRange(BrowserProcesses.RunningFrom(directory));
            }
            catch (Win32Exception failure)
            {
                return new ToolOutcome(
                    $"{SessionToolSurface.ReinstallBrowser} was not run: BrowserAI could not enumerate processes to check whether {user} is still using '{directory}' ({failure.Message}). Nothing was changed. "
                    + $"It refuses instead of guessing, because deleting {tree} that something is running from leaves a directory that is neither the old install nor the new one.",
                    IsError: true);
            }
        }

        if (running.Count is not 0)
        {
            return new ToolOutcome(
                SessionErrors.UnattributableBrowserRunning(
                    SessionToolSurface.ReinstallBrowser,
                    string.Join("' and '", directories),
                    [.. running.Select(entry => (entry.ProcessId, entry.ImagePath))]),
                IsError: true);
        }

        // Without these files the delete could not be followed by an install.
        if (await provisioner.WhyNoInstallerCanStartAsync().ConfigureAwait(false) is { } noInstaller)
        {
            return new ToolOutcome($"{SessionToolSurface.ReinstallBrowser} was not run and nothing was changed: {noInstaller}", IsError: true);
        }

        void begins() => call.WaitsFor(null);

        var outcome = await (shared
            ? provisioner.ReinstallSharedAsync(begins, cancellationToken)
            : provisioner.ReinstallAsync(target, begins, cancellationToken)).ConfigureAwait(false);

        return outcome.Deleted ? AnswerFor(target, outcome) : null;
    }

    /// <summary>The refusal of a reinstall that would delete a session together with a browser, or <c>null</c>.</summary>
    private static async Task<ToolOutcome?> ASessionIsInTheWayAsync(string directory) =>
        await BrowserProvisioner.ASessionIsInAsync(directory).ConfigureAwait(false) is { } inTheWay
            ? new ToolOutcome($"{SessionToolSurface.ReinstallBrowser} was not run and nothing was changed: {inTheWay}", IsError: true)
            : null;

    /// <summary>The answer of a reinstall that deleted something or tried to.</summary>
    /// <param name="target">What the caller named.</param>
    /// <param name="outcome">
    /// What happened. A reinstall that met a running install does not come here: it is waited for.
    /// </param>
    private static ToolOutcome AnswerFor(string target, ReinstallOutcome outcome)
    {
        var removed = outcome.RemovedBytes < 0
            ? "an amount that could not be measured"
            : Megabytes(outcome.RemovedBytes);

        if (outcome.Untouched)
        {
            return new ToolOutcome(
                $"'{outcome.Named}' was left as it was, and nothing was downloaded: the file that marks an install as complete is deleted first, and it would not go:\n"
                + Listing(outcome.Failures)
                + $"\nSomething still has that file open. Once it has exited, call {SessionToolSurface.ReinstallBrowser} again.",
                IsError: true);
        }

        if (outcome.Failures.Count is not 0)
        {
            return new ToolOutcome(
                $"'{outcome.Named}' was only partly removed, so nothing was downloaded on top of it and the {target} install is now incomplete. {outcome.Failures.Count.ToString(CultureInfo.InvariantCulture)} item(s) survived:\n"
                + Listing(outcome.Failures)
                + $"\nOnce whatever has those files open has exited, and a session in the list has been moved to another place, call {SessionToolSurface.ReinstallBrowser} again -- it will delete what is left and download a complete tree.",
                IsError: true);
        }

        return outcome.Status.State is ProvisioningState.Installed
            ? new ToolOutcome(
                $"Re-provisioned {target}. '{outcome.Named}' was deleted ({removed}) and downloaded again. {outcome.Status.Detail}",
                IsError: false)
            : new ToolOutcome(
                $"'{outcome.Named}' was deleted ({removed}) and the download that should have replaced it did not complete, so there is no {target} installed now. {outcome.Status.Detail} "
                + $"Call {SessionToolSurface.ReinstallBrowser} again once the cause is fixed; {SessionToolSurface.Init} also starts a download and returns immediately.",
                IsError: true);
    }

    /// <summary>
    /// What a reinstall that could not take the exclusive claim does about it: the refusal, or what
    /// it waits for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The kernel has answered by now, because every open session holds the claim shared. This only
    /// finds out which cause it was. A claim that could not be opened at all is asked first,
    /// because a count of no sessions would then be taken for another reinstall.
    /// </para>
    /// <para>
    /// A reinstall is asked of the kernel too: it holds the claim alone, so a shared open is refused
    /// while one is running, and the claim's own line says that a reinstall is what refuses it. When
    /// the shared open succeeds, something else has the claim: a session, the browser of a closed
    /// one that is still ending, or something without a name, for which no call may wait without an
    /// end.
    /// </para>
    /// <para>
    /// An open session is refused for and not waited for, because when it closes is somebody's
    /// choice. Nothing stops new sessions from opening meanwhile, so a reinstall can be kept
    /// waiting. All sessions are listed, whatever their browser, because the claim does not know
    /// about browsers. A close frees the claim, so that is what the refusal asks for.
    /// </para>
    /// </remarks>
    /// <param name="denial">What the kernel said.</param>
    /// <param name="detail">Windows' own message, for a claim that could not be opened.</param>
    /// <returns>
    /// The whole refusal, or what to wait for, or neither when what holds the claim has no name.
    /// </returns>
    private async Task<(string? Refusal, BrowsersHeldBy? WaitsFor)> WhoHoldsTheRootAsync(MaintenanceDenial denial, string detail)
    {
        var root = _environment.Paths.BrowsersDirectory;

        if (denial is MaintenanceDenial.Unreachable)
        {
            return (SessionErrors.TheBrowsersRootCouldNotBeClaimed(SessionToolSurface.ReinstallBrowser, root, detail), null);
        }

        // Let go at once: it is asked and not used.
        var shared = await MaintenanceLock.TakeSharedAsync(root).ConfigureAwait(false);
        var noReinstall = shared.Lock is not null;

        shared.Lock?.Dispose();

        if (!noReinstall)
        {
            return (null, await MaintenanceLock.IsHeldByAReinstallAsync(root).ConfigureAwait(false) ? BrowsersHeldBy.AReinstall : null);
        }

        var claimants = await LiveSessionsAsync().ConfigureAwait(false);

        if (claimants.Count is not 0)
        {
            return (
                $"{SessionToolSurface.ReinstallBrowser} was not run: it needs this machine's browsers root to itself, and {claimants.Count.ToString(CultureInfo.InvariantCulture)} session(s) are holding it:\n"
                + Listing(claimants)
                + "\nNothing was changed and nothing was terminated. "
                + "A session of either browser holds these installs until its browser is closed. "
                + $"Call {SessionToolSurface.Close} on each of them: it keeps the session, and {SessionToolSurface.Resume} opens it again afterwards. One that another conversation is driving can be closed only there, or by the person. Then call {SessionToolSurface.ReinstallBrowser} again. "
                + "There is no force option, because it would end browsers other agents are driving.",
                null);
        }

        // Closed, and it gives its claim up as soon as its browser has ended.
        return (null, _live.Values.Any(static session => session.BrowsersClaim.IsHeld) ? BrowsersHeldBy.AClosingBrowser : null);
    }

    /// <summary>Every session that is open on this machine, as lines a refusal can name.</summary>
    /// <remarks>
    /// From two sources: the sessions of this process are known, and those of another BrowserAI are
    /// found through the index. The list explains a refusal and decides nothing, so a session it
    /// cannot see costs the refusal a line and no more.
    /// </remarks>
    /// <returns>
    /// One line for each open session, whatever its browser, by the path of its folder. A closed one
    /// whose browser is still ending is left out, because that ends by itself and a reinstall waits
    /// for it.
    /// </returns>
    private async Task<List<string>> LiveSessionsAsync()
    {
        var open = new List<(string Folder, string Line)>();

        foreach (var session in _live.Values)
        {
            // A closed session has given its claim up, or does so when its browser has ended, and
            // closing it once more would not help.
            if (session.BrowsersClaim.IsHeld && session.Closed is null)
            {
                open.Add((session.Location.FullPath, $"  {session.Location.FullPath} -- open in this BrowserAI (browser '{session.Lock.Record.Browser}')"));
            }
        }

        foreach (var entry in await _index.FollowAsync().ConfigureAwait(false))
        {
            if (entry.Session is not { } session || entry.Record is not { } record)
            {
                continue;
            }

            if (_live.ContainsKey(session.Key))
            {
                continue;
            }

            // The guard and not the record's pid: the record says who took the folder, and not
            // whether anybody still has it. The kernel answers that without a handle on a process,
            // whose pid may have been reused.
            if (SessionLock.ProbeLiveness(session).State is SessionLiveness.Held)
            {
                open.Add((session.FullPath, $"  {session.FullPath} -- held by another process since {Stamp(record.LastUsed)}"));
            }
        }

        return [.. open.OrderBy(static session => session.Folder, SessionPath.ByFolder).Select(static session => session.Line)];
    }

    /// <summary>
    /// Waits until no reinstall holds this machine's browsers, and then makes the call from its
    /// start.
    /// </summary>
    /// <remarks>
    /// It asks by taking the shared claim, which is what a session needs anyway, and lets it go
    /// again, because the call takes it itself. A call that meets the next reinstall then waits for
    /// that one.
    /// </remarks>
    /// <param name="call">The call.</param>
    /// <param name="tool">Its tool.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="again">The call, from its start.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The call's own answer, or why it was not made.</returns>
    public async Task<ToolOutcome> OnceTheReinstallIsOverAsync(CallInHand call, string tool, JsonObject? arguments, Func<Task<ToolOutcome>> again, CancellationToken cancellationToken)
    {
        var logged = false;
        long? unknownSince = null;

        try
        {
            do
            {
                var shared = await MaintenanceLock.TakeSharedAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false);
                var isOver = shared.Lock is not null;

                shared.Lock?.Dispose();

                if (isOver)
                {
                    call.WaitsFor(null);
                    return await again().ConfigureAwait(false);
                }

                if (shared.Denial is MaintenanceDenial.Unreachable)
                {
                    return await TheRootCouldNotBeOpenedAsync(tool, arguments, shared.Detail).ConfigureAwait(false);
                }

                if (await MaintenanceLock.IsHeldByAReinstallAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false))
                {
                    unknownSince = null;
                    call.WaitsFor(SessionErrors.WaitsForTheBrowsers(tool, BrowsersHeldBy.AReinstall, await HowFarItIsAsync(BrowsersHeldBy.AReinstall).ConfigureAwait(false)));

                    if (!logged)
                    {
                        var what = await WhatHoldsThemAsync(BrowsersHeldBy.AReinstall).ConfigureAwait(false);

                        logged = true;
                        SessionToolLog.WaitsForTheBrowsers(_logger, tool, what);
                    }
                }
                else
                {
                    // Some other program, for as long as a reinstall gives one; or a reinstall in the
                    // moment it begins or ends, which the next look tells.
                    call.WaitsFor(null);
                    unknownSince ??= _environment.Clock.GetTimestamp();

                    if (_environment.Clock.GetElapsedTime(unknownSince.Value) >= SessionTimes.BrowserCloseCap)
                    {
                        return await claims.RefuseAsync(tool, arguments, SessionErrors.TheBrowsersClaimIsHeldByAStranger(tool, _environment.Paths.BrowsersDirectory)).ConfigureAwait(false);
                    }
                }
            }
            while (await StillThereAfterAMomentAsync(call, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            call.WaitsFor(null);
        }

        return await claims.RefuseAsync(tool, arguments, SessionErrors.TheClientWentWhileTheCallWaited(tool)).ConfigureAwait(false);
    }

    /// <summary>
    /// The refusal for a tool that needs this machine's browsers folder and cannot open its claim.
    /// </summary>
    /// <remarks>
    /// For what does not end by itself, such as no access, a full volume or a path that is too
    /// long. A sharing violation is another holder, and that is waited for.
    /// </remarks>
    /// <param name="tool">The tool being refused.</param>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="detail">Windows' own message.</param>
    public Task<ToolOutcome> TheRootCouldNotBeOpenedAsync(string tool, JsonObject? arguments, string detail) =>
        claims.RefuseAsync(tool, arguments, SessionErrors.TheBrowsersRootCouldNotBeClaimed(tool, _environment.Paths.BrowsersDirectory, detail));

    /// <summary>
    /// Waits until the next look at what a call waits for, and says whether its client is still
    /// there.
    /// </summary>
    private async Task<bool> StillThereAfterAMomentAsync(CallInHand call, CancellationToken cancellationToken)
    {
        _ = await Task.WhenAny(Task.Delay(SessionTimes.ProvisioningPoll, _environment.Clock, cancellationToken), call.Connection.Gone).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return call.Connection.IsOpen;
    }

    /// <summary>
    /// How far the reinstall is that a call waits for, or <c>null</c> for anything else, which is
    /// not measured.
    /// </summary>
    private async Task<MaintenanceProgress?> HowFarItIsAsync(BrowsersHeldBy by) =>
        by is BrowsersHeldBy.AReinstall ? await MaintenanceLock.ProgressOfAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false) : null;

    /// <summary>What a call waits for, as half a sentence for the log.</summary>
    private async Task<string> WhatHoldsThemAsync(BrowsersHeldBy by) => by switch
    {
        BrowsersHeldBy.AReinstall => $"a reinstall holds them, and their claim says: {await MaintenanceLock.DescribeAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false)}",
        BrowsersHeldBy.AnInstall => "a download is running",
        _ => "the browser of a closed session is still ending",
    };
}
