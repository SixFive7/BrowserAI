// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>What a resume's start of the browser found.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Tabs">The tabs, as the child listed them last.</param>
/// <param name="ClosedTheBlankPage">Whether Playwright's blank page was closed.</param>
/// <param name="Unanswered">
/// The action of <c>browser_tabs</c> that got no answer in time, or <c>null</c>. The browser may have done it
/// all the same, and <paramref name="Tabs"/> is the list from before it.
/// </param>
/// <param name="Unreachable">
/// The <see cref="UpstreamTab.Index"/> of every tab on Firefox's error page.
/// </param>
/// <param name="Failure">Why the browser did not start, in one line, or <c>null</c>.</param>
internal sealed record BrowserStart(
    BrowserStartOutcome Outcome,
    IReadOnlyList<UpstreamTab> Tabs,
    bool ClosedTheBlankPage,
    string? Unanswered,
    IReadOnlyList<int> Unreachable,
    string? Failure)
{
    /// <summary>Whether <see cref="Tabs"/> is from so long before the end of the start that it does not say what is open now.</summary>
    public bool TheListIsOld { get; init; }
}
