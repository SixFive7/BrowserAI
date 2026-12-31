// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Relay;

/// <summary>Every time the relay waits on, each with where it comes from.</summary>
/// <remarks>
/// Each one has a row in the numbers index (<c>internals/facts/numbers.md</c>). There is one set for all
/// clients, derived from the strictest limit each bound has to stay inside, in <see cref="ClientLimits"/>.
/// </remarks>
internal static class RelayConstants
{
    /// <summary>What an answer keeps free of the shortest limit a client puts on one call.</summary>
    /// <remarks>It covers the difference between the client's clock and the relay's, and the answer's way back.</remarks>
    public static TimeSpan AnswerMargin { get; } = TimeSpan.FromSeconds(15);

    /// <summary>How long after it reached the relay every call has an answer: 45 s.</summary>
    /// <remarks>
    /// The answer is the call's own result, or <c>still_running</c> with the value under which
    /// <c>browserai_wait_for_result</c> gets it. It stays inside
    /// <see cref="ClientLimits.DeepSeekHarnessToolCall"/>, the shortest limit of the clients, because
    /// BrowserAI writes no limit into any client.
    /// </remarks>
    public static TimeSpan AnswerWithin { get; } = ClientLimits.DeepSeekHarnessToolCall - AnswerMargin;

    /// <summary>How long past <see cref="AnswerWithin"/> the relay leaves a background that is alive to answer a call itself.</summary>
    /// <remarks>
    /// Only the background knows the value that <c>still_running</c> carries, so its answer has to win
    /// from the relay's own, also on a busy PC, where its timer runs late. The relay's own answer still
    /// comes 5 s inside <see cref="ClientLimits.DeepSeekHarnessToolCall"/>. A background that is silent for
    /// <see cref="SilentAfter"/> is not waited for.
    /// </remarks>
    public static TimeSpan AnswerGrace { get; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a call is held while there is no background.</summary>
    /// <remarks>A held call is a call, so it has the same bound. The background appears in that time at sign-in and after an update.</remarks>
    public static TimeSpan HoldBound { get; } = AnswerWithin;

    /// <summary>How long the background may leave every liveness probe unanswered before it is reported hung: 150 s.</summary>
    /// <remarks>
    /// Half of the 300 s Codex gives a call, and forgiving on purpose. Nothing is ended when it runs out:
    /// calls are answered with a sentence that sends the person to the log. A single call does not wait
    /// this long, because it has the relay's own answer at <see cref="AnswerWithin"/>.
    /// </remarks>
    public static TimeSpan HangBound { get; } = ClientLimits.StricterToolCall / 2;

    /// <summary>How often the relay asks the background whether it is alive while a call is outstanding.</summary>
    /// <remarks>Fifteen probes fit in one <see cref="HangBound"/>, so one slow answer never decides anything.</remarks>
    public static TimeSpan ProbeInterval { get; } = TimeSpan.FromSeconds(10);

    /// <summary>How long the background may leave its probes unanswered before the relay answers a call at <see cref="AnswerWithin"/> itself.</summary>
    public static TimeSpan SilentAfter { get; } = ProbeInterval * 2;

    /// <summary>How often the relay looks for the background while it holds a call.</summary>
    /// <remarks>
    /// This is the longest wait the relay adds of its own once the background is up. The background serves
    /// its pipe about 150 ms after its task is run, so a slower pace would be the larger part of the
    /// wait. A look costs one failed pipe open.
    /// </remarks>
    public static TimeSpan LookWhileHolding { get; } = TimeSpan.FromMilliseconds(100);

    /// <summary>How often the relay looks for the background while it holds nothing.</summary>
    /// <remarks>Nothing waits on these looks, because the relay answers the handshake and the tool list itself.</remarks>
    public static TimeSpan LookWhileIdle { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How long after the client's last message a relay counts as in use, and holds updates: 10 minutes.</summary>
    /// <remarks>
    /// Every message except <c>ping</c> restarts it. When it runs out nothing happens to the relay. An
    /// agent can change the browsers' countdowns, and never this one.
    /// </remarks>
    public static TimeSpan IdleCountdown { get; } = TimeSpan.FromMinutes(10);

    /// <summary>How long a relay keeps the processor and disk priority its client gave it when no <c>tools/list</c> comes.</summary>
    /// <remarks>
    /// The longer of the clients' limits on a server's start. The relay keeps its priority for the first
    /// list, because on a busy machine a process at low priority answers it late; a client that has not
    /// asked by then has given the start up, or asks for no list.
    /// </remarks>
    public static TimeSpan FirstListBound { get; } =
        ClientLimits.CodexStartup > ClientLimits.ClaudeCodeStartup ? ClientLimits.CodexStartup : ClientLimits.ClaudeCodeStartup;

    /// <summary>How long the first call of a client that has not listed waits for the record of the list it was last answered.</summary>
    /// <remarks>
    /// The relay starts to read the record before it reads the client's first message, so only a disk that
    /// hangs or is very busy gets here. A client whose record is not there in time is refused once, as one
    /// without a record. The relay answers nothing else meanwhile, and the call still has most of
    /// <see cref="AnswerWithin"/> left.
    /// </remarks>
    public static TimeSpan RecordedListBound { get; } = TimeSpan.FromSeconds(10);

    /// <summary>After how long in the relay's queue the background is told that a call had waited.</summary>
    /// <remarks>
    /// The background answers a call at <see cref="AnswerWithin"/> from when it comes there, and may be
    /// <see cref="AnswerGrace"/> late with that. Less than this is a small part of that room and not worth a message for
    /// every call.
    /// </remarks>
    public static TimeSpan WaitWorthTelling { get; } = TimeSpan.FromSeconds(1);

    /// <summary>The least time between two activity reports to the background.</summary>
    /// <remarks>
    /// The countdowns are shown to the second, so nobody can see a finer change, and a burst of messages
    /// costs one report a second. The last value of a burst is always sent.
    /// </remarks>
    public static TimeSpan ActivityReportGap { get; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a relay that ends waits until what it still had to tell the background is written.</summary>
    /// <remarks>
    /// The background reads all the time, so this runs out only when the background hangs. Claude Code ends a server by
    /// force a second or more after it has closed the server's input, and the relay is gone well before that.
    /// </remarks>
    public static TimeSpan LastWordsBound { get; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How long a client at MCP revision <c>2026-07-28</c> may keep the tool list without asking again: not at all.</summary>
    /// <remarks>
    /// That revision requires an answer. The list belongs to the build that answers it, and the next relay
    /// may be another build, so with any longer time a client may call from a list that has gone.
    /// </remarks>
    public static TimeSpan ToolListTimeToLive { get; } = TimeSpan.Zero;
}
