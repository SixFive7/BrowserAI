// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;

namespace BrowserAI.Protocol;

/// <summary>Tells an error-shaped line the child wrote to stderr from the harmless output of a healthy start.</summary>
/// <remarks>
/// <para>
/// <c>@playwright/mcp</c> writes a <c>Session: &lt;path&gt;</c> line at every healthy start, so a warning for any line would
/// teach people to ignore the real one. The verdict is only a log level and never reaches a caller.
/// </para>
/// <para>
/// Prefix words count only at the start of a line, so that "no errors" is not one. Phrases that are clear by
/// themselves count anywhere, because a missing browser is reported in the middle of a sentence. The two patterns
/// are copied from <c>StandardErrorClassifier.reference.ps1</c>, and a test compares them character by character.
/// </para>
/// </remarks>
internal static partial class StandardErrorClassifier
{
    /// <summary>Prefix words, at the start of a line only.</summary>
    public const string ErrorPrefixPattern = @"(?im)^\s*(error\b|fatal\b|unknown option)";

    /// <summary>Phrases that count anywhere in a line.</summary>
    public const string ErrorPhrasePattern = @"(?i)(is not installed|cannot find|ENOENT|EACCES)";

    /// <summary>Whether a line of stderr, or a whole buffer of it, looks like an error. The answer is the same either way.</summary>
    public static bool LooksLikeError(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && (ErrorPrefix().IsMatch(text) || ErrorPhrase().IsMatch(text));

    [GeneratedRegex(ErrorPrefixPattern)]
    private static partial Regex ErrorPrefix();

    [GeneratedRegex(ErrorPhrasePattern)]
    private static partial Regex ErrorPhrase();
}
