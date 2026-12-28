// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Runtime;

/// <summary>
/// The locale and the time zone this machine has at one moment, which a session that names
/// none is opened with.
/// </summary>
/// <remarks>
/// <b>Read when a session opens, since 2026-12-28.</b> Until that day both were read once
/// for each process, and the background that opens every session lives for weeks: a laptop
/// that travelled gave each new session the zone it had left, while the tool list of a client
/// started after the journey named the new one.
/// </remarks>
/// <param name="Locale">The locale, as a BCP-47 tag.</param>
/// <param name="TimeZone">The IANA time zone, or <see langword="null"/> when Windows' own name for it cannot be converted.</param>
internal sealed record HostRegion(string Locale, string? TimeZone)
{
    /// <summary>Reads both as Windows has them now.</summary>
    /// <remarks>
    /// <b>.NET keeps a copy of each until it is told to drop it</b>:
    /// <c>CultureInfo.ClearCachedData</c> for the locale and the region,
    /// <c>TimeZoneInfo.ClearCachedData</c> for the zone. The properties read below, and every
    /// local time this process writes afterwards, follow from the same two calls. The first drops
    /// the zone as well, seen 2026-12-28 with the second taken out, and Microsoft's reference says
    /// that of the second alone.
    /// </remarks>
    /// <returns>The machine's locale and zone.</returns>
    public static HostRegion Read()
    {
        CultureInfo.CurrentCulture.ClearCachedData();
        TimeZoneInfo.ClearCachedData();

        return new HostRegion(BrowserConfiguration.HostLocale, BrowserConfiguration.HostTimeZone);
    }
}
