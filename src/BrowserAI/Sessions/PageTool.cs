// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>
/// One tool that the page in a session's current tab offers, as the child's <c>tools/list</c> gives
/// it.
/// </summary>
/// <param name="WireName">
/// The name the child answers to: <c>webmcp_</c> and a cleaned copy of what the page called the
/// tool.
/// </param>
/// <param name="Title">
/// The tool's name as the page spells it, in the field where upstream puts it
/// (<c>annotations.title</c>, <c>@playwright/mcp</c> 0.0.88).
/// </param>
internal sealed record PageTool(string WireName, string? Title);
