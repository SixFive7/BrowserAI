// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>
/// Opens a file that this process may open, while another process is replacing it by a rename.
/// </summary>
/// <remarks>
/// <para>
/// While <c>MoveFileEx</c> replaces a file, Windows refuses every new open of that name as
/// <see cref="UnauthorizedAccessException"/> and not as <see cref="IOException"/>. The window is
/// short, so it is waited out.
/// </para>
/// <para>
/// Only for a caller for whom a refusal can be nothing else. An open that is made to find out
/// whether somebody holds the file must not come through here: there the refusal is the answer, and
/// waiting would turn "somebody owns this" into "nobody did".
/// <c>SessionLock.ProbeForHolderAsync</c> and the claim on an instance directory are such opens.
/// </para>
/// </remarks>
internal static class RenameWindow
{
    /// <summary>How long a rename or a handle in passing is waited out.</summary>
    /// <remarks>
    /// Thirty seconds, far above the microseconds a rename takes, because on a busy machine it is
    /// the scheduler that uses the time up. It has an end, because a permanent refusal is a fault
    /// and must be reported. <c>SessionIndex</c> keeps its own 500 ms: it can give up and write the
    /// entry again later, while giving up here fails a lock's rewrite.
    /// </remarks>
    public static TimeSpan Budget { get; } = SessionTimes.RenameBudget;

    /// <summary>
    /// Runs an open, and tries again as long as the refusal can be a rename in flight.
    /// </summary>
    public static Task<T> WaitOutAsync<T>(Func<T> open, CancellationToken cancellationToken = default) =>
        WaitOutAsync(open, aSharingViolationToo: false, TimeProvider.System, cancellationToken);

    /// <summary>
    /// Runs an open by the only process that can own the file, and waits out a sharing violation as
    /// well.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The caller must hold <c>LockScopes.PerDirectoryGate</c> and be opening a record it has just
    /// written or is taking back. Without that a live owner would be waited out for thirty seconds
    /// and then reported as something in passing.
    /// </para>
    /// <para>
    /// What it waits out is <c>SessionLock.ProbeForHolderAsync</c>, which opens the file for
    /// writing without the gate. The probe cannot avoid that: an open that can detect an owner also
    /// blocks one.
    /// </para>
    /// </remarks>
    /// <param name="open">The open.</param>
    /// <param name="clock">What <see cref="Budget"/> is counted on, or <see langword="null"/> for the PC's clock.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public static Task<T> WaitOutWhereNoOwnerIsPossibleAsync<T>(Func<T> open, TimeProvider? clock = null, CancellationToken cancellationToken = default) =>
        WaitOutAsync(open, aSharingViolationToo: true, clock ?? TimeProvider.System, cancellationToken);

    /// <summary>
    /// Whether an open was refused because somebody else holds the file. Windows uses two codes for
    /// that; <c>ERROR_LOCK_VIOLATION</c> is the one for a byte-range lock.
    /// </summary>
    public static bool IsSharingViolation(IOException failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        return failure.IsSharingViolation;
    }

    private static async Task<T> WaitOutAsync<T>(Func<T> open, bool aSharingViolationToo, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(open);

        var began = clock.GetTimestamp();
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        while (true)
        {
            try
            {
                return open();
            }
            catch (UnauthorizedAccessException) when (clock.GetElapsedTime(began) < Budget)
            {
            }
            catch (IOException failure) when (aSharingViolationToo && IsSharingViolation(failure) && clock.GetElapsedTime(began) < Budget)
            {
            }

            await Task.Delay(TimeSpan.FromMilliseconds(delay), clock, cancellationToken).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);
        }
    }
}
