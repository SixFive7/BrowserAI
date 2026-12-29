// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>One install in this process.</summary>
/// <param name="Task">The install, running in the background.</param>
/// <param name="Started">When it was started.</param>
/// <param name="Phase">What it is doing now, for the sentence a caller reads.</param>
internal sealed record InstallAttempt(Task<ProvisioningResult> Task, DateTimeOffset Started, AttemptPhase Phase);

/// <summary>What an attempt is doing, written by the install and read by whoever answers a caller.</summary>
/// <remarks>
/// It tells an install of this process apart from a wait for another process, of which this one cannot
/// know what it is doing, and from a wait for the install of another browser.
/// </remarks>
internal sealed class AttemptPhase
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
internal sealed record ProvisioningResult(bool Succeeded, string Detail);
