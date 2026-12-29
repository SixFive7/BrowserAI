// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;

namespace BrowserAI.Runtime;

/// <summary>Replaces upstream's "run this command" advice with advice that works in a BrowserAI install.</summary>
/// <remarks>
/// <para>
/// When a browser's executable is missing, Playwright says to run <c>npx @playwright/mcp install-browser</c>, and a model follows that. BrowserAI
/// ships no <c>npx</c>, and the command would download another revision into a place BrowserAI never launches from. Only that clause is
/// replaced; which browser is missing, and where it was expected, stays.
/// </para>
/// <para>
/// This is the one place where a child's answer is not forwarded byte for byte. <c>BrowserProxy.Remediate</c> calls it only for an answer with
/// <c>isError: true</c>, because a page can hold the same sentence, and logs when it changes something.
/// </para>
/// </remarks>
internal static partial class ProvisioningRemediation
{
    /// <summary>The text that decides whether an answer needs looking at.</summary>
    /// <remarks>
    /// The subcommand and not the package name, because upstream builds the sentence two ways: with <c>npx @playwright/mcp</c>, and with
    /// <c>playwright-cli</c> under <c>skillMode</c>.
    /// </remarks>
    public const string Marker = "install-browser";

    /// <summary>Rewrites one text block, or answers <see langword="null"/> when there is nothing in it to rewrite.</summary>
    /// <param name="text">A text block from the child's result.</param>
    /// <param name="browsersDirectory">The browsers root, which the replacement names.</param>
    /// <returns>The rewritten text, or <see langword="null"/> to forward the block as it is.</returns>
    public static string? Rewrite(string? text, string browsersDirectory)
    {
        if (text is null || !text.Contains(Marker, StringComparison.Ordinal))
        {
            return null;
        }

        var rewritten = UpstreamAdvice().Replace(
            text,
            advice => ProvisionedBrowsers.SharedComponents.Contains(advice.Groups["target"].Value, StringComparer.OrdinalIgnoreCase)
                ? SharedReplacement(browsersDirectory)
                : Replacement(browsersDirectory));

        return string.Equals(rewritten, text, StringComparison.Ordinal) ? null : rewritten;
    }

    /// <summary>What BrowserAI says instead.</summary>
    /// <remarks>
    /// It names the reinstall and not <c>browserai_init</c>. BrowserAI downloads a browser without a completion marker by itself, so this sentence
    /// comes only when the marker is there and the program is gone. Every check stops at the marker, and only the reinstall deletes it.
    /// </remarks>
    public static string Replacement(string browsersDirectory) =>
        $"Its files in '{browsersDirectory}' are damaged. Call browserai_reinstall_browser naming the session's own browser family: it deletes that browser and downloads the exact revision this build pins. "
        + "It refuses while any session is open, this one included, so call browserai_close on this one first and browserai_resume afterwards. "
        + "Do NOT run npx or npm: BrowserAI ships neither, and that command would fetch a different revision into a directory BrowserAI never launches from.";

    /// <summary>What BrowserAI says instead when the missing executable is one of the shared components.</summary>
    /// <remarks>
    /// <c>browser_start_video</c> of <c>@playwright/mcp</c> 0.0.88 gives upstream's advice for a missing ffmpeg, which only the reinstall of
    /// <see cref="ProvisionedBrowsers.Shared"/> repairs.
    /// </remarks>
    public static string SharedReplacement(string browsersDirectory) =>
        $"Call browserai_reinstall_browser with browser '{ProvisionedBrowsers.Shared}': it deletes {string.Join(" and ", ProvisionedBrowsers.SharedComponents)} in '{browsersDirectory}' and downloads the exact revisions this build pins. It refuses while any session is open, this one included, so call browserai_close on this one first and browserai_resume afterwards. "
        + "Do NOT run npx or npm: BrowserAI ships neither, and that command would fetch a different revision into a directory BrowserAI never launches from.";

    /// <summary>Upstream's whole advice, from <c>Run</c> to the end of the sentence, with the command's target as the group <c>target</c>.</summary>
    [GeneratedRegex(@"Run `[^`]*install-browser\s*(?<target>[^`\s]*)[^`]*` to install\.?", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UpstreamAdvice();
}
