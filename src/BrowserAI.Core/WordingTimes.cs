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
    /// Under it the page says <i>less than a minute ago</i> and a provisioning refusal counts in seconds;
    /// from it on a refusal counts in minutes and seconds.
    /// </summary>
    public static TimeSpan Minute { get; } = TimeSpan.FromMinutes(1);

    /// <summary>Under it the page says <i>a minute ago</i>.</summary>
    public static TimeSpan TwoMinutes { get; } = TimeSpan.FromMinutes(2);

    /// <summary>Under it the page counts in minutes.</summary>
    public static TimeSpan Hour { get; } = TimeSpan.FromHours(1);

    /// <summary>Under it the page says <i>an hour ago</i>.</summary>
    public static TimeSpan TwoHours { get; } = TimeSpan.FromHours(2);

    /// <summary>Under it the page counts in hours, and from it on in days.</summary>
    public static TimeSpan Day { get; } = TimeSpan.FromDays(1);
}
