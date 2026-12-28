// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>
/// The two MCP revisions a client may open at: <c>2025-11-25</c>, which <c>initialize</c>
/// chooses for the whole connection, and <c>2026-07-28</c>, which has no handshake and
/// whose every request says at which revision it is and who sent it.
/// </summary>
/// <remarks>
/// <para>
/// <b>The relay is the only part of BrowserAI that knows of the second.</b> The background
/// and every child speak <c>2025-11-25</c>, so a call goes to the background as the client
/// wrote it and its answer gains what the later revision requires on the way out
/// (<see cref="AnswerClientAsync"/>, <see cref="ModernResult"/>). A client that opens with
/// <c>initialize</c> meets none of this file.
/// </para>
/// <para>
/// <b>The revision of a request is settled when it arrives and kept by its id</b>, until
/// its answer goes out, so every way an answer can be given, the background's own, a
/// sentence in its place, the one an update writes, is dressed at one point and none can
/// forget to be.
/// </para>
/// <para>
/// <b>What hung on <c>initialize</c> hangs on the first request that commits the client</b>,
/// which is any but <c>server/discover</c>: who the client is, the look for a background and
/// the greeting, and the first call before a list, which counts from the relay's start.
/// <c>server/discover</c> is a probe: a client whose wait for its answer ran out sends
/// <c>initialize</c> next, and has chosen nothing before it.
/// </para>
/// </remarks>
internal sealed partial class RelayEngine
{
    /// <summary>The requests at the later revision that have not been answered, by id.</summary>
    private readonly Dictionary<RequestId, ModernRequest> _modern = [];

    /// <summary>The open subscriptions, by the id of the request that opened each, with whether it hears of a changed tool list.</summary>
    private readonly Dictionary<RequestId, bool> _subscriptions = [];

    /// <summary>How the client opened this connection.</summary>
    private Opening _opening = Opening.None;

    /// <summary>How a client opened its connection.</summary>
    private enum Opening
    {
        /// <summary>Nothing yet that chooses a revision.</summary>
        None,

        /// <summary><c>initialize</c>: every request after it is at <c>2025-11-25</c>, whatever it carries.</summary>
        Handshake,

        /// <summary>A request at <c>2026-07-28</c>: every request after it carries its own metadata, or is malformed.</summary>
        PerRequest,
    }

    /// <summary>
    /// Settles the revision of a request that has just arrived, and for one at the later
    /// revision whether it is well formed and who sent it.
    /// </summary>
    /// <param name="frame">The client's frame, of whatever kind.</param>
    /// <returns><see langword="false"/> when it was refused and must not go further.</returns>
    private async Task<bool> AdmitAsync(RelayFrame frame)
    {
        if (frame.Kind is not FrameKind.Request || frame.Id is not { } id)
        {
            return true;
        }

        if (!IsAtTheLaterRevision(frame))
        {
            // An id a cancelled request at the later revision had is this request's now.
            _ = _modern.Remove(id);
            return true;
        }

        var envelope = RequestEnvelope.Read(frame.Params);

        _modern[id] = new ModernRequest(frame.Method is RequestMethods.ToolsList, envelope.ProgressToken);

        if (!envelope.IsWellFormed)
        {
            await RefuseAsync(frame, id).ConfigureAwait(false);
            return false;
        }

        Introduce(envelope, isProbe: frame.Method is RequestMethods.ServerDiscover);
        return true;
    }

    private bool IsAtTheLaterRevision(RelayFrame frame) =>
        frame.Method is not RequestMethods.Initialize && _opening switch
        {
            Opening.Handshake => false,
            Opening.PerRequest => true,
            _ => RequestEnvelope.IsCarriedBy(frame.Params),
        };

