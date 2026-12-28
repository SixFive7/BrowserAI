// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;

namespace BrowserAI.Runtime;

/// <summary>
/// Replaces upstream's "run this command" advice with advice that works in a
/// BrowserAI install.
/// </summary>
/// <remarks>
/// <para>
/// <b>The audience is a model, and it will act on the sentence.</b> When the
/// browser executable is missing, <c>throwIfExecutableMissing</c> raises
/// <c>Browser "&lt;target&gt;" is not installed; expected executable at
/// &lt;path&gt;. Run `npx @playwright/mcp install-browser &lt;target&gt;` to
/// install</c> -- read out of the resolved bundle 2026-08-16 and not from
/// memory. Every clause of that is true of a normal Playwright install and wrong
/// here: BrowserAI ships no <c>npx</c>, has no npm project to run it in, and the
/// package that command would fetch resolves to whatever npm calls latest today
/// and not to the revision this build's <c>browsers.json</c> pins. A model
/// that follows it either fails, or succeeds into a second browser tree in a
/// second location that BrowserAI will never launch.
/// </para>
/// <para>
/// <b>Only the remediation clause is replaced.</b> The half before it --
/// <i>which</i> browser, and the exact path it was expected at -- is the useful
/// half and is upstream's to phrase. The target it names is the resolved
/// <c>channel</c> and not the browser family, so the text a caller sees says
/// <c>chrome-for-testing</c>; that is what makes an empty browsers root fail
/// loudly and recognisably instead of falling back to the user's own Chrome, and
/// it is asserted elsewhere in the suite.
/// </para>
/// <para>
/// ⚠️ <b>This is the one place BrowserAI rewrites a child's answer instead of
/// forwarding its bytes</b>, and the trade is named here. Byte-identical
/// passthrough is the property <c>LosslessPassthroughTests</c> exists to
/// protect; here it is deliberately given up for the one payload that
/// contains an instruction which would send the caller somewhere harmful. The
/// rewrite fires only when the child reported an error <b>and</b> the marker is
/// present -- every other answer goes through untouched -- and the proxy logs the
/// fact when it does, so a lost byte-identity is a recorded event and not a
/// silent one.
/// </para>
/// <para>
/// ⚠️ ***Corrected 2026-08-24 (previously "The rewrite fires only when the marker
/// is present -- every other answer, including every other error, goes through
/// untouched").*** That understated nothing and overstated the gate: the marker
/// was the whole test, so any answer whose text contained upstream's sentence --
/// a page rendering it in its title, an issue, release notes -- had BrowserAI's
/// own instruction text spliced into it and lost byte-identity on an ordinary
/// successful call. <c>BrowserProxy.Remediate</c> now requires
/// <c>isError: true</c> as well, which upstream sets on every answer carrying an
/// <c>Error</c> section and on no other. <b>The gate lives in the proxy and not
/// in <see cref="Rewrite"/></b>, because <c>Rewrite</c> is a pure function over
/// one text block and has no answer to ask about.
/// </para>
/// </remarks>
internal static partial class ProvisioningRemediation
{
    /// <summary>
    /// The substring that decides whether an answer needs looking at, cheap
    /// enough to run on every result.
    /// </summary>
    /// <remarks>
    /// Deliberately the <b>subcommand</b> and not the package name: upstream
    /// builds the same sentence two ways --
    /// <c>npx @playwright/mcp install-browser &lt;t&gt;</c> normally and
    /// <c>playwright-cli install-browser &lt;t&gt;</c> under <c>skillMode</c> --
    /// and a marker keyed on <c>npx</c> would miss the second the day upstream
    /// changed which branch it takes.
    /// </remarks>
    public const string Marker = "install-browser";

