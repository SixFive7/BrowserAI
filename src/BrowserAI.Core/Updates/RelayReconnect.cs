// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>What the person has to do in one client once an update has ended its relay.</summary>
/// <remarks>
/// Measured at Claude Code 2.1.358: VS Code's extension and <c>claude -p</c> start a dead stdio
/// server again at their next call. The one in a terminal starts it again only within the turn it
/// ended in, and refuses its tools from the next turn on. Codex does not start it again. How to
/// check it again is in <c>internals/facts/ai-apps.md</c>.
/// </remarks>
internal enum RelayReconnect
{
    /// <summary>Nothing: the client starts BrowserAI again at its next call, as VS Code's Claude Code and <c>claude -p</c> do.</summary>
    None,

    /// <summary>Claude Code in a terminal: the person runs <c>/mcp</c>, picks BrowserAI and chooses Reconnect.</summary>
    McpReconnect,

    /// <summary>Codex: BrowserAI comes back only in a new conversation.</summary>
    NewConversation,

    /// <summary>The client did not say enough to tell which of the three it is.</summary>
    Unknown,
}
