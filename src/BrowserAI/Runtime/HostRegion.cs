// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Runtime;

/// <summary>The locale and the time zone this machine has now, for a session that names none.</summary>
/// <remarks>Read when a session opens and not once per process: the background lives for weeks, and a laptop travels.</remarks>
/// <param name="Locale">The locale, as a BCP-47 tag.</param>
/// <param name="TimeZone">The IANA time zone, or <see langword="null"/> when Windows' own name for it cannot be converted.</param>
internal sealed record HostRegion(string Locale, string? TimeZone)
{
    /// <summary>Reads both as Windows has them now.</summary>
    /// <remarks>.NET keeps a copy of each until it is told to drop it, so both caches are cleared first.</remarks>
    public static HostRegion Read()
    {
        CultureInfo.CurrentCulture.ClearCachedData();
        TimeZoneInfo.ClearCachedData();

        return new HostRegion(BrowserConfiguration.HostLocale, BrowserConfiguration.HostTimeZone);
    }
}
