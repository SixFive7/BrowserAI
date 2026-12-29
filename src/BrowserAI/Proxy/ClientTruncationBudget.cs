// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Proxy;

/// <summary>How long a text for a model may be before the client cuts it, in UTF-16 characters.</summary>
/// <remarks>
/// <para>
/// Claude Code cuts each tool description and the server's instructions at a limit of their own, wherever that falls, and
/// puts <c>[truncated]</c> behind it. BrowserAI is told nothing, so a text that is too long has to fail the build.
/// </para>
/// <para>
/// Measured by reading what the client sends to the API. It counts characters and not bytes, for each string by itself:
/// there is no limit for a whole tool or for all of them together. internals/kb/mcp/protocol.md says how to measure it again.
/// </para>
/// </remarks>
internal static class ClientTruncationBudget
{
    /// <summary>The limit for the server's instructions and for a tool's description.</summary>
    /// <remarks>Claude Code 2.1.234 cuts what is longer than 2,048, and 2.1.326 what is longer than 4,096. This is the lower one.</remarks>
    public const int Characters = 2048;

    /// <summary>BrowserAI's own limit for the description of a parameter.</summary>
    /// <remarks>
    /// Claude Code (2.1.234) does not cut these. The limit is there in case it starts to: the description of <c>session</c>
    /// is on every upstream tool, so one long text would be cut everywhere.
    /// </remarks>
    public const int ParameterDescriptionCharacters = Characters;

    /// <summary>The longest error result that Claude Code and Codex hand a model whole. Every refusal stays under it.</summary>
    /// <remarks>
    /// Claude Code 2.1.288 and Codex 0.160.0 pass 10,100 characters whole and cut the middle out of 12,000. The longest refusal
    /// is the one for an unknown argument, which carries the tool's whole definition.
    /// </remarks>
    public const int ErrorResultCharacters = 10_000;
}
