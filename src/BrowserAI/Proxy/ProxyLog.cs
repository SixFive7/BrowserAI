// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Proxy;

/// <summary>Log messages for the proxy.</summary>
internal static partial class ProxyLog
{
    /// <summary>How much of a text that a caller sent goes into one line, in characters. A refusal that quotes nothing long fits.</summary>
    public const int LoggedCharacters = 2_000;

    /// <summary>What a line holds of a text that a caller sent, or of a refusal that quotes one.</summary>
    /// <remarks>
    /// A call can carry a megabyte, and the log is one for every session. The answer and the session's own record have the
    /// text as a whole. The messages that take such a text shorten it themselves, so that no caller has to think of it.
    /// </remarks>
    private static string Short(string text) => text.Length <= LoggedCharacters ? text : text[..LoggedCharacters] + "...";

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Child protocol negotiated. requested={Requested} negotiated={Negotiated}")]
    public static partial void ChildProtocolNegotiated(ILogger logger, string requested, string negotiated);

    /// <summary>A result or an error had to be serialised again, because its raw frame was not captured. An error comes with the SDK's exception.</summary>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Error,
        Message = "The raw frame for caller request {CallerRequestId} was not captured, so it is being answered from a re-serialised result. Passthrough is no longer byte-identical.")]
    public static partial void VerbatimPayloadMissing(ILogger logger, string callerRequestId, Exception? exception);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Error,
        Message = "The child did not answer '{Method}' for caller request {CallerRequestId}.")]
    public static partial void ChildDidNotAnswer(ILogger logger, string method, string callerRequestId, Exception exception);

    /// <summary>A call goes to the child. <c>cancellable</c> is false when the caller's token cannot be cancelled, and a cancellation would then never reach the child.</summary>
    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Debug,
        Message = "Forwarding '{Method}' to the child as {ChildRequestId}. cancellable={Cancellable}")]
    public static partial void Forwarding(ILogger logger, string method, string childRequestId, bool cancellable);

    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Error,
        Message = "'{Method}' was not forwarded: the browser server for {Session} has gone. Nothing was sent to it.")]
    public static partial void ChildHasGone(ILogger logger, string method, string session);

    [LoggerMessage(
        EventId = 22,
        Level = LogLevel.Information,
        Message = "'{Method}' was not forwarded: the browser for {Session} was closed, and browser calls are refused until browserai_resume.")]
    public static partial void SessionWasClosed(ILogger logger, string method, string session);

    /// <summary>A call names a session that is not open here. The line has what the caller was told, as <c>SessionManager.ExplainUnknownSessionAsync</c> found it.</summary>
    public static void UnknownSession(ILogger logger, string tool, string session, bool canBeResumed)
    {
        if (logger.IsEnabled(LogLevel.Information))
        {
            var named = Short(session);
            WriteUnknownSession(logger, tool, named, canBeResumed ? "to resume it" : "why there is none to resume");
        }
    }

    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Information,
        Message = "'{Tool}' named session '{Session}', which is not open in this process; the caller was told {Told}.")]
    private static partial void WriteUnknownSession(ILogger logger, string tool, string session, string told);

    [LoggerMessage(
        EventId = 23,
        Level = LogLevel.Information,
        Message = "'{Tool}' named the session at {Session}, which another client drives right now; the call was refused and nothing was forwarded.")]
    public static partial void SessionDrivenElsewhere(ILogger logger, string tool, string session);

    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Information,
        Message = "'{Tool}' named no session; it was refused, and nothing was sent to a child.")]
    public static partial void SessionMissing(ILogger logger, string tool);

    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Information,
        Message = "'{Tool}' was refused on the session at {Session}: this build's tool-verdicts.json does not allow it to be forwarded. Nothing reached the browser.")]
    public static partial void ToolRefused(ILogger logger, string tool, string session);

    /// <summary>A call came without <c>why</c>. A warning: a client that keeps leaving it out does not read the schema.</summary>
    [LoggerMessage(
        EventId = 14,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} arrived without 'why', which its schema requires. Nothing was forwarded.")]
    public static partial void WhyMissing(ILogger logger, string tool, string session);

    /// <summary>A call was refused because its log entry could not be written, which also puts the session's ownership in doubt.</summary>
    [LoggerMessage(
        EventId = 15,
        Level = LogLevel.Error,
        Message = "'{Tool}' on the session at {Session} was not forwarded: its log entry could not be written.")]
    public static partial void LogEntryRefused(ILogger logger, string tool, string session, Exception failure);

    /// <summary>Upstream's install advice was replaced: the one answer that is not the child's own bytes.</summary>
    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} answered with upstream's 'npx @playwright/mcp install-browser' advice, which does not apply to a BrowserAI install. It was replaced, so that answer is not byte-identical.")]
    public static partial void RemediationRewritten(ILogger logger, string tool, string session);

    [LoggerMessage(
        EventId = 17,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} abandoned a page tool that had not answered. The browser server gives up on it a little later, but the page's own code may go on running; navigating the tab or closing it ends that.")]
    public static partial void PageToolAbandoned(ILogger logger, string tool, string session);

    /// <summary>A Chromium screenshot was too large to be right and was refused. The file is still in the session's output folder.</summary>
    [LoggerMessage(
        EventId = 28,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} returned a screenshot larger than Chromium captures faithfully, so it was refused and not handed over. Chromium's issue: https://issues.chromium.org/issues/41347676")]
    public static partial void ScreenshotPastChromiumsLimit(ILogger logger, string tool, string session);

    /// <summary>A session's Chromium keeps its profile in another folder than the session's. Only the person can remove the policy that does it.</summary>
    [LoggerMessage(
        EventId = 32,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} was refused: its browser keeps its profile in {Folder} and not in the session's own folder, which a Windows policy named UserDataDir does.")]
    public static partial void BrowserRunsOnAnotherProfile(ILogger logger, string tool, string session, string folder);

    /// <summary>A call waits for the session's resume to finish starting its browser, which explains a slow call.</summary>
    [LoggerMessage(
        EventId = 29,
        Level = LogLevel.Information,
        Message = "'{Tool}' on the session at {Session} waits for the session's resume to finish starting its browser before it goes on.")]
    public static partial void WaitsForTheBrowserStart(ILogger logger, string tool, string session);

    public static void ToolDoesNotExist(ILogger logger, string tool)
    {
        if (logger.IsEnabled(LogLevel.Information))
        {
            var named = Short(tool);
            WriteToolDoesNotExist(logger, named);
        }
    }

    [LoggerMessage(
        EventId = 26,
        Level = LogLevel.Information,
        Message = "'{Tool}' is not a tool this BrowserAI has; the call was refused and nothing ran.")]
    private static partial void WriteToolDoesNotExist(ILogger logger, string tool);

    public static void UnrecognisedArguments(ILogger logger, string tool, string arguments)
    {
        if (logger.IsEnabled(LogLevel.Warning))
        {
            var named = Short(arguments);
            WriteUnrecognisedArguments(logger, tool, named);
        }
    }

    [LoggerMessage(
        EventId = 27,
        Level = LogLevel.Warning,
        Message = "'{Tool}' arrived with arguments its schema does not have ({Arguments}); the call was refused and nothing ran.")]
    private static partial void WriteUnrecognisedArguments(ILogger logger, string tool, string arguments);

    public static void CallCannotBeRead(ILogger logger, string tool)
    {
        if (logger.IsEnabled(LogLevel.Warning))
        {
            var named = Short(tool);
            WriteCallCannotBeRead(logger, named);
        }
    }

    [LoggerMessage(
        EventId = 31,
        Level = LogLevel.Warning,
        Message = "'{Tool}' arrived with half a character, or with one name twice, which cannot be read; the call was refused and nothing ran.")]
    private static partial void WriteCallCannotBeRead(ILogger logger, string tool);

    /// <summary>A call was refused for what it was given or left out. In the shared log it is the only trace of one that names no open session.</summary>
    public static void CallRefused(ILogger logger, string tool, string reason)
    {
        if (logger.IsEnabled(LogLevel.Information))
        {
            var named = Short(tool);
            var why = Short(reason);
            WriteCallRefused(logger, named, why);
        }
    }

    [LoggerMessage(
        EventId = 33,
        Level = LogLevel.Information,
        Message = "'{Tool}' was refused and nothing ran: {Reason}")]
    private static partial void WriteCallRefused(ILogger logger, string tool, string reason);

    [LoggerMessage(
        EventId = 30,
        Level = LogLevel.Information,
        Message = "'{Tool}' with '{Argument}' was refused in the session at {Session}, whose '{Setting}' is on; nothing was forwarded.")]
    public static partial void ArgumentRefused(ILogger logger, string tool, string argument, string setting, string session);

    [LoggerMessage(
        EventId = 34,
        Level = LogLevel.Information,
        Message = "'{Tool}' was refused in the session at {Session}, because the person has not switched it on; nothing was forwarded.")]
    public static partial void ToolSwitchedOff(ILogger logger, string tool, string session);

    /// <summary>Without the name itself, which stands in the call's arguments and can come from a page.</summary>
    [LoggerMessage(
        EventId = 35,
        Level = LogLevel.Warning,
        Message = "'{Tool}' was refused in the session at {Session}, because a name in '{Argument}' is of a file on another computer or of a device; nothing was forwarded.")]
    public static partial void FileOnAnotherComputer(ILogger logger, string tool, string argument, string session);

    // Published versions wrote these ids for other events, so nothing may take them. ProxyLogTests reads
    // the next line.
    // RETIRED-EVENT-IDS: 10, 11, 12, 18, 19, 20, 21, 24
}
