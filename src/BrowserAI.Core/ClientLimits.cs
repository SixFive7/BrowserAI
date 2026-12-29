// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI;

/// <summary>How long each MCP client waits for a server: for its start, and for one tool call.</summary>
/// <remarks>
/// <para>
/// None of these numbers is BrowserAI's. Each was read or measured in the client, which may change it in
/// any release. <c>internals/kb/numbers.md</c> has a row for each, with where it comes from and how to
/// check it again, and <c>NumbersIndexTests</c> holds the rows to the members.
/// </para>
/// <para>
/// The relay's bounds are derived from them: <c>RelayConstants.HangBound</c> from
/// <see cref="StricterToolCall"/>, <c>RelayConstants.AnswerWithin</c> from
/// <see cref="DeepSeekHarnessToolCall"/> and <c>RelayConstants.FirstListBound</c> from the two limits on
/// a start. No code reads the two limits on a first turn, because the relay answers the handshake and the
/// tool list from the binary; they are here so that the index holds them.
/// </para>
/// </remarks>
internal static class ClientLimits
{
    /// <summary>
    /// Codex's default limit on one tool call: 300 s, read in its source at 0.155 and 0.160
    /// (<c>rmcp_client.rs</c>) and measured at 0.178.0-alpha.5. There a call held for 330 s was given up at
    /// 300.014 s, and the server was then sent <c>notifications/cancelled</c> for it.
    /// </summary>
    public static TimeSpan CodexToolCall { get; } = TimeSpan.FromSeconds(300);

    /// <summary>
    /// How long Claude Code waits for a stdio server's answer to one call: 30 minutes, read in its binary at
    /// 2.1.288 and never measured to the end.
    /// </summary>
    public static TimeSpan ClaudeCodeToolCall { get; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// DeepSeek Harness's default limit on one tool call: 60 s, read in its source and measured at
    /// 0.4.0-rc.1, where a call that took 67 s was given up at 60.06 s. The work may go on, and nobody hears
    /// how it ends.
    /// </summary>
    /// <remarks>
    /// It is the shortest of the three, so <c>RelayConstants.AnswerWithin</c> is derived from it.
    /// <see cref="StricterToolCall"/> leaves it out, because that one decides when a background counts as
    /// hung, and no call waits that long for an answer.
    /// </remarks>
    public static TimeSpan DeepSeekHarnessToolCall { get; } = TimeSpan.FromSeconds(60);

    /// <summary>The shorter of Codex's and Claude Code's limits on one tool call.</summary>
    public static TimeSpan StricterToolCall { get; } = CodexToolCall < ClaudeCodeToolCall ? CodexToolCall : ClaudeCodeToolCall;

    /// <summary>
    /// Codex's default limit on each start of a server, from its launch to the answer to <c>initialize</c>:
    /// 30 s, measured at 0.155 and 0.160. At 0.178.0-alpha.5 a server that refused <c>server/discover</c> and
    /// did not answer in time was started a second time, and reported failed after 60.03 to 60.06 s, so one
    /// that never answers fails at twice this limit.
    /// </summary>
    public static TimeSpan CodexStartup { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long Claude Code holds its first request for a server registered through <c>--mcp-config</c>:
    /// 30 s, measured at 2.1.288. After that the request goes out without the server.
    /// </summary>
    public static TimeSpan ClaudeCodeStartup { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long Codex lets a server that is not <c>required</c> start before a turn goes to the model without
    /// its tools: 1 s from the turn's start, read in its source at 0.155 and 0.160.
    /// </summary>
    public static TimeSpan CodexFirstTurnGrace { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long Claude Code waits for a server registered at user scope, as RegisterAI registers BrowserAI,
    /// before its first turn goes without the server's tools: 2 s, read in its binary at 2.1.288.
    /// </summary>
    public static TimeSpan ClaudeCodeFirstTurnWait { get; } = TimeSpan.FromSeconds(2);
}
