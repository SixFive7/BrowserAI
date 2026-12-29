// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>What a resume's start of the browser found.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Tabs">The tabs, as the child listed them last.</param>
/// <param name="ClosedTheBlankPage">Whether Playwright's blank page was closed.</param>
/// <param name="Unreachable">
/// The <see cref="UpstreamTab.Index"/> of every tab on Firefox's error page.
/// </param>
/// <param name="Failure">Why the browser did not start, in one line, or <c>null</c>.</param>
/// <param name="ServerEnded">Whether the browser server ended with a start that failed.</param>
internal sealed record BrowserStart(
    BrowserStartOutcome Outcome,
    IReadOnlyList<UpstreamTab> Tabs,
    bool ClosedTheBlankPage,
    IReadOnlyList<int> Unreachable,
    string? Failure,
    bool ServerEnded);