    /// <summary>
    /// Keeps who the client says it is, and at the first request that commits it writes the
    /// <c>initialize</c> every background is greeted with and starts looking for one.
    /// </summary>
    /// <remarks>
    /// <b>The background is introduced at the revision it speaks</b>, with the client's own
    /// <c>clientInfo</c> and no capabilities: the later revision has no request from a server
    /// to a client, so there is nothing the background may ask of this one. A client that
    /// sends no <c>clientInfo</c>, which the revision allows, is introduced with an empty
    /// name, because <c>initialize</c> requires one and an empty name is what BrowserAI reads
    /// as no name. One that names itself later, or differently, is introduced to the next
    /// background, as one that sends a second <c>initialize</c> is; when it does so in a
    /// probe, the request after it is what introduces it, so the greeting and the
    /// <c>initialize</c> behind it never name two clients.
    /// </remarks>
    /// <param name="envelope">What the request says of itself.</param>
    /// <param name="isProbe">Whether it is <c>server/discover</c>, which commits nobody.</param>
    private void Introduce(RequestEnvelope envelope, bool isProbe)
    {
        _said = envelope.Client ?? _said;

        if (isProbe)
        {
            return;
        }

        var name = Text(Member(_said, "name"));
        var version = Text(Member(_said, "version"));

        if (_opening is Opening.PerRequest
            && string.Equals(name, _clientName, StringComparison.Ordinal)
            && string.Equals(version, _clientVersion, StringComparison.Ordinal))
        {
            return;
        }

        if (_opening is not Opening.PerRequest)
        {
            _opening = Opening.PerRequest;
            RelayLog.Opened(_logger, BrowserProxy.ModernCallerProtocolVersion);
        }

        _clientName = name;
        _clientVersion = version;
        _initialize = Introduction(_said);

        if (!_ending)
        {
            Classify(_clientName);
        }
    }

    /// <summary>What the client last said of itself at the later revision, a probe included.</summary>
    private JsonObject? _said;

    /// <summary>The <c>initialize</c> a background is greeted with for a client that sent none.</summary>
    /// <param name="said">The client's <c>clientInfo</c>, if it sent one.</param>
    /// <returns>The frame.</returns>
    private static RelayFrame Introduction(JsonObject? said) => RelayFrame.Read(RelayWire.Encode(new JsonRpcRequest
    {
        Id = new RequestId(0),
        Method = RequestMethods.Initialize,
        Params = new JsonObject
        {
            ["protocolVersion"] = BrowserProxy.CallerProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = said?.DeepClone() ?? new JsonObject { ["name"] = string.Empty, ["version"] = string.Empty },
        },
    }));

    /// <summary>
    /// Writes the answer to a request, at the revision the request was at: the one way an
    /// answer reaches the client.
    /// </summary>
    /// <remarks>
    /// <b>A request at the later revision that its client cancelled is answered no more</b>:
    /// that revision's stdio transport forbids any further message for it, where the older
    /// one has the client ignore a late answer.
    /// </remarks>
    /// <param name="id">The request.</param>
    /// <param name="answer">The answer, as it is written at <c>2025-11-25</c>.</param>
    /// <returns>A task that completes once it is written.</returns>
    private async Task AnswerClientAsync(RequestId id, RelayFrame answer)
    {
        if (!_modern.Remove(id, out var request))
        {
            await WriteToClientAsync(answer.Bytes).ConfigureAwait(false);
            return;
        }

        if (request.IsCancelled)
        {
            RelayLog.AnswerToACancelledCall(_logger, id);
            return;
        }

        await WriteToClientAsync(ModernResult.Of(answer, request.IsToolList)).ConfigureAwait(false);
    }

