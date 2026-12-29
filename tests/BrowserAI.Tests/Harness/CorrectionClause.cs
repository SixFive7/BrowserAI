// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The <c>(previously "...")</c> clause of a document, which quotes what the text used to say.
/// </summary>
/// <remarks>
/// A gate that reads a document for claims has to read around it, and every gate asks here, so that
/// they agree. Only a quotation after the word counts: any other sentence with the word in it is
/// prose, and stripping it would take live claims out.
/// </remarks>
internal static partial class CorrectionClause
{
    /// <summary>Removes every such clause, which leaves what the cell claims now.</summary>
    public static string Strip(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return Pattern().Replace(text, string.Empty);
    }

    public static bool IsCarriedBy(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return Pattern().IsMatch(text);
    }

    [GeneratedRegex(@"previously\s*""[^""]*""")]
    private static partial Regex Pattern();
}
