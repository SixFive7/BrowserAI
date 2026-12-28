// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI;

/// <summary>
/// How long each MCP client waits for a server, to start and for one tool call, declared
/// once.
/// </summary>
/// <remarks>
/// <para>
/// <b>One of the named classes of the numbers index</b>, decision F3 of the one-binary
/// build. The clients' limits are in it because the maintainer asked for them with R,
/// in his words of 2026-10-08 verbatim: <i>"About the timeouts: Do all these timeouts
/// work within both the claude or codex timeouts? And if they differ do the timeouts
/// differ? Add them to our numbers list we discussed earlier."</i>
/// None of these numbers is BrowserAI's. Each was read or measured in the client, and
/// the client may change it in any release, so each has a row in
/// <see href="../../internals/kb/numbers.md">the numbers index</see> that says where it came from
/// and how to establish it again. <c>NumbersIndexTests</c> holds the rows and the
/// members against each other in both directions.
/// </para>
/// <para>
/// <b>Two of the relay's bounds are derived from the tool-call limits.</b>
/// <c>RelayConstants.HangBound</c> is <see cref="StricterToolCall"/> halved, which the
/// maintainer accepted on 2026-10-08 ("r ok") on the ground that a number inside Codex's
/// limit is inside Claude Code's too. <c>RelayConstants.AnswerWithin</c>, how long any call
/// waits for an answer, is <see cref="DeepSeekHarnessToolCall"/> less a margin.
/// <i>Corrected 2026-12-28 (previously "The relay's two bounds are half of the stricter
/// tool-call limit", of <c>RelayConstants.HoldBound</c> and
/// <c>RelayConstants.HangBound</c>)</i>: the hold is <c>RelayConstants.AnswerWithin</c> since
/// that day, 250.
/// </para>
/// <para>
/// <b>The two limits on a first turn are read by no code.</b> The relay answers the
/// handshake and the tool list from the binary, so nothing BrowserAI waits on is derived
/// from them; they are here so that the index can hold them, and what a client does with a
/// server that misses one is in the rows. <i>Corrected 2026-12-28 (previously "The four
/// start limits are read by no code")</i>: <c>RelayConstants.FirstListBound</c> is the
/// longer of the two limits on a start.
/// </para>
/// </remarks>
internal static class ClientLimits
{
    /// <summary>
    /// Codex's default limit on one tool call: 300 s, read in its source at 0.155 and
    /// 0.160 (<c>rmcp_client.rs:104</c> and <c>:106</c>), and measured to the end at
    /// 0.178.0-alpha.5 on 2026-12-21, where a call held 330 s was given up at 300.014 s
    /// and the server was then sent <c>notifications/cancelled</c> for it.
    /// <i>Corrected 2026-12-21 (previously "and never measured to the end").</i>
    /// </summary>
    public static TimeSpan CodexToolCall { get; } = TimeSpan.FromSeconds(300);

    /// <summary>
    /// How long Claude Code waits for a stdio server's answer to one call before it
    /// abandons the call: 30 minutes, read in its binary at 2.1.288 and never measured
    /// to the end.
    /// </summary>
    public static TimeSpan ClaudeCodeToolCall { get; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// DeepSeek Harness's default limit on one tool call: 60 s, read in its source and
    /// measured on 2026-12-28, where a call that took 67 s was given up at 60.0 s. The work
    /// may go on, and nobody hears how it ends.
    /// </summary>
    /// <remarks>
    /// The shortest of the three clients', and the one <c>RelayConstants.AnswerWithin</c> is
    /// derived from. <see cref="StricterToolCall"/> does not read it: the hang bound of the
    /// relay is about when a background is called hung, and no call waits that long for an
    /// answer any more.
    /// </remarks>
    public static TimeSpan DeepSeekHarnessToolCall { get; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The shorter of the two tool-call limits, which one set of relay bounds for both
    /// clients is derived from.
    /// </summary>
    public static TimeSpan StricterToolCall { get; } = CodexToolCall < ClaudeCodeToolCall ? CodexToolCall : ClaudeCodeToolCall;

    /// <summary>
    /// Codex's default limit on each start of a server, from its launch to the answer to
    /// <c>initialize</c>: 30 s, measured at 0.155 and 0.160 on 2026-10-03. At
    /// 0.178.0-alpha.5, measured on 2026-12-21, a server that refused <c>server/discover</c>
    /// and had not answered within it was started a second time and reported failed at
    /// 60.03 to 60.06 s, so one that never answers fails at twice this.
    /// <i>Corrected 2026-12-21 (previously "on a server's start").</i>
    /// </summary>
    public static TimeSpan CodexStartup { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long Claude Code waits for a server registered through
    /// <c>--mcp-config</c> before its first request goes out without it: 30 s, measured
    /// at 2.1.288 on 2026-10-04.
    /// </summary>
    public static TimeSpan ClaudeCodeStartup { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long Codex lets a server that is not <c>required</c> start before a turn
    /// goes to the model without its tools: 1 s from the turn's start, read in its
    /// source at 0.155 and 0.160.
    /// </summary>
    public static TimeSpan CodexFirstTurnGrace { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long Claude Code waits for a server registered at user scope, as RegisterAI
    /// registers BrowserAI, before its first turn goes without the server's tools: 2 s,
    /// read in its binary at 2.1.288.
    /// </summary>
    public static TimeSpan ClaudeCodeFirstTurnWait { get; } = TimeSpan.FromSeconds(2);
}
