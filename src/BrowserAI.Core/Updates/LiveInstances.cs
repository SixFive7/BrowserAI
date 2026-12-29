// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>How a reclaim pass over the live-marker directory ended.</summary>
internal enum LiveMarkerReclaimOutcome
{
    /// <summary>It ran, and the counts say what it found.</summary>
    Ran,

    /// <summary>Another process holds the gate and is doing the same work, so nothing is missed.</summary>
    Skipped,

    /// <summary>The machine-wide gate could not be created, so nothing was touched.</summary>
    NoLock,

    /// <summary>The directory could not be read. Nothing was removed.</summary>
    Failed,
}

/// <summary>What one reclaim pass found and what it removed.</summary>
internal sealed record LiveMarkerReclaim
{
    /// <summary>How the pass ended.</summary>
    public required LiveMarkerReclaimOutcome Outcome { get; init; }

    /// <summary>Markers nobody held, and removed.</summary>
    public int Reclaimed { get; init; }

    /// <summary>Markers somebody holds, and left where they were.</summary>
    public int Held { get; init; }

    /// <summary>Markers this pass could not settle, left where they were: not to be opened for a reason other than sharing, or free and not to be deleted.</summary>
    public int Undetermined { get; init; }

    /// <summary>Whether the gate was found abandoned by a dead holder.</summary>
    public bool GateWasAbandoned { get; init; }

    /// <summary>
    /// The wait this pass asked the gate for, or <see langword="null"/> when it asked for none. It has
    /// to be zero: it is how a test sees that a skip did not wait first.
    /// </summary>
    public TimeSpan? GateWait { get; init; }

    /// <summary>The first reason anything was left alone, for the log line.</summary>
    public string? Why { get; init; }

    /// <summary>One line for the log.</summary>
    public string Summary =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"outcome={Outcome} reclaimed={Reclaimed} held={Held} undetermined={Undetermined} abandonedGate={GateWasAbandoned} why={Why ?? "-"}");
}

/// <summary>
/// The live-marker directory under one install root, and the one pass that removes the markers
/// whose holders have gone.
/// </summary>
/// <remarks>
/// Only builds older than the one background write these markers. Each held its file open for as
/// long as it ran, and one that crashed or was killed left the file behind. This build writes none.
/// </remarks>
internal static class LiveInstances
{
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;

    /// <summary>Whether a marker file is held, free, or neither answer.</summary>
    private enum MarkerState
    {
        /// <summary>A live process holds it.</summary>
        Held,

        /// <summary>Nothing holds it. Whoever wrote it is gone.</summary>
        Free,

        /// <summary>Neither could be established. Left alone, and reported.</summary>
        Unknown,
    }

    /// <summary>Removes every marker under an install root whose holder is gone, and touches nothing else.</summary>
    /// <remarks>
    /// That a marker is there says nothing, because a crash leaves it. Only a refused open says that
    /// somebody holds it. The gate is the one those older builds take, and a pass that cannot have it
    /// at once is skipped, because its holder walks the same directory.
    /// </remarks>
    /// <param name="installRoot">The install root, for the directory and the gate's name.</param>
    /// <param name="logger">Where the pass is recorded.</param>
    /// <returns>What the pass found and what it removed.</returns>
    public static async Task<LiveMarkerReclaim> ReclaimStaleMarkersAsync(string installRoot, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);
        ArgumentNullException.ThrowIfNull(logger);

        var directory = DirectoryUnder(installRoot);

        if (!Directory.Exists(directory))
        {
            // No older build ever ran here.
            return new LiveMarkerReclaim { Outcome = LiveMarkerReclaimOutcome.Ran };
        }

        var mutexName = MutexNameFor(installRoot);

        MachineMutex? gate = null;

        try
        {
            try
            {
                gate = MachineMutex.Create(mutexName);
            }
            catch (Exception failure) when (failure
                is UnauthorizedAccessException
                or WaitHandleCannotBeOpenedException
                or IOException
                or NotSupportedException)
            {
                // Never fatal: without the lock the worst is a marker file that stays.
                UpdateLog.CouldNotReclaimLiveMarkers(logger, directory, failure);

                return new LiveMarkerReclaim
                {
                    Outcome = LiveMarkerReclaimOutcome.NoLock,
                    Why = $"the gate '{mutexName}' could not be created ({failure.Message}).",
                };
            }

            var hold = await gate.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);
            var acquisition = hold.Acquisition;

            if (!hold.Held)
            {
                UpdateLog.LiveMarkerReclaimSkipped(logger, mutexName);

                return new LiveMarkerReclaim
                {
                    Outcome = LiveMarkerReclaimOutcome.Skipped,
                    GateWait = gate.LastAcquireTimeout,
                    Why = $"another process holds '{mutexName}' and is walking the same directory.",
                };
            }

