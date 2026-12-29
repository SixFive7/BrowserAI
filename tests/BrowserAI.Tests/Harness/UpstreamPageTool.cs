// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// How long a payload's Playwright waits for a page's own tool, read from its code.
/// BrowserAI's own limit has to be shorter, and nothing BrowserAI passes sets this one.
/// </summary>
/// <remarks>
/// Playwright calls the tool without options (<c>playwright-core</c>
/// 1.66.0-alpha-2026-11-09), so its default timeout applies. The spelling of the call is
/// checked together with the number, because a call with a timeout of its own would make the
/// number wrong.
/// </remarks>
internal static partial class UpstreamPageTool
{
    /// <summary>The file of a payload that holds Playwright's code.</summary>
    public static string BundleOf(string payloadRoot) =>
        Path.Combine(payloadRoot, "mcp", "node_modules", "playwright-core", "lib", "coreBundle.js");

    /// <summary>
    /// The limit in one payload's Playwright. The payload is named, because the checkout and the published
    /// program each have one, and they are the same version only after a publish.
    /// </summary>
    public static async Task<TimeSpan> TimeoutAsync(string payloadRoot) =>
        TimeoutIn(await File.ReadAllTextAsync(BundleOf(payloadRoot)).ConfigureAwait(false));

    /// <summary>The limit in the text of a <c>coreBundle.js</c>. It throws when the call or the number is not where it was.</summary>
    public static TimeSpan TimeoutIn(string bundle)
    {
        if (!CallWithNoOptions().IsMatch(bundle))
        {
            throw new InvalidOperationException(
                "callWebMCPTool no longer calls frame.webmcp.callTool(name, params2 ?? {}): re-read how the payload's Playwright bounds a page tool before trusting any order of limits.");
        }

        var constant = DefaultTimeout().Match(bundle);

        if (!constant.Success)
        {
            throw new InvalidOperationException("DEFAULT_PLAYWRIGHT_TIMEOUT is no longer set where it was read: re-read the payload's Playwright.");
        }

        return TimeSpan.FromMilliseconds(double.Parse(constant.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"await frame\.webmcp\.callTool\(name, params2 \?\? \{\}\)")]
    private static partial Regex CallWithNoOptions();

    [GeneratedRegex(@"DEFAULT_PLAYWRIGHT_TIMEOUT = (?<value>[0-9.e]+);")]
    private static partial Regex DefaultTimeout();
}
