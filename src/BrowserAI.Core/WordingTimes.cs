// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI;

/// <summary>
/// Where a sentence that says how long something took, or how long ago it happened, changes its unit.
/// Nothing waits on these numbers.
/// </summary>
internal static class WordingTimes
{
    /// <summary>
    /// Under it the progress of a browser's download counts in seconds; from it on in minutes and seconds.
    /// </summary>
    public static TimeSpan Minute { get; } = TimeSpan.FromMinutes(1);

    /// <summary>No sentence uses it.</summary>
    public static TimeSpan TwoMinutes { get; } = TimeSpan.FromMinutes(2);

    /// <summary>No sentence uses it.</summary>
    public static TimeSpan Hour { get; } = TimeSpan.FromHours(1);

    /// <summary>No sentence uses it.</summary>
    public static TimeSpan TwoHours { get; } = TimeSpan.FromHours(2);

    /// <summary>No sentence uses it.</summary>
    public static TimeSpan Day { get; } = TimeSpan.FromDays(1);
}