    /// <summary>
    /// Rewrites one text block, or answers <see langword="null"/> when there is
    /// nothing in it to rewrite.
    /// </summary>
    /// <param name="text">A text block from the child's result.</param>
    /// <param name="browsersDirectory">
    /// The browsers root, so the replacement can name the directory a human would
    /// actually delete.
    /// </param>
    /// <returns>The rewritten text, or <see langword="null"/> to forward as-is.</returns>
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
    /// ⚠️ <b>One route, since 2026-12-28 (previously two: "Call browserai_init again to
    /// re-provision it", and the reinstall for a tree that "was already downloaded and is
    /// damaged").</b> The first could not work. BrowserAI looks for a browser's completion
    /// marker before every browser call and starts the download itself when there is none,
    /// so upstream's sentence reaches a caller only when the marker is there and the
    /// program is gone: a quarantined file, a half-restored backup. Every check short-
    /// circuits on that marker without validating anything, <c>browserai_init</c>'s too,
    /// and only deleting the directory, which is what <c>browserai_reinstall_browser</c>
    /// does, gets out of that state. That one is refused while a session is open,
    /// the caller's own included. ⚠️ <i>Corrected 2026-12-28 (previously "refused
    /// while a session is open, the caller's own included, and its refusal says what to
    /// do")</i>: a close is enough since that day, so the step stands here.
    /// </remarks>
    /// <param name="browsersDirectory">The browsers root.</param>
    /// <returns>The replacement clause.</returns>
    public static string Replacement(string browsersDirectory) =>
        $"Its files in '{browsersDirectory}' are damaged. Call browserai_reinstall_browser naming the session's own browser family: it deletes that browser and downloads the exact revision this build pins. "
        + "It refuses while any session is open, this one included, so call browserai_close on this one first and browserai_resume afterwards. "
        + "Do NOT run npx or npm: BrowserAI ships neither, and that command would fetch a different revision into a directory BrowserAI never launches from.";

    /// <summary>What BrowserAI says instead when the missing executable is ffmpeg.</summary>
    /// <remarks>
    /// <b>Added 2026-12-21 with <c>@playwright/mcp</c> 0.0.88</b>, whose
    /// <c>browser_start_video</c> sends a failed start through
    /// <c>throwIfExecutableMissing(error, "ffmpeg", ...)</c>, so a recording that needs
    /// ffmpeg answers <c>FFmpeg is not installed</c> with upstream's command naming
    /// <c>ffmpeg</c>. Neither <c>browserai_init</c> nor a family's reinstall touches
    /// ffmpeg, which both families download beside their own trees; the reinstall of
    /// <see cref="ProvisionedBrowsers.Shared"/> is the one that does.
    /// </remarks>
    /// <param name="browsersDirectory">The browsers root.</param>
    /// <returns>The replacement clause.</returns>
    public static string SharedReplacement(string browsersDirectory) =>
        $"Call browserai_reinstall_browser with browser '{ProvisionedBrowsers.Shared}': it deletes {string.Join(" and ", ProvisionedBrowsers.SharedComponents)} in '{browsersDirectory}' and downloads the exact revisions this build pins. It refuses while any session is open, this one included, so call browserai_close on this one first and browserai_resume afterwards. "
        + "Do NOT run npx or npm: BrowserAI ships neither, and that command would fetch a different revision into a directory BrowserAI never launches from.";

    /// <summary>
    /// Upstream's whole remediation clause, from <c>Run</c> to the end of the
    /// sentence.
    /// </summary>
    /// <remarks>
    /// Anchored on the backticked command and not on the package name, so
    /// both branches of upstream's ternary are covered by one pattern and by one
    /// triggering test. ⚠️ <i>Added 2026-12-21 by addition</i>: the command's target
    /// is read as the group <c>target</c>, because a missing ffmpeg has another
    /// repair than a missing browser (<see cref="SharedReplacement"/>).
    /// </remarks>
    [GeneratedRegex(@"Run `[^`]*install-browser\s*(?<target>[^`\s]*)[^`]*` to install\.?", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UpstreamAdvice();
}
