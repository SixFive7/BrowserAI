// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Proxy;

namespace BrowserAI.Sessions;

/// <summary>The sentence that says why a session's browser was last closed, and when.</summary>
/// <remarks>
/// Written once here, so that the refusal of a closed session, a resume, <c>browserai_catch_up</c>
/// and the session's log all say the same. A close by the reader's own connection reads as this
/// conversation's. The agents one Claude Code conversation starts share its connection, so they
/// cannot be told apart; the call's own reason is quoted for that.
/// </remarks>
internal static class CloseReasons
{
    /// <summary>
    /// The tool name that BrowserAI's own closes carry in the session's log. No tool, and spelled
    /// so that nobody reads it as one.
    /// </summary>
    public const string LogRowTool = "(browser closed)";

    /// <summary>
    /// What a visible window's idle close adds to its reason: such a window closes only once the
    /// person's input in it has stopped too.
    /// </summary>
    public const string NobodyUsedTheWindow = "nobody had used its window either";

    /// <summary>
    /// What the sentence of a close adds when the browser was asked to close and did not say that it
    /// had: its server ended, answered with an error, or did not answer in time.
    /// </summary>
    public const string NotConfirmed =
        "The browser did not confirm that it closed, so what it had not yet written to disk may be lost.";

    /// <summary>The sentence for a close this process saw happen.</summary>
    /// <param name="closure">The close.</param>
    /// <param name="asking">
    /// The connection the sentence is for, or <c>null</c> when it is for the record.
    /// </param>
    public static string Of(SessionClosure closure, CallerConnection? asking)
    {
        ArgumentNullException.ThrowIfNull(closure);

        // A model knows a conversation by its client and folder, and never by a pid.
        var client = closure.Cause is SessionCloseCause.Caller or SessionCloseCause.SettingsChanged && asking is not null && closure.ClosedBy is { } by
            ? ReferenceEquals(by, asking) ? "this conversation" : $"another conversation ({by.Conversation()})"
            : null;

        return Of(closure.Recorded, closure.At, closure.IdlePeriod, client);
    }

    /// <summary>The sentence for a close read back from the record.</summary>
    public static string Of(Statement<RecordedClose> close)
    {
        ArgumentNullException.ThrowIfNull(close);

        return Of(close.Value, close.At, idlePeriod: null, client: null);
    }

    /// <summary>
    /// Whether BrowserAI made the close itself and the browser confirmed it, so that everything was
    /// written.
    /// </summary>
    public static bool WasACleanClose(SessionClosure closure)
    {
        ArgumentNullException.ThrowIfNull(closure);

        return !closure.Unconfirmed && IsBrowserAIsOwn(closure.Cause);
    }

    /// <summary>Whether a close with this cause was BrowserAI's own.</summary>
    private static bool IsBrowserAIsOwn(SessionCloseCause cause) =>
        cause is SessionCloseCause.Idle or SessionCloseCause.Caller or SessionCloseCause.SettingsChanged
            or SessionCloseCause.Stopped or SessionCloseCause.Updating or SessionCloseCause.Failed or SessionCloseCause.ServerShutDown
            or SessionCloseCause.SignOut;

    private static string Of(RecordedClose close, DateTimeOffset at, TimeSpan? idlePeriod, string? client)
    {
        var when = SessionErrors.When(at);
        var why = close.Why is { Length: > 0 } said ? $", which gave the reason \"{said}\"" : string.Empty;

        // Who made the call. Nothing when the record names nobody.
        var from = client is not null ? $" from {client}" : close.By is { Length: > 0 } recorded ? $" from a conversation ({recorded})" : string.Empty;

        var sentence = close.Cause switch
        {
            // Kept short, because every refusal of a closed session quotes it.
            SessionCloseCause.Idle =>
                $"BrowserAI closed this session's browser at {when} because no call had named the session for {SessionErrors.Duration(idlePeriod)}{(close.Detail is { } nobody ? $", and {nobody}" : string.Empty)}.",

            // The session, because `browserai_close` records this before it asks whether a browser
            // is open.
            SessionCloseCause.Caller =>
                $"This session was closed at {when} by a {SessionToolSurface.Close} call{from}{why}.",

            // A resume that asks for other settings closes the session cleanly, with or without a
            // browser, and opens it again with them.
            SessionCloseCause.SettingsChanged =>
                $"This session was closed at {when} to open again with new settings, for a {SessionToolSurface.Resume} call{from}{why}.",

            SessionCloseCause.WindowClosed =>
                $"A person closed this session's browser window at {when}: the browser exited cleanly, and BrowserAI had not asked it to close.",

            SessionCloseCause.LastTabClosed =>
                $"This session's browser exited at {when} after browser_tabs closed its last tab.",

            SessionCloseCause.BrowserEnded =>
                $"This session's browser exited on its own at {when}, cleanly, and BrowserAI had not asked it to close.",

            SessionCloseCause.BrowserCrashed =>
                $"This session's browser ended at {when} with exit code {ExitCodeText(close.ExitCode)}, which a crash or a kill leaves; BrowserAI had not asked it to close.",

            SessionCloseCause.ServerEnded =>
                $"This session's browser server was found ended at {when}, and its browser with it; BrowserAI had not ended it.",

            // These name the session and not its browser: the background records them for every
            // session it closes, with or without a browser. Older records hold this cause for an
            // update and for a stop by a person, so the sentence stays true of those.
            SessionCloseCause.Stopped =>
                $"BrowserAI closed this session at {when} because it was asked to stop.",

            SessionCloseCause.Updating =>
                $"BrowserAI closed this session at {when} to install an update.",

            SessionCloseCause.Failed =>
                $"BrowserAI closed this session at {when} because it ended on a failure, which its log names.",

            SessionCloseCause.SignOut =>
                $"BrowserAI closed this session at {when} because Windows was signing out or shutting down.",

            // Only a host that a client's own server owns records this. The product starts none;
            // the tests do.
            SessionCloseCause.ServerShutDown =>
                $"BrowserAI closed this session's browser at {when} because the BrowserAI holding it shut down when its client{(close.By is { } gone ? $", {gone}," : string.Empty)} went away.",

            SessionCloseCause.Released =>
                $"BrowserAI let this session go at {when} because the client driving it{(close.By is { } left ? $", {left}," : string.Empty)} went away and there was nothing to keep{(close.Detail is { } detail ? $": {detail}" : string.Empty)}.",

            SessionCloseCause.Unrecorded =>
                $"No close was recorded after this session was last opened, at {SessionErrors.When(close.OpenedAt ?? at)}: the BrowserAI holding it ended without closing it, which a kill, a crash, a sign-out or the machine stopping does. It was last used at {when}.",

            _ =>
                $"This session's browser was closed at {when} for a reason this build of BrowserAI cannot read{(close.Detail is { } unknown ? $": {unknown}" : string.Empty)}.",
        };

        return close.Unconfirmed ? $"{sentence} {NotConfirmed}" : sentence;
    }

    /// <summary>
    /// An exit code as every sentence says it, for example <c>-1073741819 (0xC0000005)</c>, or
    /// <c>unknown</c>.
    /// </summary>
    internal static string ExitCodeText(int? exitCode) =>
        exitCode is { } code
            ? $"{code.ToString(CultureInfo.InvariantCulture)} (0x{unchecked((uint)code).ToString("X8", CultureInfo.InvariantCulture)})"
            : "unknown";
}
