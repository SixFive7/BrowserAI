// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>What one prune pass did, and what it left.</summary>
/// <param name="Removed">The superseded directories that are gone, absolute.</param>
/// <param name="ReclaimedBytes">What the pass freed, measured before and after, so a tree that half deleted counts for what it gave up.</param>
/// <param name="Retained">Every superseded directory that is still there, one line each with the reason.</param>
internal sealed record PruneReport(IReadOnlyList<string> Removed, long ReclaimedBytes, IReadOnlyList<string> Retained);

/// <summary>Deletes browser revisions older than the ones the payload's manifest names.</summary>
/// <remarks>
/// <para>
/// BrowserAI has to do this because it turns Playwright's own garbage collection off (<c>PLAYWRIGHT_SKIP_BROWSER_GC=1</c>), which would delete
/// BrowserAI's browsers. Without it every Playwright update leaves some 700 MB behind.
/// </para>
/// <para>
/// A directory is a candidate only when its name starts with a prefix of a browser the manifest names, its revision is a lower number than the
/// manifest's, and the installed BrowserAI does not name it (<see cref="InstalledRevisions"/>). The browsers root is shared by every BrowserAI of the
/// user, so a newer revision may be another's. Any name it does not know is left alone, because this runs unattended in the user's profile.
/// </para>
/// <para>
/// A pass runs after a successful download and at every start of the background, after the stray sweep, so that a browser the sweep ended no longer
/// holds its revision. Its failure never fails the download or the start.
/// </para>
/// <para>
/// Two guards keep it off a browser that is in use, and neither is enough alone. The provisioning mutex of every family is held for the whole pass,
/// so no install is running; and right before each delete the process list is read for programs that run out of the directory. A browser launched
/// between that look and the delete is not seen, because a launch takes no mutex. When a delete leaves files behind, the list is read again to say
/// whether a browser is the reason.
/// </para>
/// </remarks>
internal static class RevisionPrune
{
    /// <summary>The pass a background makes once as it starts. It never throws: whatever fails is logged, and the background serves.</summary>
    /// <param name="browsersDirectory">The browsers root, absolute.</param>
    /// <param name="payload">This build's payload, whose manifest says which revisions are current.</param>
    /// <param name="installRoot">Where the installed BrowserAI is, whose manifest names what is kept: <c>Hosting.StandardLocation.InstallRoot</c> in production.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <returns>What it did, or <see langword="null"/> when it failed before it could say.</returns>
    public static async Task<PruneReport?> AtStartAsync(string browsersDirectory, PayloadLayout payload, string installRoot, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        try
        {
            ArgumentNullException.ThrowIfNull(payload);

            var manifest = await BrowsersManifest.ReadAsync(payload).ConfigureAwait(false);
            var installed = await InstalledRevisions.ReadAsync(installRoot).ConfigureAwait(false);

            var report = await RunAsync(browsersDirectory, manifest, installed, logger).ConfigureAwait(false);

            // One line for every start, so that the log also shows a pass that removed nothing.
            PruneLog.StartPassIsOver(logger, report.Removed.Count, browsersDirectory, report.Retained.Count);

            return report;
        }
#pragma warning disable CA1031 // Reclaiming disk is never worth a background that does not serve.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PruneLog.StartPassFailed(logger, failure);
            return null;
        }
    }

    /// <summary>Runs one pass over a browsers root.</summary>
    /// <param name="browsersDirectory">The browsers root, absolute.</param>
    /// <param name="manifest">The payload's manifest, which says which revisions are current.</param>
    /// <param name="installed">What the installed BrowserAI names, which the pass keeps, or <see cref="InstalledRevisions.None"/>.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="familyAlreadyHeld">The family whose provisioning mutex the calling install already holds, so that the pass does not refuse itself; otherwise <see langword="null"/>.</param>
    /// <param name="census">
    /// How the pass asks what runs out of a directory; <see langword="null"/> is <see cref="BrowserProcesses.RunningFrom"/>. A parameter so that a test can
    /// see that it is asked right before each delete and not once for the pass.
    /// </param>
    /// <returns>What it did.</returns>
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
            // A BrowserAI whose needs cannot be read may need any revision here.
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

                // Never waits: that could take as long as somebody else's download, for work that is never urgent.
                var hold = await mutex.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

                if (!hold.Held)
                {
                    PruneLog.AnInstallIsInFlight(logger, family);

                    // "Or this one": the provisioner of this same process holds the mutex on a thread of its own.
                    return new PruneReport(
                        [],
                        0,
                        [$"Nothing was pruned: another BrowserAI process, or this one, is provisioning {family} into '{browsersDirectory}', so no directory there can be proven idle."]);
                }

                held.Add(hold);
            }

            // Listing, weighing and deleting run on the file-system thread, one item for each candidate, so
            // that the sessions' own work gets its turn in between.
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
                // This build's revision, a newer one that another BrowserAI wants, or no browser directory at all,
                // such as `.links`.
                continue;
            }

            if (installed.DirectoryNames.Contains(name))
            {
                // Older than this build's, and the installed BrowserAI's own.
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

    /// <summary>Where a directory stands against this build's manifest, by the prefix upstream gives each browser and the number after it.</summary>
    /// <remarks>The longest prefix owns a name, so that a browser whose name begins another's cannot claim the other's directories.</remarks>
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

    /// <summary>Deletes one candidate when nothing runs out of it, as one item of the file-system thread.</summary>
    private static Outcome RemoveOne(string candidate, string name, ILogger logger, Func<string, IReadOnlyList<RunningImage>> census)
    {
        // Asked here and not once for the whole pass: deleting a browser takes seconds, and a session may
        // have started another one meanwhile.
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

        // A person or an agent can have put one there, and older versions let them.
        if (SessionLayout.HoldsASessionHere(candidate))
        {
            PruneLog.HoldsASession(logger, candidate);
            return new Outcome(0, $"'{candidate}' is superseded and was left alone: there is a BrowserAI session in it, or it could not be looked through.");
        }

        var before = SizeOf(candidate);
        var failures = new List<string>();

        if (!TreeDelete.RemoveMarkedHere(candidate, BrowsersManifest.InstallationCompleteMarker, failures))
        {
            PruneLog.RevisionWouldNotGo(logger, name, failures.Count);

            return new Outcome(
                0,
                $"'{candidate}' is superseded and was left as it was: the file that marks it complete goes first, and it would not go.{Environment.NewLine}"
                + string.Join(Environment.NewLine, failures));
        }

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

    /// <summary>Every process running out of one directory, or <see langword="null"/> when the process list could not be read.</summary>
    /// <remarks>Never an empty list for a failure: that would make every superseded browser look idle.</remarks>
    private static IReadOnlyList<RunningImage>? Live(string directory, ILogger logger, Func<string, IReadOnlyList<RunningImage>> census)
    {
        try
        {
            return census(directory);
        }
#pragma warning disable CA1031 // Idleness cannot be proven, so nothing may be deleted.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PruneLog.CensusFailed(logger, directory, failure);
            return null;
        }
    }

    /// <summary>Says, after a delete that left files behind, whether a browser running out of the directory is the reason.</summary>
    /// <remarks>
    /// A stuck file and a running browser leave the same list. Windows keeps a running browser's programs and libraries, and the data files it opens later
    /// are gone, so that browser will fail on its next resource load.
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
/// <remarks>Event ids start at 80, after those of <see cref="ProvisioningLog"/>.</remarks>
internal static partial class PruneLog
{
    [LoggerMessage(
        EventId = 80,
        Level = LogLevel.Information,
        Message = "Pruned superseded browser revision {DirectoryName}, reclaiming {Bytes} bytes. Playwright's own stale-browser GC is disabled by BrowserAI, so this is BrowserAI's job.")]
    public static partial void RevisionPruned(ILogger logger, string directoryName, long bytes);

    /// <summary>A superseded revision has a live process in it and was left alone.</summary>
    [LoggerMessage(
        EventId = 81,
        Level = LogLevel.Information,
        Message = "Browser revision {DirectoryName} is superseded but pid(s) {ProcessIds} are running out of it, so it was not pruned. It will be reclaimed by a later pass once they exit.")]
    public static partial void RevisionIsInUse(ILogger logger, string directoryName, string processIds);

    [LoggerMessage(
        EventId = 82,
        Level = LogLevel.Warning,
        Message = "Superseded browser revision {DirectoryName} would not fully delete; {Survivors} node(s) survived and the disk they hold will not be reclaimed by waiting.")]
    public static partial void RevisionWouldNotGo(ILogger logger, string directoryName, int survivors);

    /// <summary>What the pass reclaimed in total.</summary>
    [LoggerMessage(
        EventId = 83,
        Level = LogLevel.Information,
        Message = "Pruned {Count} superseded browser revision(s) from {Root}, reclaiming {Bytes} bytes.")]
    public static partial void PassReclaimed(ILogger logger, int count, long bytes, string root);

    /// <summary>An install is running, here or in another process, so nothing was pruned.</summary>
    [LoggerMessage(
        EventId = 84,
        Level = LogLevel.Debug,
        Message = "Another BrowserAI process, or this one, is provisioning {Family}, so no superseded revision was pruned this pass. Pruning is never urgent: the next start of the background, or the next successful provision, will do it.")]
    public static partial void AnInstallIsInFlight(ILogger logger, string family);

    /// <summary>The process list could not be read, so nothing may be deleted.</summary>
    [LoggerMessage(
        EventId = 85,
        Level = LogLevel.Warning,
        Message = "Could not read the machine's process list, so nothing under {Root} can be shown to be idle and no superseded browser revision was pruned.")]
    public static partial void CensusFailed(ILogger logger, string root, Exception failure);

    /// <summary>The pass after a download failed; the browser that was downloaded is not affected.</summary>
    [LoggerMessage(
        EventId = 86,
        Level = LogLevel.Warning,
        Message = "Pruning superseded browser revisions failed. The browser that was just provisioned is installed and usable; only the disk an old revision holds was not reclaimed.")]
    public static partial void PassFailed(ILogger logger, Exception failure);

    /// <summary>A superseded revision is the installed BrowserAI's own and was left alone.</summary>
    [LoggerMessage(
        EventId = 87,
        Level = LogLevel.Information,
        Message = "Browser revision {DirectoryName} is older than this build's, and the BrowserAI installed in {InstallRoot} uses it, so it was not pruned.")]
    public static partial void InstalledUsesIt(ILogger logger, string directoryName, string installRoot);

    /// <summary>What the installed BrowserAI needs could not be read, so nothing was pruned.</summary>
    [LoggerMessage(
        EventId = 88,
        Level = LogLevel.Warning,
        Message = "No superseded browser revision was pruned: {Reason}.")]
    public static partial void InstalledNeedsAreUnknown(ILogger logger, string reason);

    /// <summary>The pass a background makes as it starts failed; the background serves as before.</summary>
    [LoggerMessage(
        EventId = 89,
        Level = LogLevel.Warning,
        Message = "The prune a background makes as it starts failed. The background serves as before; only the disk an old revision holds was not reclaimed, and the next start of the background tries again.")]
    public static partial void StartPassFailed(ILogger logger, Exception failure);

    /// <summary>The pass a background makes as it starts is over.</summary>
    [LoggerMessage(
        EventId = 90,
        Level = LogLevel.Information,
        Message = "The prune at this background's start is over: {Removed} superseded browser revision(s) removed from {Root}, {Retained} left with a reason.")]
    public static partial void StartPassIsOver(ILogger logger, int removed, string root, int retained);

    /// <summary>A superseded revision has a session in it, which no prune may delete.</summary>
    [LoggerMessage(
        EventId = 91,
        Level = LogLevel.Information,
        Message = "{Directory} is superseded and was not pruned: there is a BrowserAI session in it, or it could not be looked through.")]
    public static partial void HoldsASession(ILogger logger, string directory);
}
