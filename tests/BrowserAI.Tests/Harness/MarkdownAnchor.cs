// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests.Harness;

/// <summary>A Markdown heading as the <c>#anchor</c> that GitHub gives it.</summary>
/// <remarks>
/// <para>
/// A link becomes its own text, inline HTML goes, and code and emphasis markers go. The rest is
/// lower-cased. Letters, digits, hyphens, underscores and combining marks stay, each space becomes
/// a hyphen, and everything else goes.
/// <c>DocumentationLinkTests.TheSlugRuleIsTheOneGitHubApplies</c> holds this to worked examples.
/// </para>
/// <para>
/// <c>build/release/New-ReleaseNotes.ps1</c> computes the same anchor in PowerShell for the text of a
/// release, and <c>ChangelogTests.TheReleaseNotesAnchorIsTheOneTheLinkCheckerComputes</c> checks
/// that the two agree.
/// </para>
/// </remarks>
internal static partial class MarkdownAnchor
{
    public static string Slug(string heading)
    {
        ArgumentNullException.ThrowIfNull(heading);

        // Code spans first. In a heading with `Setup.exe -- <args>` GitHub shows the angle brackets
        // as text, while the HTML pattern would take them for a tag and drop the word.
        var text = EmphasisAndCode().Replace(
            InlineHtml().Replace(
                LinkText().Replace(CodeSpan().Replace(heading, Literally), "$1"),
                string.Empty),
            string.Empty);

        var slug = new StringBuilder(text.Length);

        // One character at a time, because CA1308 forbids lower-casing a whole string.
        foreach (var character in text.Trim())
        {
            if (char.IsLetterOrDigit(character) || character is '-' or '_')
            {
                _ = slug.Append(char.ToLowerInvariant(character));
            }
            else if (character is ' ' or '\t')
            {
                _ = slug.Append('-');
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(character)
                is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark)
            {
                _ = slug.Append(character);
            }
        }

        return slug.ToString();
    }

    /// <summary>
    /// The text of a code span without its angle brackets, so that nothing after this takes them
    /// for a tag. They are dropped and not replaced by a space, because a space would become a
    /// hyphen.
    /// </summary>
    private static string Literally(Match span) =>
        span.Groups["text"].Value.Replace("<", string.Empty, StringComparison.Ordinal).Replace(">", string.Empty, StringComparison.Ordinal);

    /// <summary>A link in a heading, reduced to its text.</summary>
    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex LinkText();

    /// <summary>
    /// Inline HTML in a heading. It is applied after <see cref="CodeSpan"/> has taken the angle
    /// brackets out of the code spans.
    /// </summary>
    [GeneratedRegex("<[^>]+>")]
    private static partial Regex InlineHtml();

    /// <summary>An inline code span with its backticks.</summary>
    [GeneratedRegex("`(?<text>[^`]*)`")]
    private static partial Regex CodeSpan();

    /// <summary>
    /// Code and emphasis markers. The underscore is not one of them, because GitHub keeps it.
    /// </summary>
    [GeneratedRegex("[`*]")]
    private static partial Regex EmphasisAndCode();
}
