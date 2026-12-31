// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>How long each step of a hook took, for one line in its log when the hook was slow.</summary>
/// <param name="elapsed">How long the hook has run.</param>
/// <remarks>
/// Velopack ends a hook that takes too long, and an uninstall that is late asks nobody about the data. The other
/// lines of the log tell what a step did and not how long it stood still.
/// </remarks>
internal sealed class HookSteps(Func<TimeSpan> elapsed)
{
    private readonly List<(string Step, TimeSpan Took)> _ended = [];
    private TimeSpan _last;

    /// <summary>How long a hook has run, from the moment its process was made. Velopack counts its limit from there.</summary>
    /// <remarks>
    /// On an overloaded PC seconds can go by between that moment and the first line of this program. A hook that did
    /// not count them would think that it has them left, and Velopack would end it in the middle of a step.
    /// </remarks>
    /// <param name="createdFileTime">When this process was made, as Windows says it.</param>
    /// <param name="clock">The clock. The time of day is read once, so that a change of it later moves nothing.</param>
    /// <returns>What says how long it has run.</returns>
    public static Func<TimeSpan> SinceTheProcessWasMade(long createdFileTime, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        var before = clock.GetUtcNow() - DateTimeOffset.FromFileTime(createdFileTime);
        var started = clock.GetTimestamp();

        // The time of day can have been put back since.
        return () => (before > TimeSpan.Zero ? before : TimeSpan.Zero) + clock.GetElapsedTime(started);
    }

    /// <summary>A step has ended, and took all the time since the one before it.</summary>
    /// <param name="step">What to call it in the line.</param>
    public void Ended(string step)
    {
        var now = elapsed();

        _ended.Add((step, now - _last));
        _last = now;
    }

    /// <summary>Says how long each step took, when they took <see cref="ProcessBounds.HookSlowAfter"/> together.</summary>
    /// <param name="logger">The hook's log.</param>
    /// <param name="intent">Which hook it is.</param>
    public void SayWhenSlow(ILogger logger, RegistrationIntent intent)
    {
        if (_last < ProcessBounds.HookSlowAfter)
        {
            return;
        }

        var steps = string.Join(", ", _ended.Select(static each => string.Create(CultureInfo.InvariantCulture, $"{each.Step} {each.Took.TotalSeconds:0.0} s")));

        RegistrationHookLog.Slow(logger, intent, _last.TotalSeconds, steps);
    }
}
