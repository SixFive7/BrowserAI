// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Sessions;

/// <summary>
/// A byte count in a unit that does not round a small one to zero. A caller about to destroy a
/// session would read <c>0.0 MiB</c> as nothing there.
/// </summary>
internal static class Sizes
{
    public static string Describe(long bytes) =>
        bytes switch
        {
            < 1024 => $"{bytes.ToString("N0", CultureInfo.InvariantCulture)} B",
            < 1024 * 1024 => $"{(bytes / 1024d).ToString("F1", CultureInfo.InvariantCulture)} KiB",
            _ => $"{(bytes / (1024d * 1024d)).ToString("F1", CultureInfo.InvariantCulture)} MiB",
        };
}
