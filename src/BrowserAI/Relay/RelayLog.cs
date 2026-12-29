// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>Source-generated log messages for the relay.</summary>
/// <remarks>
/// A record names a frame by its method and its id, and never carries its <c>params</c>, <c>result</c> or
/// <c>error</c> or any environment variable: those are the client's data, and a Claude Code server's environment
/// holds the secret token of a messaging socket. The one error that is quoted is the background's refusal of a
/// connection without a first message, which is a fixed sentence of BrowserAI's own.
/// </remarks>
internal static partial class RelayLog
{
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Relay: connected to the background, which answered as pid {BackgroundPid}.")]
    public static partial void Connected(ILogger logger, int? backgroundPid);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Warning,
        Message = "Relay: the background refused this relay's greeting, for the reason it calls {Refusal}.")]
    public static partial void Refused(ILogger logger, string refusal);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Warning,
        Message = "Relay: the background's pipe closed with {Outstanding} call(s) outstanding.")]
    public static partial void Disconnected(ILogger logger, int outstanding);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Error,
        Message = "Relay: the background answered no liveness probe for {Seconds} s, so {Calls} call(s) were answered with the hang sentence; nothing was stopped.")]
    public static partial void Hung(ILogger logger, double seconds, int calls);

    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Information,
        Message = "Relay: the background answered again, so it is no longer reported hung.")]
    public static partial void HangCleared(ILogger logger);

    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Information,
        Message = "Relay: answered call {Id} without the background, because {Reason}.")]
    public static partial void AnsweredWithoutTheBackground(ILogger logger, RequestId id, string reason);

    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Information,
        Message = "Relay: told the background it is ready to end for an update; its countdown ran out at {IdleAt}.")]
    public static partial void Agreed(ILogger logger, DateTimeOffset idleAt);

    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Information,
        Message = "Relay: the client sent a message after the relay agreed to end, so the agreement was withdrawn.")]
    public static partial void Withdrawn(ILogger logger);

    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Information,
        Message = "Relay: the background called the update off; {Count} held message(s) are passed on in order.")]
    public static partial void CalledOff(ILogger logger, int count);

    [LoggerMessage(
        EventId = 10,
        Level = LogLevel.Warning,
        Message = "Relay: ending for an update (now: {Now}); {Answered} call(s) answered with the update sentence.")]
    public static partial void EndingForAnUpdate(ILogger logger, bool now, int answered);

    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Information,
        Message = "Relay: the client closed its input, so the relay ends.")]
    public static partial void ClientWentAway(ILogger logger);

    [LoggerMessage(
        EventId = 12,
        Level = LogLevel.Warning,
        Message = "Relay: a {Bytes}-byte frame from the client could not be read as JSON-RPC.")]
    public static partial void UnreadableClientFrame(ILogger logger, int bytes);

    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Warning,
        Message = "Relay: a {Bytes}-byte frame from the background could not be read as JSON-RPC and was dropped.")]
    public static partial void UnreadableBackgroundFrame(ILogger logger, int bytes);

    [LoggerMessage(
        EventId = 14,
        Level = LogLevel.Error,
        Message = "Relay: asking why there is no background failed, so the task is reported as unknown.")]
    public static partial void ExplainFailed(ILogger logger, Exception? exception);

    [LoggerMessage(
        EventId = 15,
        Level = LogLevel.Warning,
        Message = "Relay: looking for the background failed, and it is looked for again.")]
    public static partial void LookFailed(ILogger logger, Exception? exception);

    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Warning,
        Message = "Relay: the background sent '{Method}', which this relay does not know.")]
    public static partial void UnknownBackgroundMethod(ILogger logger, string method);

    [LoggerMessage(
        EventId = 17,
        Level = LogLevel.Warning,
        Message = "Relay: the client's output could not be written, so the relay ends.")]
    public static partial void ClientOutputFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 18,
        Level = LogLevel.Information,
        Message = "Relay: the client cancelled call {Id}, which nothing had answered, so it is dropped with no answer.")]
    public static partial void HeldCallCancelled(ILogger logger, RequestId id);

    [LoggerMessage(
        EventId = 19,
        Level = LogLevel.Information,
        Message = "Relay: the background answered call {Id} after the relay had answered it, so the late answer was dropped.")]
    public static partial void LateAnswerDropped(ILogger logger, RequestId id);

    [LoggerMessage(
        EventId = 20,
        Level = LogLevel.Warning,
        Message = "Relay: a request the relay answers itself got no answer: {Method}.")]
    public static partial void HandshakeUnanswered(ILogger logger, string method);

    [LoggerMessage(
        EventId = 21,
        Level = LogLevel.Information,
        Message = "Relay: ended ({Reason}); the background's pipe is closed.")]
    public static partial void Ended(ILogger logger, RelayEnding reason);

    /// <summary>The classifier failed, logged by its exception's type and code.</summary>
    /// <remarks>Never its message: the classifier reads the client's command line and environment, and a message could carry either.</remarks>
    [LoggerMessage(
        EventId = 22,
        Level = LogLevel.Warning,
        Message = "Relay: telling what this client needs after an update failed ({ExceptionType}, {HResult}), so its greeting says Unknown.")]
    public static partial void ClassifyFailed(ILogger logger, string exceptionType, int hresult);

    /// <summary>The background refused this connection because its first message did not come in time.</summary>
    /// <remarks>
    /// 23 to 25 are taken: <c>FinderLog</c> and <c>RelayModeLog</c> write under the same category, and
    /// <c>ProcessLogTests</c> wants every line of a category to have an id of its own.
    /// </remarks>
    [LoggerMessage(
        EventId = 26,
        Level = LogLevel.Warning,
        Message = "Relay: the background refused this connection, for the reason it calls {Refusal}: {Sentence}")]
    public static partial void ClosedForNoFirstMessage(ILogger logger, string refusal, string sentence);

    /// <summary>The relay's client holds this relay's own list, by the record, so its first call before a list was not refused.</summary>
    [LoggerMessage(
        EventId = 27,
        Level = LogLevel.Information,
        Message = "Relay: the client was answered this same tool list by build {Build} at {ListedAt}, so its first call before a list is not refused.")]
    public static partial void ListedTheSameToolList(ILogger logger, string build, DateTimeOffset listedAt);

    /// <summary>The record of the list this client was answered could not be written; logged like <see cref="ClassifyFailed"/>.</summary>
    [LoggerMessage(
        EventId = 28,
        Level = LogLevel.Warning,
        Message = "Relay: the record of the tool list this client was answered could not be written ({ExceptionType}, {HResult}); the relay it starts next reads the record as it was before.")]
    public static partial void ToolListNotRecorded(ILogger logger, string exceptionType, int hresult);

    /// <summary>The record of the list this client was last answered could not be read, so it counts as none; logged like <see cref="ClassifyFailed"/>.</summary>
    [LoggerMessage(
        EventId = 29,
        Level = LogLevel.Warning,
        Message = "Relay: the record of the tool list this client was last answered could not be read ({ExceptionType}, {HResult}), so it counts as none.")]
    public static partial void ToolListRecordUnread(ILogger logger, string exceptionType, int hresult);

    /// <summary>The client chose the MCP revision of this connection: by <c>initialize</c>, or by its first request that carries its own metadata.</summary>
    /// <remarks>One line per connection, so that BrowserAI's own log says at which revision real clients open.</remarks>
    [LoggerMessage(
        EventId = 30,
        Level = LogLevel.Information,
        Message = "Relay: the client opened at MCP revision {Revision}.")]
    public static partial void Opened(ILogger logger, string revision);

    /// <summary>The background sent the client something its MCP revision has no place for, so it was not passed on.</summary>
    [LoggerMessage(
        EventId = 31,
        Level = LogLevel.Warning,
        Message = "Relay: the background sent '{Method}', which has no place at the client's MCP revision {Revision}, so it was not passed on.")]
    public static partial void NoPlaceAtTheRevision(ILogger logger, string method, string revision);

    /// <summary>The background answered a call its client had cancelled, at a revision that forbids an answer then.</summary>
    [LoggerMessage(
        EventId = 32,
        Level = LogLevel.Debug,
        Message = "Relay: the background answered call {Id} after the client had cancelled it, so the answer was dropped.")]
    public static partial void AnswerToACancelledCall(ILogger logger, RequestId id);

    /// <summary>The relay is at Below Normal processor and Low disk priority from here on.</summary>
    /// <remarks>The relay's first record gives the priorities it was started with, which without this line would look like the ones it keeps.</remarks>
    [LoggerMessage(
        EventId = 33,
        Level = LogLevel.Information,
        Message = "Relay: at low processor and disk priority from here on, because {Because}.")]
    public static partial void GaveWay(ILogger logger, string because);

    [LoggerMessage(
        EventId = 34,
        Level = LogLevel.Warning,
        Message = "Relay: Windows refused this relay low processor or disk priority (0x{Status:X8}), so it keeps the one it was started with.")]
    public static partial void GivingWayRefused(ILogger logger, int status);

    [LoggerMessage(
        EventId = 35,
        Level = LogLevel.Warning,
        Message = "Relay: the record of the tool list this client was last answered could not be read within {Seconds} s, so it counts as none.")]
    public static partial void ToolListRecordSlow(ILogger logger, double seconds);

    [LoggerMessage(
        EventId = 36,
        Level = LogLevel.Information,
        Message = "Relay: the result that wait {Id} was for came after the relay had answered that wait, so it goes to the next wait for it.")]
    public static partial void LateResultKept(ILogger logger, RequestId id);

    [LoggerMessage(
        EventId = 37,
        Level = LogLevel.Warning,
        Message = "Relay: a request from the client was refused, because its id is neither a string nor a whole number of 64 bits.")]
    public static partial void IdRefused(ILogger logger);
}