    /// <summary>
    /// Has the SDK refuse a request at the later revision that is not what that revision
    /// requires: another revision, or metadata that is missing or misshapen.
    /// </summary>
    /// <remarks>
    /// <b>The SDK's own words where it has any.</b> Metadata it fails to read it answers with an
    /// internal error and no reason, half of a surrogate pair in the client's name for one
    /// (2.5.0, measured 2026-12-25), and there the relay says what is wrong itself, as it does
    /// should the SDK ever take a request the relay could not.
    /// <para>
    /// <b>And both revisions where the SDK names one</b>, since 2026-12-26: each of its
    /// servers here knows its own revision alone, while a client that is told of the other
    /// can open with <c>initialize</c> where the list would have had it give up.
    /// </para>
    /// </remarks>
    /// <param name="frame">The request.</param>
    /// <param name="id">Its id.</param>
    /// <returns>A task that completes once it is answered.</returns>
    private async Task RefuseAsync(RelayFrame frame, RequestId id)
    {
        byte[] refusal;

        try
        {
            refusal = await _handshake.RefuseAsync(frame.Bytes, _stopping).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is JsonException or ArgumentException)
        {
            await AnswerUnreadableAsync(frame).ConfigureAwait(false);
            return;
        }

        var answer = RelayFrame.Read(refusal);
        var error = answer.IsError ? RelayFrame.Node(answer.Payload) : null;

        switch (Number(Member(error, "code")))
        {
            case (int)McpErrorCode.InvalidParams:
                break;

            case (int)McpErrorCode.UnsupportedProtocolVersion when Member(error, "data") is JsonObject data:
                data["supported"] = new JsonArray(BrowserProxy.ModernCallerProtocolVersion, BrowserProxy.CallerProtocolVersion);
                answer = RelayFrame.Read(answer.WithPayload(RelayWire.Json(error!)));
                break;

            default:
                answer = RelayFrame.Read(RelayWire.Error(
                    id,
                    (int)McpErrorCode.InvalidParams,
                    $"The metadata of this '{frame.Method}' is not what MCP {BrowserProxy.ModernCallerProtocolVersion} requires of a request, or holds text that is no text."));
                break;
        }

        await AnswerClientAsync(id, answer).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens a subscription: says first what BrowserAI honours of it, and keeps the request
    /// open until the client cancels it or the relay ends for an update.
    /// </summary>
    /// <remarks>
    /// <b>One kind of change is honoured, a changed tool list</b>, because it is the only one
    /// the relay ever tells of. The subscription is the relay's own: the background hears
    /// nothing of it, and it is no call in flight, so it never keeps the relay from agreeing
    /// to an update.
    /// </remarks>
    /// <param name="frame">The <c>subscriptions/listen</c>.</param>
    /// <param name="id">Its id, which names the subscription from here on.</param>
    /// <returns>A task that completes once it is acknowledged, or refused.</returns>
    private async Task OnListenAsync(RelayFrame frame, RequestId id)
    {
        if (RequestEnvelope.Subscriptions(frame.Params) is not { } asked)
        {
            // The relay's own words: the SDK answers a request it cannot read with an
            // internal error and no reason (2.5.0, seen 2026-12-25).
            await AnswerClientAsync(id, RelayFrame.Read(RelayWire.Error(
                id,
                (int)McpErrorCode.InvalidParams,
                $"'{RequestMethods.SubscriptionsListen}' needs 'notifications', an object that names what to hear of."))).ConfigureAwait(false);
            return;
        }

        var hearsOfTools = asked.ToolsListChanged is true;
        var honoured = new JsonObject();

        if (hearsOfTools)
        {
            honoured["toolsListChanged"] = true;
        }

        _subscriptions[id] = hearsOfTools;

        await WriteToClientAsync(RelayWire.Notification(
            NotificationMethods.SubscriptionsAcknowledgedNotification,
            new JsonObject { ["_meta"] = Naming(id), ["notifications"] = honoured })).ConfigureAwait(false);
    }

    /// <summary>Tells the client that the tool list may have changed, where it takes such a notification.</summary>
    /// <remarks>
    /// At <c>2025-11-25</c> a server sends it to every client. At <c>2026-07-28</c> it goes
    /// out on each subscription that asked for it and to nobody else.
    /// </remarks>
    /// <returns>Whether it was sent, which the refusal beside it says to the model.</returns>
    private async Task<bool> AnnounceTheListAsync()
    {
        if (_opening is not Opening.PerRequest)
        {
            await WriteToClientAsync(RelayWire.Notification(NotificationMethods.ToolListChangedNotification, null)).ConfigureAwait(false);
            return true;
        }

        var sent = false;

        foreach (var (id, hearsOfTools) in _subscriptions)
        {
            if (hearsOfTools)
            {
                sent = true;
                await WriteToClientAsync(RelayWire.Notification(
                    NotificationMethods.ToolListChangedNotification,
                    new JsonObject { ["_meta"] = Naming(id) })).ConfigureAwait(false);
            }
        }

        return sent;
    }

    /// <summary>
    /// Ends every open subscription with an answer, which tells the client that the relay
    /// ended it and did not break, and then with the cancellation the revision requires.
    /// </summary>
    /// <remarks>
    /// <b>In that order, since 2026-12-26</b> (previously the answer alone). The revision asks
    /// for each on a page of its own and says nothing of the order. Claude Code 2.1.358 takes
    /// the pair in this order for the graceful end it takes the answer alone for, and in the
    /// other one it records an error, because the cancellation has ended the subscription the
    /// answer is for
    /// ([kb](../../../internals/kb/mcp/protocol.md#both-revisions-served----measured-2026-12-25)).
    /// </remarks>
    /// <returns>A task that completes once each is answered.</returns>
    private async Task CloseTheSubscriptionsAsync()
    {
        foreach (var id in _subscriptions.Keys.ToList())
        {
            _ = _subscriptions.Remove(id);
            await AnswerClientAsync(id, RelayFrame.Read(RelayWire.Result(id, new JsonObject { ["_meta"] = Naming(id) }))).ConfigureAwait(false);
            await WriteToClientAsync(RelayWire.Notification(
                NotificationMethods.CancelledNotification,
                new JsonObject { ["requestId"] = Value(id), ["reason"] = "BrowserAI is updating and this server is ending." })).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What the background sends of its own accord to a client at the later revision:
    /// progress on a call that runs, and nothing else.
    /// </summary>
    /// <remarks>
    /// That revision has no request from a server to a client, and a client hears only what
    /// it asked for. BrowserAI's background sends neither today, so what is refused here is
    /// a change nobody planned, and it is logged.
    /// </remarks>
    /// <param name="frame">The background's request or notification.</param>
    /// <returns>A task that completes once it is passed on, answered or dropped.</returns>
    private async Task OnBackgroundTrafficForTheLaterRevisionAsync(RelayFrame frame)
    {
        if (frame.Kind is FrameKind.Notification && frame.Method is NotificationMethods.ProgressNotification)
        {
            // Of a call that has been answered or cancelled the client hears no more.
            if (RelayFrame.IdMember(frame.Params, "progressToken"u8) is { } token
                && _modern.Values.Any(request => !request.IsCancelled && request.ProgressToken == token))
            {
                await WriteToClientAsync(frame.Bytes).ConfigureAwait(false);
            }

            return;
        }

        RelayLog.NoPlaceAtTheRevision(_logger, frame.Method!, BrowserProxy.ModernCallerProtocolVersion);

        if (frame.Id is { } id)
        {
            _link?.Send(RelayWire.Error(id, (int)McpErrorCode.MethodNotFound, $"This relay's client speaks MCP {BrowserProxy.ModernCallerProtocolVersion}, which has no '{frame.Method}' from a server."));
        }
    }

    /// <summary>Forgets what the background will never answer now, once its connection has gone.</summary>
    private void ForgetTheCancelled()
    {
        foreach (var (id, request) in _modern)
        {
            if (request.IsCancelled)
            {
                _ = _modern.Remove(id);
            }
        }
    }

    private static JsonObject Naming(RequestId subscription) => new() { [MetaKeys.SubscriptionId] = Value(subscription) };

    private static JsonValue Value(RequestId id) =>
        id.Id is long number ? JsonValue.Create(number) : JsonValue.Create(id.ToString());

    /// <summary>One request at the later revision that has not been answered.</summary>
    /// <param name="isToolList">Whether it is <c>tools/list</c>, whose answer says how long it may be kept.</param>
    /// <param name="progressToken">The token it gave for progress, if it wants any.</param>
    private sealed class ModernRequest(bool isToolList, RequestId? progressToken)
    {
        public bool IsToolList { get; } = isToolList;

        public RequestId? ProgressToken { get; } = progressToken;

        /// <summary>Whether its client cancelled it while the background was at work on it.</summary>
        public bool IsCancelled { get; set; }
    }
}
