// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>The time zone this PC is in now, for a time a person reads.</summary>
/// <remarks>
/// <b>Added 2026-12-28.</b> .NET keeps the zone it read first until it is told to drop it, and
/// the background lives for weeks: after a journey the update's notice and the page went on
/// naming the hours of the place that was left. <c>HostRegion.Read</c> drops the same copy when
/// a session opens.
/// </remarks>
internal static class LocalZone
{
    /// <summary>
    /// Reads the zone as Windows has it now. Every local time this process writes afterwards is
    /// in it, <see cref="DateTimeOffset.ToLocalTime"/> included.
    /// </summary>
    /// <returns>The zone.</returns>
    public static TimeZoneInfo Read()
    {
        TimeZoneInfo.ClearCachedData();
        return TimeZoneInfo.Local;
    }
}
