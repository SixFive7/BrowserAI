// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>The durations of the update path. An instance holds the bounds of one update pass, so that a test can pass others.</summary>
internal sealed record UpdateBudgets
{
    /// <summary>How long the check may take.</summary>
    public required TimeSpan Check { get; init; }

    /// <summary>How long the download may take, however fast it is going.</summary>
    public required TimeSpan Absolute { get; init; }

    /// <summary>How long the download may make no progress at all.</summary>
    public required TimeSpan Stall { get; init; }

    /// <summary>The outer deadline.</summary>
    public required TimeSpan Tripwire { get; init; }

    /// <summary>
    /// The whole download, end to end. Half an hour carries 112 MB at 500 kbit/s, more than twice the
    /// full package, and slower than any link the browser downloads would work on.
    /// </summary>
    public static TimeSpan AbsoluteBudget => TimeSpan.FromMinutes(30);

    /// <summary>
    /// How long the download may make no progress at all before it is abandoned. The only such bound
    /// there is: Velopack's own <c>HttpClient.Timeout</c> ends at the response headers
    /// (<c>internals/kb/installer.md</c>).
    /// </summary>
    public static TimeSpan StallBudget => TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the check may take before it is abandoned: what <see cref="CrashTripwire"/> leaves
    /// beside <see cref="AbsoluteBudget"/>.
    /// </summary>
    /// <remarks>
    /// It has to be applied by waiting and not by a token. Velopack 1.2.161's
    /// <c>CheckForUpdatesAsync</c> takes none, and a stalled check ends by itself only after an hour:
    /// a timeout of 30 minutes, twice.
    /// </remarks>
    public static TimeSpan CheckBudget => CrashTripwire - AbsoluteBudget;

    /// <summary>
    /// The outer deadline, exactly as long as a check and a download that both take their whole time.
    /// It bounds the page's <i>Install now</i>. Reaching it means that an inner bound failed.
    /// </summary>
    public static TimeSpan CrashTripwire => TimeSpan.FromMinutes(45);

    /// <summary>How often the background asks its update source at most, across crashes and restarts.</summary>
    public static TimeSpan CheckInterval => TimeSpan.FromMinutes(10);

    /// <summary>How long each relay's answer to <i>ready to end?</i> is waited for, and how long the relays are given to end.</summary>
    public static TimeSpan ReadyToEndBound => TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long after a try that installed nothing the same version is installed unasked again. Twice
    /// as long after every further one (<see cref="FailedUpdateWait"/>).
    /// </summary>
    public static TimeSpan FailedUpdateFirstWait => TimeSpan.FromMinutes(10);

    /// <summary>
    /// The longest that wait gets. A program that blocked an update and is closed in the evening has
    /// then let it through by the next morning.
    /// </summary>
    public static TimeSpan FailedUpdateLongestWait => TimeSpan.FromHours(8);

    /// <summary>How long after another program was found in the way of an update BrowserAI looks again.</summary>
    public static TimeSpan InstallFolderLookAgain => TimeSpan.FromMinutes(10);

    /// <summary>How long one look for a program in the way may take. One that takes longer did not get to its end.</summary>
    public static TimeSpan InstallFolderLookBound => TimeSpan.FromSeconds(30);

    /// <summary>
    /// After how many looks in a row that did not get to their end the update goes on without one, so
    /// that a folder that cannot be looked at does not keep updates away for good.
    /// </summary>
    public const int UnfinishedLooks = 3;

    /// <summary>How long the toast's activator waits for COM to hand it the click.</summary>
    public static TimeSpan ToastActivationBound => TimeSpan.FromSeconds(10);

    /// <summary>How often the ready toast's countdown is written.</summary>
    public static TimeSpan ToastTick => TimeSpan.FromSeconds(1);

    /// <summary>How long a caller waits for Windows to answer one toast call.</summary>
    public static TimeSpan ToastCallBound => TimeSpan.FromSeconds(10);

    /// <summary>The product's own, and the only set it ever runs with.</summary>
    public static UpdateBudgets Default { get; } = new()
    {
        Check = CheckBudget,
        Absolute = AbsoluteBudget,
        Stall = StallBudget,
        Tripwire = CrashTripwire,
    };

    /// <summary>How long a version waits after a number of tries that installed nothing, counted from the last one.</summary>
    public static TimeSpan FailedUpdateWait(int tries)
    {
        var wait = FailedUpdateFirstWait;

        for (var counted = 1; counted < tries && wait < FailedUpdateLongestWait; counted++)
        {
            wait *= 2;
        }

        return wait < FailedUpdateLongestWait ? wait : FailedUpdateLongestWait;
    }

    /// <summary>The same bounds, divided by one factor, so that they keep their proportions.</summary>
    public UpdateBudgets Scaled(double factor)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(factor, 0);

        return new UpdateBudgets
        {
            Check = Check / factor,
            Absolute = Absolute / factor,
            Stall = Stall / factor,
            Tripwire = Tripwire / factor,
        };
    }
}
