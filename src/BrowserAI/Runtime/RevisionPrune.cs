// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>What one prune pass did, and what it deliberately did not do.</summary>
/// <param name="Removed">The superseded directories that are gone, absolute.</param>
/// <param name="ReclaimedBytes">
/// What the pass actually freed, measured before and after, not assumed --
/// a tree that half deleted contributes what it gave up.
/// </param>
/// <param name="Retained">
/// Every superseded directory that is still there, one line each, <b>with the
/// reason</b>. Never silent: a revision left behind because a browser is running
/// out of it is the ordinary case, and one left behind because a file would not
/// delete is a disk nobody is going to reclaim by waiting.
/// </param>
internal sealed record PruneReport(IReadOnlyList<string> Removed, long ReclaimedBytes, IReadOnlyList<string> Retained);

/// <summary>
/// Deletes browser revisions older than the ones the shipped manifest names -- the
/// obligation that turning Playwright's own garbage collection off created.
/// </summary>
/// <remarks>
/// <para>
/// <b>This exists because of one environment variable.</b> The child is launched
/// with <c>PLAYWRIGHT_SKIP_BROWSER_GC=1</c>
/// ([kb](../../../internals/kb/playwright/provisioning-and-timings.md#first-run-provisioning)),
/// because upstream's stale-browser sweep
/// deletes any registry directory not referenced from <c>.links</c> and the blast
/// radius of that is <i>our own Chromium</i>. Turning it off is right and it hands
/// us the job it was doing: without this, every <c>browsers.json</c> bump strands
/// <b>685.48 MiB</b> per machine, forever, and nothing anywhere says so.
/// <i>Re-measured 2026-12-21 at chromium 1259 (previously <b>454.15 MiB</b> at
/// rev 1254); re-measured 2026-11-17 at chromium 1254 (previously <b>440.61 MiB</b> at
/// rev 1247); re-measured 2026-09-16 at chromium 1244 (previously <b>430.48 MiB</b> at
/// rev 1237).</i>
/// </para>
/// <para>
/// <b>Superseded means the resolved manifest no longer names it, and nothing
/// looser.</b> A directory is a candidate only when its name begins with a prefix
/// upstream itself would recognise
/// (<see cref="BrowserRevision.DirectoryPrefix"/>) and its revision is not the one
/// the manifest currently carries. Anything else in the browsers root --
/// <c>.links</c>, a directory a future upstream invents, something a person put
/// there -- is left alone. <b>The rule is deliberately not "delete what I do not
/// recognise"</b>: this code runs unattended against a directory under the user's
/// <c>%LocalAppData%</c>, so an unrecognised name is a reason to stop and not
/// a reason to act.
/// </para>
/// <para>
/// ⚠️ <b>Superseded means OLDER, and never one the installed BrowserAI names --
/// corrected 2026-12-21 with the maintainer's 218 a</b>, in his words verbatim:
/// <i>"218 *"</i> <i>(previously "its revision is not the one the manifest currently
/// carries", so a newer revision and the installed BrowserAI's own went as well)</i>.
/// The browsers root is shared by every BrowserAI of the user, each naming the
/// revisions of its own payload, so a revision that is not this build's may be
/// another's: a revision is a candidate only when its number is lower than the one
/// this build's manifest names for the same prefix, and a candidate the installed
/// BrowserAI's manifest names is kept and said to be kept
/// (<see cref="InstalledRevisions"/>). A newer revision, and a name whose revision
/// is not a number, are left alone like <c>.links</c>. While the installed one's
/// manifest cannot be read, the pass prunes nothing.
/// </para>
/// <para>
/// ⚠️ <b>Two moments since 2026-12-21: after a successful provision, and once at every
/// start of the background</b> (<see cref="AtStartAsync"/>). Until that day only the
/// first, defended at its call site as <i>"the one moment the answer can have
/// changed"</i>. It is the moment a revision becomes superseded, and not the only one
/// at which it can be removed: a pass that met a browser running out of an old
/// revision, or an install in flight, left it for a later pass that came only with the
/// next download, and a revision that arrived without this build downloading it, put
/// there by another BrowserAI or by the repository's own payload build, never started
/// a pass at all. The start pass is the later pass the retained line of a revision in
/// use always promised. It is made after the stray sweep, so a browser the sweep ended
/// no longer holds its revision, and each candidate is one item of the file-system
/// thread, so a start that meets many old trees leaves that thread to the sessions'
/// own work between two of them.
/// </para>
/// <para>
/// <b>Two independent guards stand between a pass and a browser somebody is
/// driving.</b> First, the machine-wide provisioning mutex for <i>every</i> family
/// is held for the whole pass, at a zero timeout -- so a pass either proves that no
/// install is in flight anywhere on this machine or does nothing at all. Second,
/// the machine's process list is read once and a candidate holding a live process
/// is retained and named, which is the shape
/// <c>browserai_reinstall_browser</c> already refuses with. Neither guard is
/// sufficient alone: the mutex says nothing about a browser launched an hour ago,
/// and the process list says nothing about an extraction that has not written its
/// first file yet.
/// </para>
/// <para>
/// <b>Pruning is never allowed to fail a provision.</b> The caller has just
/// downloaded 203.8 MB successfully; a disk that would not give up an old tree is
/// a log line and a retained row, never an error handed to a model that asked for
/// a browser.
/// </para>
/// <para>
/// ⚠️ <b>The census is asked once per candidate, immediately before that
/// candidate is deleted -- corrected 2026-08-18 (previously once for the whole
/// pass, defended as "the answer cannot become more true by being asked
/// again").</b> It cannot become more true; it can become <i>fresher</i>, and
/// that is the whole of what stands between this delete and a browser somebody
/// launched a moment ago. A pass that measures, deletes and re-measures a 200 MB
/// tree is seconds long, and every candidate after the first was being judged on
/// a snapshot taken before all of it.
/// </para>
/// <para>
/// <b>And the sweep's held handle is deliberately NOT adopted here, because on
/// this path there is nothing to hold.</b>
/// <see cref="BrowserProcesses.ScanFor"/> keeps an open handle on every process
/// it found, and that handle is what stops Windows recycling a pid between
/// deciding to terminate it and terminating it -- race R2.
/// <see cref="BrowserProcesses.RunningFrom"/> closes its handles, which looks
/// like the same defect and is not: this pass never terminates anything, and its
/// destructive act is taken on the <b>empty</b> set. A revision is deleted
/// precisely when no process was found running from it, so there is no handle in
/// existence to carry across the delete. A held census would make the
/// <i>retain</i> path marginally more accurate about which pids it names -- and
/// retaining is the direction that is already safe.
/// </para>
/// <para>
/// <b>What is left is a real window and it is named, not papered over.</b>
/// Nothing on the launch path takes the provisioning mutex --
/// <c>ChildLaunch.CreateAsync</c> and <c>JobLauncher.Start</c> take no mutex at all --
/// so a launch out of a superseded revision between this census and this delete
/// is unguarded, and no census can see a process that does not exist yet. The
/// second-best thing is available and is done: when a delete leaves survivors,
/// the census is re-asked and the report says whether those survivors are a stuck
/// file or a live browser whose tree has just been gutted. See
/// [the adversarial review](../../../internals/reviews/2026-08-18-adversarial-processes.md),
/// finding 3, and the hazard row it opened.
/// </para>
/// </remarks>
internal static class RevisionPrune
{
    /// <summary>
    /// The pass a background makes once as it starts, after its stray sweep, over the
    /// browsers root it serves from.
    /// </summary>
    /// <param name="browsersDirectory">The browsers root, absolute.</param>
    /// <param name="payload">This build's payload, whose manifest says what <i>current</i> means.</param>
    /// <param name="installRoot">
    /// Where the installed BrowserAI is, whose manifest names what is kept:
    /// <c>Hosting.StandardLocation.InstallRoot</c> in production, a scratch folder in the suite.
    /// </param>
    /// <param name="logger">Where the pass reports.</param>
    /// <returns>What it did, or <see langword="null"/> when it failed before it could say.</returns>
    /// <remarks>
    /// <b>It never throws.</b> A manifest this build cannot read, a root that will not
    /// list and anything else a pass meets is a log line, <see cref="PruneLog.StartPassFailed"/>
    /// or the pass's own, and never a reason for a background not to serve.
    /// </remarks>
    public static async Task<PruneReport?> AtStartAsync(string browsersDirectory, PayloadLayout payload, string installRoot, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        try
        {
            ArgumentNullException.ThrowIfNull(payload);

            var manifest = await BrowsersManifest.ReadAsync(payload).ConfigureAwait(false);
            var installed = await InstalledRevisions.ReadAsync(installRoot).ConfigureAwait(false);

            var report = await RunAsync(browsersDirectory, manifest, installed, logger).ConfigureAwait(false);

            // One line for every start, so a log says the pass was made even when it
            // removed nothing, which a pass that removed nothing does not otherwise say.
            PruneLog.StartPassIsOver(logger, report.Removed.Count, browsersDirectory, report.Retained.Count);

            return report;
        }
#pragma warning disable CA1031 // Reclaiming disk is never urgent and never worth a background that does not serve; every failure shape means the same thing here.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PruneLog.StartPassFailed(logger, failure);
            return null;
        }
    }

    /// <summary>Runs one pass over a browsers root.</summary>
    /// <param name="browsersDirectory">The browsers root, absolute.</param>
    /// <param name="manifest">The resolved payload's manifest -- what <i>current</i> means.</param>
    /// <param name="installed">
    /// What the installed BrowserAI names, which the pass keeps, or
    /// <see cref="InstalledRevisions.None"/> for a root no installed BrowserAI serves from.
    /// </param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="familyAlreadyHeld">
    /// The family whose provisioning mutex the calling install already holds, so the
    /// pass does not wait on itself. <see langword="null"/> when the caller holds
    /// none, which is how the start pass and the suite drive it (<i>corrected
    /// 2026-12-21, previously "the suite and any future maintenance caller"</i>).
    /// </param>
    /// <param name="census">
    /// How the pass asks what is running out of a directory.
    /// <see langword="null"/> is <see cref="BrowserProcesses.RunningFrom"/>, which
    /// is the only thing production uses.
    /// <para>
    /// <b>It is a parameter because the property this pass has to hold is an
    /// <i>order</i>, and no end state can show an order.</b> The census is asked
    /// once per candidate, immediately before that candidate is deleted, and
    /// not once for the whole pass -- and a test can only tell those two apart by
    /// answering differently on the second question. This is not a seam on a hot
    /// path: <see cref="RunAsync"/> runs once per successful provision and once per
    /// start of a background (<i>corrected 2026-12-21, previously "once per successful
    /// provision"</i>), and the only other injectable in this area,
    /// <c>BrowserProvisioner.PruneRevisions</c>, exists for the same reason.
    /// </para>
    /// </param>
    /// <returns>What it did.</returns>
    /// <remarks>
    /// <b>Asynchronous since 2026-10-11</b>, the maintainer's decision 54: each family's
    /// mutex is held by a thread of its own (<see cref="MachineMutex.HoldAsync"/>), so the
    /// pass awaits it. <i>Previously <c>Run</c>, which took and released them on its own
    /// thread.</i>
    /// </remarks>
    public static async Task<PruneReport> RunAsync(
        string browsersDirectory,
        BrowsersManifest manifest,
        InstalledRevisions installed,
        ILogger logger,
        string? familyAlreadyHeld = null,
        Func<string, IReadOnlyList<RunningImage>>? census = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(browsersDirectory);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(logger);

        if (!Directory.Exists(browsersDirectory))
        {
            return new PruneReport([], 0, []);
        }

        if (installed.Unreadable is { } unknown)
        {
            // 218 a: a BrowserAI whose needs cannot be read may need any revision here.
            PruneLog.InstalledNeedsAreUnknown(logger, unknown);

            return new PruneReport([], 0, [$"Nothing was pruned: {unknown}."]);
        }

        var created = new List<MachineMutex>();
        var held = new List<MutexHold>();

        try
        {
            foreach (var family in ProvisionedBrowsers.Families)
            {
                if (string.Equals(family, familyAlreadyHeld, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var mutex = MachineMutex.Create(BrowserProvisioner.MutexNameFor(browsersDirectory, family));
                created.Add(mutex);

                // Zero timeout, exactly as the install path uses it. A pass that
                // waited would wait for the length of somebody else's 203.8 MB
                // download to do work that is never urgent.
                var hold = await mutex.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

                if (!hold.Held)
                {
                    PruneLog.AnInstallIsInFlight(logger, family);

                    // "Or this one" since 2026-12-21: the start pass shares its process
                    // with the provisioner, whose install holds the mutex on a thread of
                    // its own, which this hold cannot take either.
                    return new PruneReport(
                        [],
                        0,
                        [$"Nothing was pruned: another BrowserAI process, or this one, is provisioning {family} into '{browsersDirectory}', so no directory there can be proven idle."]);
                }

                held.Add(hold);
            }

            // The sweep lists, weighs and deletes, all of it on the file-system thread (80 b),
            // one candidate to an item since 2026-12-21.
            return await SweepAsync(browsersDirectory, manifest, installed, logger, census ?? BrowserProcesses.RunningFrom).ConfigureAwait(false);
        }
        finally
        {
            foreach (var hold in held)
            {
                await hold.DisposeAsync().ConfigureAwait(false);
            }

            foreach (var mutex in created)
            {
                mutex.Dispose();
            }
        }
    }

    private static async Task<PruneReport> SweepAsync(
        string browsersDirectory,
        BrowsersManifest manifest,
        InstalledRevisions installed,
        ILogger logger,
        Func<string, IReadOnlyList<RunningImage>> census)
    {
        var entries = manifest.Entries;

        var removed = new List<string>();
        var retained = new List<string>();
        var reclaimed = 0L;

        foreach (var candidate in await FileSystemThread.RunAsync(() => Subdirectories(browsersDirectory)).ConfigureAwait(false))
        {
            var name = Path.GetFileName(candidate);

            if (StandingOf(name, entries) is not Standing.Older)
            {
                // The revision this build wants, which is the whole point of the pass; one
                // newer than it, which another BrowserAI wants (218 a); or not a browser
                // directory at all. `.links` is here, and so is anything upstream or a
                // person adds later.
                continue;
            }

            if (installed.DirectoryNames.Contains(name))
            {
                // 218 a: older than this build's, and the installed BrowserAI's own.
                PruneLog.InstalledUsesIt(logger, name, installed.Root ?? string.Empty);
                retained.Add($"'{candidate}' is superseded and was left alone: the BrowserAI installed in '{installed.Root}' uses it.");
                continue;
            }

            var outcome = await FileSystemThread.RunAsync(() => RemoveOne(candidate, name, logger, census)).ConfigureAwait(false);

            reclaimed += outcome.Reclaimed;

            if (outcome.Retained is { } reason)
            {
                retained.Add(reason);
            }
            else
            {
                removed.Add(candidate);
            }
        }

        if (removed.Count is not 0)
        {
            PruneLog.PassReclaimed(logger, removed.Count, reclaimed, browsersDirectory);
        }

        return new PruneReport(removed, reclaimed, retained);
    }

    /// <summary>What a directory in the browsers root is to a pass.</summary>
    private enum Standing
    {
        /// <summary>No browser the manifest names owns it, or its revision is not a number.</summary>
        NotABrowserRevision,

        /// <summary>The revision the manifest names.</summary>
        Current,

        /// <summary>A revision newer than the one the manifest names, which another BrowserAI wants.</summary>
        Newer,

        /// <summary>A revision older than the one the manifest names: superseded.</summary>
        Older,
    }

    /// <summary>
    /// Where a directory stands against this build's manifest, by the prefix upstream
    /// gives each browser and the number after it.
    /// </summary>
    /// <param name="name">The directory's leaf name.</param>
    /// <param name="entries">The manifest's entries.</param>
    /// <returns>Its standing.</returns>
    /// <remarks>
    /// The longest prefix owns a name, so a browser whose name begins another's cannot
    /// claim the other's directories; the prefixes upstream writes cannot overlap today
    /// (<see cref="BrowserRevision.DirectoryPrefix"/>), and the rule costs nothing the day
    /// one does. Revisions are compared as numbers, which is how upstream counts them, and
    /// a name whose revision does not read as one is not a revision this pass knows.
    /// </remarks>
    private static Standing StandingOf(string name, IReadOnlyList<BrowserRevision> entries)
    {
        BrowserRevision? owner = null;

        foreach (var entry in entries)
        {
            if (name.StartsWith(entry.DirectoryPrefix, StringComparison.OrdinalIgnoreCase)
                && (owner is null || entry.DirectoryPrefix.Length > owner.DirectoryPrefix.Length))
            {
                owner = entry;
            }
        }

        if (owner is null)
        {
            return Standing.NotABrowserRevision;
        }

        if (string.Equals(name, owner.DirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            return Standing.Current;
        }

        if (!int.TryParse(name.AsSpan(owner.DirectoryPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            || !int.TryParse(owner.Revision, NumberStyles.None, CultureInfo.InvariantCulture, out var currentRevision))
        {
            return Standing.NotABrowserRevision;
        }

        return revision < currentRevision ? Standing.Older
            : revision > currentRevision ? Standing.Newer
            : Standing.Current;
    }

    /// <summary>What one candidate's item did: what it freed, and why it stayed if it did.</summary>
    /// <param name="Reclaimed">The bytes it gave up, measured.</param>
    /// <param name="Retained">The reason it is still there, or <see langword="null"/> when it went.</param>
    private sealed record Outcome(long Reclaimed, string? Retained);

    /// <summary>
    /// Asks the census about one candidate and deletes it when nothing runs out of it,
    /// as one item of the file-system thread.
    /// </summary>
    /// <param name="candidate">The candidate, absolute.</param>
    /// <param name="name">Its leaf name.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="census">How the pass asks what is running out of a directory.</param>
    /// <returns>What it did.</returns>
    private static Outcome RemoveOne(string candidate, string name, ILogger logger, Func<string, IReadOnlyList<RunningImage>> census)
    {
        // ⚠️ Corrected 2026-08-18 (previously ONE enumeration for the whole
        // pass, defended as "the answer cannot become more true by being
        // asked again"). It can: it can become FRESHER, and freshness is the
        // only thing standing between this delete and a browser somebody
        // launched while the pass was working through an earlier candidate.
        // A pass that measures, deletes and re-measures a 200 MB tree is not
        // instantaneous, and every candidate after the first was being
        // judged on a census taken before all of that.
        if (Live(candidate, logger, census) is not { } holders)
        {
            return new Outcome(
                0,
                $"'{candidate}' is superseded and was left alone: the machine's process list could not be read, so it could not be shown to be idle.");
        }

        if (holders.Count is not 0)
        {
            var pids = string.Join(", ", holders.Select(holder => holder.ProcessId.ToString(CultureInfo.InvariantCulture)));

            PruneLog.RevisionIsInUse(logger, name, pids);
            return new Outcome(0, $"'{candidate}' is superseded but {holders.Count} process(es) are running out of it (pid {pids}), so it was left alone.");
        }

        var before = SizeOf(candidate);
        var failures = new List<string>();

        TreeDelete.RemoveHere(candidate, failures);

        var reclaimed = Math.Max(0, before - SizeOf(candidate));

        if (Directory.Exists(candidate))
        {
            PruneLog.RevisionWouldNotGo(logger, name, failures.Count);

            return new Outcome(
                reclaimed,
                $"'{candidate}' is superseded and would not fully delete; {failures.Count} node(s) survived:{Environment.NewLine}"
                + string.Join(Environment.NewLine, failures)
                + Diagnose(candidate, name, logger, census));
        }

        PruneLog.RevisionPruned(logger, name, before);
        return new Outcome(reclaimed, null);
    }

    /// <summary>
    /// Every process running out of one directory, or <see langword="null"/>
    /// when the machine's process list could not be read at all.
    /// </summary>
    /// <remarks>
    /// <b>A census that failed is not the same as a census that found nothing</b>,
    /// and the difference decides whether anything is deleted: an empty list from a
    /// failed enumeration would make every superseded tree look idle. Returning
    /// <see langword="null"/> is what keeps those two answers apart, and the pass
    /// prunes nothing on it.
    /// </remarks>
    private static IReadOnlyList<RunningImage>? Live(string directory, ILogger logger, Func<string, IReadOnlyList<RunningImage>> census)
    {
        try
        {
            return census(directory);
        }
#pragma warning disable CA1031 // Any failure to read the process list means the same thing here: idleness cannot be proven, so nothing may be deleted.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PruneLog.CensusFailed(logger, directory, failure);
            return null;
        }
    }

    /// <summary>
    /// Whether a tree that would not fully delete is a stuck file or a browser
    /// running out of it -- asked <b>after</b> the delete, because those two
    /// produce the same failure list and want opposite responses.
    /// </summary>
    /// <remarks>
    /// <b>The plain report reads as a virus scanner, and that is the wrong
    /// diagnosis for the only case that is damage.</b> A running browser's
    /// <c>.exe</c> and <c>.dll</c> images are refused by the image section while
    /// everything it opens lazily -- its <c>.pak</c> files, its ICU data -- has
    /// already gone, so a partially-deleted revision with a live process in it is
    /// a browser that will fail on its next resource load. The unremarkable case
    /// (a scanner, an editor, a handle a crashed run leaked) leaves the same
    /// list. One extra census is what tells them apart, and it costs nothing:
    /// this path is already the slow one.
    /// </remarks>
    private static string Diagnose(string candidate, string name, ILogger logger, Func<string, IReadOnlyList<RunningImage>> census)
    {
        if (Live(candidate, logger, census) is not { Count: > 0 } holders)
        {
            return string.Empty;
        }

        var pids = string.Join(", ", holders.Select(holder => holder.ProcessId.ToString(CultureInfo.InvariantCulture)));

        PruneLog.RevisionIsInUse(logger, name, pids);

        return Environment.NewLine
            + $"⚠️ {holders.Count.ToString(CultureInfo.InvariantCulture)} process(es) are running out of '{candidate}' RIGHT NOW (pid {pids}), "
            + "so those survivors are a live browser, not a stuck file -- and the parts of that tree which did delete are gone from underneath it. "
            + "It was idle when this pass checked and is not now. Expect that browser to fail on its next resource load; close it and run the prune again.";
    }

    private static IReadOnlyList<string> Subdirectories(string browsersDirectory)
    {
        try
        {
            return FileSystemThread.Here.Directories(browsersDirectory);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static long SizeOf(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                ? FileSystemThread.Here.Files(directory, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length)
                : 0;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}

/// <summary>Source-generated log messages for pruning.</summary>
/// <remarks>Event ids start at 80, after <see cref="ProvisioningLog"/>'s 60s.</remarks>
internal static partial class PruneLog
{
    /// <summary>A superseded revision was deleted.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="directoryName">The revision directory's leaf name.</param>
    /// <param name="bytes">What it was holding.</param>
    [LoggerMessage(
        EventId = 80,
        Level = LogLevel.Information,
        Message = "Pruned superseded browser revision {DirectoryName}, reclaiming {Bytes} bytes. Playwright's own stale-browser GC is disabled by BrowserAI, so this is BrowserAI's job.")]
    public static partial void RevisionPruned(ILogger logger, string directoryName, long bytes);

    /// <summary>A superseded revision has a live process in it and was left alone.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="directoryName">The revision directory's leaf name.</param>
    /// <param name="processIds">The pids running out of it.</param>
    [LoggerMessage(
        EventId = 81,
        Level = LogLevel.Information,
        Message = "Browser revision {DirectoryName} is superseded but pid(s) {ProcessIds} are running out of it, so it was not pruned. It will be reclaimed by a later pass once they exit.")]
    public static partial void RevisionIsInUse(ILogger logger, string directoryName, string processIds);

    /// <summary>A superseded revision would not fully delete.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="directoryName">The revision directory's leaf name.</param>
    /// <param name="survivors">How many nodes stayed.</param>
    [LoggerMessage(
        EventId = 82,
        Level = LogLevel.Warning,
        Message = "Superseded browser revision {DirectoryName} would not fully delete; {Survivors} node(s) survived and the disk they hold will not be reclaimed by waiting.")]
    public static partial void RevisionWouldNotGo(ILogger logger, string directoryName, int survivors);

    /// <summary>What the pass reclaimed in total.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="count">How many revisions went.</param>
    /// <param name="bytes">How much disk came back.</param>
    /// <param name="root">The browsers root.</param>
    [LoggerMessage(
        EventId = 83,
        Level = LogLevel.Information,
        Message = "Pruned {Count} superseded browser revision(s) from {Root}, reclaiming {Bytes} bytes.")]
    public static partial void PassReclaimed(ILogger logger, int count, long bytes, string root);

    /// <summary>A provision is in flight, here or in another process, so nothing was pruned.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="family">The family being installed.</param>
    /// <remarks>
    /// <i>Corrected 2026-12-21 (previously "Another BrowserAI process is provisioning
    /// {Family}, so no superseded revision was pruned this pass. Pruning is never urgent and
    /// the next successful provision will do it."), with the start pass, which shares its
    /// process with the provisioner and is a later pass of its own.</i>
    /// </remarks>
    [LoggerMessage(
        EventId = 84,
        Level = LogLevel.Debug,
        Message = "Another BrowserAI process, or this one, is provisioning {Family}, so no superseded revision was pruned this pass. Pruning is never urgent: the next start of the background, or the next successful provision, will do it.")]
    public static partial void AnInstallIsInFlight(ILogger logger, string family);

    /// <summary>The process census failed, so nothing may be deleted.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="root">The browsers root.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 85,
        Level = LogLevel.Warning,
        Message = "Could not read the machine's process list, so nothing under {Root} can be shown to be idle and no superseded browser revision was pruned.")]
    public static partial void CensusFailed(ILogger logger, string root, Exception failure);

    /// <summary>A prune pass threw, and the provision it followed is unaffected.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 86,
        Level = LogLevel.Warning,
        Message = "Pruning superseded browser revisions failed. The browser that was just provisioned is installed and usable; only the disk an old revision holds was not reclaimed.")]
    public static partial void PassFailed(ILogger logger, Exception failure);

    /// <summary>A superseded revision is the installed BrowserAI's own and was left alone.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="directoryName">The revision directory's leaf name.</param>
    /// <param name="installRoot">Where the installed BrowserAI is.</param>
    /// <remarks>Added 2026-12-21 with the maintainer's 218 a.</remarks>
    [LoggerMessage(
        EventId = 87,
        Level = LogLevel.Information,
        Message = "Browser revision {DirectoryName} is older than this build's, and the BrowserAI installed in {InstallRoot} uses it, so it was not pruned.")]
    public static partial void InstalledUsesIt(ILogger logger, string directoryName, string installRoot);

    /// <summary>What the installed BrowserAI needs could not be read, so nothing was pruned.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="reason">Why, as <see cref="InstalledRevisions.Unreadable"/> words it.</param>
    /// <remarks>Added 2026-12-21 with the maintainer's 218 a.</remarks>
    [LoggerMessage(
        EventId = 88,
        Level = LogLevel.Warning,
        Message = "No superseded browser revision was pruned: {Reason}.")]
    public static partial void InstalledNeedsAreUnknown(ILogger logger, string reason);

    /// <summary>The pass a background makes as it starts failed, and nothing else is affected.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="failure">Why.</param>
    /// <remarks>Added 2026-12-21 with the maintainer's 218 a.</remarks>
    [LoggerMessage(
        EventId = 89,
        Level = LogLevel.Warning,
        Message = "The prune a background makes as it starts failed. The background serves as before; only the disk an old revision holds was not reclaimed, and the next start of the background tries again.")]
    public static partial void StartPassFailed(ILogger logger, Exception failure);

    /// <summary>The pass a background makes as it starts is over.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="removed">How many revisions went.</param>
    /// <param name="root">The browsers root.</param>
    /// <param name="retained">How many superseded revisions stayed, each with its reason in the lines above.</param>
    /// <remarks>Added 2026-12-21 with the maintainer's 218 a.</remarks>
    [LoggerMessage(
        EventId = 90,
        Level = LogLevel.Information,
        Message = "The prune at this background's start is over: {Removed} superseded browser revision(s) removed from {Root}, {Retained} left with a reason.")]
    public static partial void StartPassIsOver(ILogger logger, int removed, string root, int retained);
}