            try
            {
                LiveMarkerReclaim result;

                try
                {
                    var pass = await FileSystemThread.RunAsync(() => Walk(directory)).ConfigureAwait(false);

                    result = new LiveMarkerReclaim
                    {
                        Outcome = LiveMarkerReclaimOutcome.Ran,
                        Reclaimed = pass.Reclaimed,
                        Held = pass.Held,
                        Undetermined = pass.Undetermined + pass.Unreclaimed,
                        GateWasAbandoned = acquisition is MutexAcquisition.AcquiredAbandoned,
                        GateWait = gate.LastAcquireTimeout,
                        Why = pass.Why,
                    };
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    UpdateLog.CouldNotReclaimLiveMarkers(logger, directory, failure);

                    result = new LiveMarkerReclaim
                    {
                        Outcome = LiveMarkerReclaimOutcome.Failed,
                        GateWasAbandoned = acquisition is MutexAcquisition.AcquiredAbandoned,
                        GateWait = gate.LastAcquireTimeout,
                        Why = $"'{directory}' could not be enumerated ({failure.Message}).",
                    };
                }

                UpdateLog.ReclaimedLiveMarkers(logger, result.Summary);
                return result;
            }
            finally
            {
                await hold.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            gate?.Dispose();
        }
    }

    /// <summary>
    /// The gate's name. The prefix is its own: with a session directory's name, a session opened on
    /// the install root would hold this gate for as long as it takes the directory. Older builds use
    /// the same name, so it must not change.
    /// </summary>
    public static string MutexNameFor(string installRoot) =>
        MutexPrefix + RootKey.For(installRoot);

    /// <summary>The folder the markers live in, directly under an install root.</summary>
    public const string DirectoryName = "live";

    /// <summary>Where the markers for one install root are. A process that is not installed passes its data root.</summary>
    public static string DirectoryUnder(string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);
        return Path.Combine(installRoot, DirectoryName);
    }

    /// <summary>The gate's own prefix, so that it and a session's per-directory gate never name one kernel object.</summary>
    public const string MutexPrefix = $@"{LockScopes.GlobalPrefix}BrowserAI-Live-";

    /// <summary>One walk of the marker directory: count what is held, remove what is not, and touch nothing it could not settle. The caller holds the gate.</summary>
    private static MarkerWalk Walk(string directory)
    {
        var held = 0;
        var reclaimed = 0;
        var unreclaimed = 0;
        var undetermined = 0;
        string? why = null;

        foreach (var candidate in FileSystemThread.Here.Files(directory, "*.live"))
        {
            var (state, reason) = Probe(candidate);

            if (state is MarkerState.Held)
            {
                held++;
                continue;
            }

            if (state is MarkerState.Unknown)
            {
                undetermined++;
                why ??= reason;
                continue;
            }

            if (TryDelete(candidate, out var refusal))
            {
                reclaimed++;
                continue;
            }

            // Proven free, so it counts as no other instance; only the removal failed.
            unreclaimed++;
            why ??= refusal;
        }

        return new MarkerWalk
        {
            Held = held,
            Reclaimed = reclaimed,
            Unreclaimed = unreclaimed,
            Undetermined = undetermined,
            Why = why,
        };
    }

    /// <summary>
    /// Whether one marker is held, by asking for the access a holder denies. Any other refusal is
    /// <see cref="MarkerState.Unknown"/>, for example a permission on the path.
    /// </summary>
    private static (MarkerState State, string? Why) Probe(string path)
    {
        try
        {
            // Opened for asynchronous I/O, and nothing is read or written: the open is the question.
            using var probe = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, FileOptions.Asynchronous);
            return (MarkerState.Free, null);
        }
        catch (IOException failure) when ((failure.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation)
        {
            return (MarkerState.Held, null);
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            // It went away between the listing and the look.
            return (MarkerState.Free, null);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return (
                MarkerState.Unknown,
                $"'{path}' could not be opened, and the failure was not a sharing violation ({failure.Message}).");
        }
    }

    private static bool TryDelete(string path, out string? refusal)
    {
        try
        {
            FileSystemThread.Here.DeleteFile(path);
            refusal = null;
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A marker that will not delete is litter; the next pass tries again.
            refusal = $"'{path}' is not held and could not be removed ({failure.Message}).";
            return false;
        }
    }

    /// <summary>What one walk of the marker directory found.</summary>
    private readonly record struct MarkerWalk
    {
        /// <summary>Markers another process holds.</summary>
        public required int Held { get; init; }

        /// <summary>Markers proven free and removed.</summary>
        public required int Reclaimed { get; init; }

        /// <summary>Markers proven free that would not delete.</summary>
        public required int Unreclaimed { get; init; }

        /// <summary>Markers of which it could not be established whether somebody holds them.</summary>
        public required int Undetermined { get; init; }

        /// <summary>The first reason anything was left alone.</summary>
        public required string? Why { get; init; }
    }
}
