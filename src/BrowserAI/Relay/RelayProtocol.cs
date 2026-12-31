// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Relay;

/// <summary>The names only a relay and the background speak to each other.</summary>
/// <remarks>
/// <para>
/// Everything on the pipe is newline-delimited JSON-RPC 2.0 in UTF-8. What does not start with
/// <see cref="MethodPrefix"/> is MCP. A relay passes nothing under the prefix to its client: an unknown
/// request is answered <c>-32601</c> and an unknown notification is dropped.
/// </para>
/// <para>
/// The greeting is a relay's first frame on a connection:
/// <c>{"build":..., "relayPid":..., "clientPid":... or null, "client":{"name":..., "version":...},
/// "reconnect":"None"|"McpReconnect"|"NewConversation"|"Unknown", "folder":..., "dataRoot":...,
/// "idleAt":"ISO 8601, UTC"}</c>, with <c>"conversation"</c> and <c>"window"</c> when they were read
/// (<see cref="ConversationFacts"/>). The background answers <c>{"build":..., "pid":...}</c>, or an
/// error whose <c>message</c> is a sentence for the model and whose <c>data.refusal</c> is one of the
/// refusal kinds below. After an answer the relay replays its client's <c>initialize</c> under an id of
/// its own, sends <c>notifications/initialized</c>, and passes calls on.
/// </para>
/// <para>
/// The countdown travels as a moment, <c>{"idleAt":...}</c>, in <see cref="Activity"/> and
/// <see cref="Withdraw"/>. For an update the background asks <see cref="ReadyToEnd"/>, is answered
/// <c>{"ready":true,"idleAt":...}</c> or <c>{"ready":false,"idleAt":...,"callInFlight":true|false}</c>,
/// and sends <see cref="CalledOff"/> or <see cref="End"/>, the second with
/// <c>{"now":true|false,"version":...}</c>.
/// </para>
/// <para>Liveness is MCP's own <c>ping</c>, sent by the relay while a call is outstanding.</para>
/// </remarks>
internal static class RelayProtocol
{
    public const string MethodPrefix = Background.BackgroundPipe.MethodPrefix;

    /// <summary>The relay's greeting, a request.</summary>
    public const string Hello = MethodPrefix + "hello";

    /// <summary>The relay's countdown moved, a notification.</summary>
    public const string Activity = MethodPrefix + "activity";

    /// <summary>The relay's client sent something after the relay agreed to end, so the update is off; a notification.</summary>
    public const string Withdraw = MethodPrefix + "withdraw";

    /// <summary>When a call reached the relay, a notification sent just before every call.</summary>
    /// <remarks>
    /// <c>{"requestId":&lt;the call's id, as the client wrote it&gt;,"at":&lt;whole milliseconds&gt;,"number":&lt;its
    /// place among the messages read from the client&gt;}</c>. The moment is on the clock of
    /// <see cref="Runtime.AwakeClock.OfThisPc"/>, which every process of the PC reads the same.
    /// The clock of <see cref="RelayConstants.AnswerWithin"/> starts when the call reaches the relay, and
    /// only the relay knows when that was. The background works out how long the call has waited when it begins
    /// with it, so that the time in the relay's queue and in the pipe counts too. The number says whether the call was sent
    /// after its client had an answer (<see cref="ResultReceived"/>).
    /// </remarks>
    public const string Arrived = MethodPrefix + "arrived";

    /// <summary>The background's next answer to a call counts only once the client has it, and the relay is asked to say so; a notification sent just before that answer.</summary>
    /// <remarks>
    /// <c>{"requestId":&lt;the call's id&gt;}</c>. It is sent before a result that is kept, because that can be fetched
    /// once, and before a warning that holds a call back, because the same call then goes through. Only the relay knows
    /// whether its client still waited for the answer: a call that the relay answered itself gets no second one.
    /// </remarks>
    public const string KeptResult = MethodPrefix + "kept-result";

    /// <summary>Whether the relay's client got the answer that <see cref="KeptResult"/> announced; a notification.</summary>
    /// <remarks>
    /// <c>{"requestId":&lt;the call's id&gt;,"received":true|false,"read":&lt;a number&gt;}</c>. It goes out before anything
    /// the client sends after it has read the answer, so that the same call sent again to run anew is not taken for a
    /// repeat. <c>read</c> is the number of the last message that the relay had read from its client by then: a call up to
    /// that number (<see cref="Arrived"/>) can have been sent before the client had this answer.
    /// </remarks>
    public const string ResultReceived = MethodPrefix + "result-received";

    /// <summary>The background's question whether the relay may end for an update, a request.</summary>
    public const string ReadyToEnd = MethodPrefix + "ready-to-end";

    /// <summary>The background calls the update off, so each relay releases what it held; a notification.</summary>
    public const string CalledOff = MethodPrefix + "called-off";

    /// <summary>The background commits the update and tells the relay to end, a notification.</summary>
    public const string End = MethodPrefix + "end";

    /// <summary>A refusal of the greeting: the relay and the background are different builds.</summary>
    public const string RefusedForTheBuild = "build";

    /// <summary>A refusal of the greeting: the relay serves a data root the background does not.</summary>
    public const string RefusedForTheDataRoot = "dataRoot";

    /// <summary>A refusal of the greeting: an update is installing.</summary>
    public const string RefusedForAnUpdate = "updating";

    /// <summary>A refusal of the greeting: the background has decided to stop.</summary>
    public const string RefusedWhileStopping = "stopping";

    /// <summary>
    /// A refusal of a connection whose first message did not come within
    /// <see cref="RelayConstants.HangBound"/>: an error with a null id, because nothing was asked. The
    /// background closes the connection after it.
    /// </summary>
    public const string RefusedForNoFirstMessage = "firstMessage";
}
