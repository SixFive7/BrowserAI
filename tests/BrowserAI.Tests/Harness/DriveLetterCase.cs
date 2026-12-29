// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>Which way a test spells the drive letter of a path it composes.</summary>
/// <remarks>
/// A test host started from Git Bash gets <c>c:\...</c> as its base directory and one started from
/// PowerShell <c>C:\...</c>, while Windows itself always answers in upper case. A comparison that
/// minds the case is then green from one shell and red from the other. A test that runs over both
/// values fails on such a comparison from any shell.
/// </remarks>
internal enum DriveLetterCase
{
    /// <summary><c>C:\...</c>, as Windows answers it.</summary>
    Upper,

    /// <summary>
    /// <c>c:\...</c>, as Git Bash hands it to the test host. No Windows API returns it, so a
    /// comparison that minds the case always fails on it.
    /// </summary>
    Lower,
}

internal static class DriveLetterCases
{
    /// <summary>
    /// The path with its drive letter in this case. A path without a drive letter comes back as it
    /// is.
    /// </summary>
    public static string Spell(this DriveLetterCase casing, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        if (path is not { Length: >= 2 } || !char.IsAsciiLetter(path[0]) || path[1] is not ':')
        {
            return path;
        }

        var letter = casing is DriveLetterCase.Upper
            ? char.ToUpperInvariant(path[0])
            : char.ToLowerInvariant(path[0]);

        return letter == path[0] ? path : string.Concat(letter.ToString(), path.AsSpan(1));
    }
}
