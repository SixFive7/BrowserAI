// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Proxy;

/// <summary>
/// The AI apps BrowserAI has words of its own for, by the name each sends as <c>clientInfo.name</c>
/// in <c>initialize</c>.
/// </summary>
/// <remarks>
/// The names are read from each client's own <c>initialize</c> request and never derived from the
/// product's name: Codex calls itself <c>codex-mcp-client</c>. They hold for Claude Code 2.1.281,
/// Codex 0.155 and DeepSeek Harness 0.4. A client that changes its name gets the words for an
/// unknown client, and nothing fails.
/// </remarks>
internal static class KnownClients
{
    /// <summary>What Claude Code calls itself.</summary>
    public const string ClaudeCode = "claude-code";

    /// <summary>What the MCP client of the Codex CLI calls itself.</summary>
    public const string Codex = "codex-mcp-client";

    /// <summary>What the MCP client of DeepSeek Harness calls itself.</summary>
    public const string DeepSeekHarness = "dsh-mcp-client";

    /// <summary>What DeepSeek Harness calls itself while a person has it test a server.</summary>
    public const string DeepSeekHarnessProbe = "dsh-mcp-probe";

    /// <summary>
    /// What a person calls the app a client belongs to, or <see langword="null"/> for a client
    /// BrowserAI does not know.
    /// </summary>
    public static string? AppOf(string? clientName) =>
        Matches(clientName, ClaudeCode) ? "Claude Code"
        : Matches(clientName, Codex) ? "Codex"
        : ServesTheWholeApp(clientName) ? "DeepSeek Harness"
        : null;

    /// <summary>
    /// Whether one connection serves every conversation of the app. Such a connection is named after
    /// the app alone, because its folder is the app's own and its version is its MCP client's.
    /// </summary>
    public static bool ServesTheWholeApp(string? clientName) => Matches(clientName, DeepSeekHarness) || Matches(clientName, DeepSeekHarnessProbe);

    /// <summary>
    /// Whether a client is the one named. Case does not matter, so that a change of capitals does not
    /// make a client unknown.
    /// </summary>
    /// <param name="clientName">What the client put in <c>clientInfo.name</c>, if anything.</param>
    /// <param name="known">One of the constants on this type.</param>
    /// <returns><see langword="true"/> when they are the same client.</returns>
    public static bool Matches(string? clientName, string known) =>
        clientName is { Length: > 0 } && string.Equals(clientName, known, StringComparison.OrdinalIgnoreCase);
}
