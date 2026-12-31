// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>The client's half: what arrives on its input, and everything written to its output.</summary>
internal sealed partial class RelayEngine
{
    private RelayFrame? _initialize;
    private string? _clientName;
    private string? _clientVersion;
    private RelayReconnect _reconnect = RelayReconnect.Unknown;
    private ConversationFacts? _conversation;
    private string? _window;
    private bool _clientGone;

    /// <summary>Whether this connection has asked for the tool list since its last <c>initialize</c>.</summary>
    private bool _listed;

    /// <summary>
    /// Whether the first call before a list has been decided since the last <c>initialize</c>: refused
    /// once, or passed on because the client holds this list.
    /// </summary>
    private bool _staleListDecided;

    /// <summary>The record of the list this client was last answered, read when the relay starts.</summary>
    private Task<ListedToolList?>? _recordedList;

    /// <summary>Whether this relay has started writing that record.</summary>
    private bool _listRecorded;

    /// <summary>That write, once started, for the relay's end to wait for.</summary>
    private Task? _recording;

    /// <summary>Whether this relay has given way to other programs, or was refused it.</summary>
    private bool _gaveWay;

    private JsonObject Tools => field ??= _toolList();

    /// <summary>The tool list's result as <c>tools/list</c> answers it at <c>2025-11-25</c>, encoded once.</summary>
    private byte[] ToolsResult => field ??= RelayWire.Json(Tools);

    /// <summary>The digest that names this relay's list in the record.</summary>
    /// <remarks>Of the older revision's bytes at either revision, so that a client which listed at one and calls at the other holds the same list.</remarks>
    private string ListDigest => field ??= ToolListDigest.Of(ToolsResult);

    /// <summary>What every tool in the list takes, for the refusals that name every tool.</summary>
    private ToolSignatures Signatures => field ??= ToolSignatures.From(Tools);

    private static bool IsPing(RelayFrame frame) =>
        frame.Kind is FrameKind.Request && frame.Method is RequestMethods.Ping;

    private static JsonNode? Member(JsonNode? node, string name) => WireJson.Member(node, name);

    private static string? Text(JsonNode? node) => WireJson.Text(node);

    /// <summary>Handles one client frame.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="at">When it arrived.</param>
    /// <param name="held">Whether an update agreement held it until now. It has been counted as activity already then.</param>
    /// <returns>A task that completes once the frame is handled.</returns>
    private async Task OnClientFrameAsync(RelayFrame frame, DateTimeOffset at, bool held)
    {
        if (CancelledBy(frame) is { } cancelled)
        {
            _ = _cancelsWaiting.TryRemove(cancelled, out _);
        }

        // Every message counts as activity except `ping`: a client that pings an idle server to keep it
        // alive would otherwise hold every update for ever.
        if (!held && !IsPing(frame))
        {
            Activity();
        }

        if (frame.Kind is FrameKind.InvalidRequest)
        {
            RelayLog.IdRefused(_logger);
            await WriteToClientAsync(RelayWire.InvalidRequest(frame.NumericId, RelayErrors.IdNotTaken())).ConfigureAwait(false);
            return;
        }

        // The revision is settled once, when the frame arrives, and kept by its id: a frame that an update
        // agreement held is handled at the revision it arrived at.
        if (!held && !await AdmitAsync(frame).ConfigureAwait(false))
        {
            return;
        }

        if (_ending)
        {
            await AnswerAfterTheEndAsync(frame).ConfigureAwait(false);
            return;
        }

        switch (frame.Kind)
        {
            case FrameKind.Request:
                await OnClientRequestAsync(frame, at).ConfigureAwait(false);
                break;

            case FrameKind.Notification:
                await OnClientNotificationAsync(frame, at).ConfigureAwait(false);
                break;

            case FrameKind.Response:
                // The client answering something the background asked it.
                PassOnOrDrop(frame, at);
                break;

            default:
                await AnswerUnreadableAsync(frame).ConfigureAwait(false);
                break;
        }
    }

    private async Task OnClientRequestAsync(RelayFrame frame, DateTimeOffset at)
    {
        if (frame.Id is not { } id)
        {
            return;
        }

        switch (frame.Method)
        {
            case RequestMethods.Initialize:
                await OnInitializeAsync(frame).ConfigureAwait(false);
                break;

            case RequestMethods.ToolsList:
                // Set on arrival: the question is whether the client asked, not whether an answer went out.
                _listed = true;
                await AnswerToolListAsync(id).ConfigureAwait(false);
                break;

            case RequestMethods.ToolsCall:
                await OnToolsCallAsync(frame, id, at).ConfigureAwait(false);
                break;

            case RequestMethods.SubscriptionsListen when _modern.ContainsKey(id):
                await OnListenAsync(frame, id).ConfigureAwait(false);
                break;

            default:
                await AnswerLocallyAsync(frame).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>Answers <c>initialize</c> itself, keeps it for every background this relay will greet, and starts looking for one.</summary>
    private async Task OnInitializeAsync(RelayFrame frame)
    {
        _initialize = frame;
        _said = null;

        // Whatever came before it, a probe at the later revision included.
        _opening = Opening.Handshake;
        _subscriptions.Clear();
        var parameters = RelayFrame.Node(frame.Params);
        var revision = BrowserProxy.RevisionFor(parameters);
        RelayLog.Opened(_logger, revision);

        var client = Member(parameters, "clientInfo");
        _clientName = Text(Member(client, "name"));
        _clientVersion = Text(Member(client, "version"));

        // A second handshake on the same connection asks the stale-list question again.
        _listed = false;
        _staleListDecided = false;

        await AnswerLocallyAsync(frame).ConfigureAwait(false);

        // After the answer and never in front of it, because the client's first turn waits on the handshake.
        // The look follows the classification, because the greeting carries what that says.
        Classify(_clientName);
    }

    /// <summary>
    /// Reads, on the thread pool, what this client needs once an update has ended its relay, where it keeps
    /// its conversation, and its VS Code window.
    /// </summary>
    private void Classify(string? clientName) =>
        _ = Beside(
            Task.Run(() => _readClient(clientName), CancellationToken.None),
            reading => Post(new Classified(reading)));

    /// <summary>Keeps what was read about the client, for the next greeting, and makes the first look.</summary>
    private async Task OnClassifiedAsync(Task<ClientReading> reading)
    {
        if (reading.IsCompletedSuccessfully)
        {
            var read = await reading.ConfigureAwait(false);

            _reconnect = read.Reconnect;
            _conversation = read.Conversation;
            _window = read.Window;
        }
        else
        {
            if (_logger.IsEnabled(LogLevel.Warning) && reading.Exception?.InnerException is { } failure)
            {
                RelayLog.ClassifyFailed(_logger, failure.GetType().Name, failure.HResult);
            }

            _reconnect = RelayReconnect.Unknown;
            _conversation = null;
            _window = null;
        }

        if (_phase is LinkPhase.NotLooking)
        {
            Look();
        }
    }

    /// <summary>The name the greeting carries for what a client needs after an update.</summary>
    private static string NameOf(RelayReconnect reconnect) => reconnect switch
    {
        RelayReconnect.None => nameof(RelayReconnect.None),
        RelayReconnect.McpReconnect => nameof(RelayReconnect.McpReconnect),
        RelayReconnect.NewConversation => nameof(RelayReconnect.NewConversation),
        _ => nameof(RelayReconnect.Unknown),
    };

    /// <summary>Answers <c>tools/list</c> from the list built into the binary, and records that the client was answered it.</summary>
    private async Task AnswerToolListAsync(RequestId id)
    {
        await AnswerClientAsync(id, RelayFrame.Read(RelayWire.Verbatim(id, ToolsResult))).ConfigureAwait(false);
        GiveWay("the client has its tool list");

        // An answer that could not be written gave the client no list.
        if (!_clientGone)
        {
            RecordTheList();
        }
    }

    /// <summary>No <c>tools/list</c> came in <see cref="RelayConstants.FirstListBound"/>.</summary>
    private Task OnFirstListTimer()
    {
        GiveWay("no tool list was asked for in the time a client gives a start");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Puts this process at Below Normal processor and Low disk priority, once in its life: after its first
    /// answer to <c>tools/list</c>, or at the bound when none was asked for.
    /// </summary>
    /// <remarks>A refusal by Windows is logged and not tried again: a relay at its first priorities works as well.</remarks>
    /// <param name="because">Why now, for the log.</param>
    private void GiveWay(string because)
    {
        if (_gaveWay)
        {
            return;
        }

        _gaveWay = true;
        Disarm(RelayTimer.FirstList);

        var status = _giveWay();

        if (status is 0)
        {
            RelayLog.GaveWay(_logger, because);
        }
        else
        {
            RelayLog.GivingWayRefused(_logger, status);
        }
    }

    /// <summary>
    /// Records, once in this relay's life, that its client was answered the tool list, for the relay that
    /// client starts next.
    /// </summary>
    /// <remarks>
    /// It runs after the answer and off the loop, so the client's next frame never waits on a disk. A write
    /// that fails is logged and not made again, and the file store removes the record it could not
    /// replace. Only an answered <c>tools/list</c> writes, because a call changes nothing the client holds.
    /// </remarks>
    private void RecordTheList()
    {
        if (_listRecorded)
        {
            return;
        }

        _listRecorded = true;

        var listed = new ListedToolList(ListDigest, _facts.Build, WallNow);

        // Kept with the line in the log, because the relay's end waits for both.
        _recording = Beside(
            Task.Run(() => _toolListRecord.WriteAsync(listed), CancellationToken.None),
            writing =>
            {
                if (writing.Exception?.InnerException is { } failure)
                {
                    RelayLog.ToolListNotRecorded(_logger, failure.GetType().Name, failure.HResult);
                }
            });
    }

    /// <summary>Waits for the record's write, when this relay started one.</summary>
    /// <remarks>
    /// The write waits out a program that has the record open, for as long as every record does. After an update's end the
    /// client is still there and can send a call that nobody reads, so then the relay does not wait that long: without the
    /// record, the client's first call to the next relay is refused once.
    /// </remarks>
    private async Task RecordingFinishedAsync(TimeSpan bound)
    {
        if (_recording is { } recording)
        {
            await recording.WaitAsync(bound, _clock).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>
    /// One tool call: refused once if this connection never listed, answered in place for a hung
    /// background, held for an update agreement, passed on, or held for a background that is not there.
    /// </summary>
    /// <param name="frame">The call, as the client wrote it.</param>
    /// <param name="id">Its id.</param>
    /// <param name="at">When it arrived.</param>
    /// <returns>A task that completes once it is handled.</returns>
    private async Task OnToolsCallAsync(RelayFrame frame, RequestId id, DateTimeOffset at)
    {
        // Read leniently: here the name only labels a sentence, and the background refuses one that is
        // not a string.
        var tool = ToolOf(frame);

        if (await RefuseAStaleListAsync(id, tool).ConfigureAwait(false))
        {
            return;
        }

        // Before the agreement: a background that hung during one settles nothing, so holding the call
        // would only make it wait.
        if (_hung)
        {
            await AnswerInPlaceAsync(id, RelayErrors.Hung(tool, wasPassedOn: false, LogOfTheHang, _facts.DeveloperStart), "the background is not answering").ConfigureAwait(false);
            return;
        }

        if (_agreed)
        {
            _deferred.Add(new Deferred(frame, at));
            ArmAnswerTimer();
            return;
        }

        switch (_phase)
        {
            case LinkPhase.Ready:
                PassOn(frame, id, tool, at);
                break;

            case LinkPhase.Greeting or LinkPhase.Replaying:
                Hold(frame, id, tool, at);
                break;

            default:
                Hold(frame, id, tool, at);
                ExplainUnlessAsked();
                break;
        }
    }

    /// <summary>Refuses, once, the first call of a client that has not asked for the tool list since its handshake.</summary>
    /// <remarks>
    /// <para>
    /// Claude Code 2.1.281 and 2.1.358 start a dead stdio server again and call a tool without asking for
    /// the list, so the client calls from a list that another build of BrowserAI may have given it. The
    /// refusal is what recovers the turn; the next call goes through. The list-changed notification goes
    /// first, so that a client which acts on it has it before the refusal.
    /// </para>
    /// <para>
    /// A client whose record says it was last answered this relay's own list, byte for byte, is not
    /// refused. No record, or one that cannot be read, leaves the refusal.
    /// </para>
    /// <para>
    /// At MCP revision <c>2026-07-28</c> there is no handshake to count from, so the question is asked once
    /// in the relay's life.
    /// </para>
    /// <para>
    /// The call does not reach the background, so an open session that it names has no row of it. The log has it.
    /// </para>
    /// </remarks>
    /// <param name="id">The call.</param>
    /// <param name="tool">The tool it named.</param>
    /// <returns><see langword="true"/> when the call was refused and must not go further.</returns>
    private async Task<bool> RefuseAStaleListAsync(RequestId id, string tool)
    {
        if (_listed || _staleListDecided)
        {
            return false;
        }

        _staleListDecided = true;

        var recorded = await RecordedListAsync().ConfigureAwait(false);

        if (recorded is not null && string.Equals(recorded.Digest, ListDigest, StringComparison.Ordinal))
        {
            RelayLog.ListedTheSameToolList(_logger, recorded.Build, recorded.ListedAt);
            return false;
        }

        var announced = await AnnounceTheListAsync().ConfigureAwait(false);

        await AnswerInPlaceAsync(
            id,
            SessionErrors.ToolListPredatesThisServer(tool, _facts.Build, _clientName, Signatures, announced),
            recorded is null
                ? "the connection never asked for the tool list, and no list its client was answered is recorded"
                : "the connection never asked for the tool list, and the one its client was last answered differs from this relay's").ConfigureAwait(false);

        return true;
    }

    /// <summary>Starts reading the record of the list this client was last answered, off the loop, before any frame of the client's is read.</summary>
    private Task<ListedToolList?> ReadTheRecord()
    {
        var reading = Task.Run(() => _toolListRecord.ReadAsync(), CancellationToken.None);

        _ = Beside(reading);

        return reading;
    }

    /// <summary>
    /// What the record said, once its read has finished. A read that failed, or that takes longer than
    /// <see cref="RelayConstants.RecordedListBound"/>, is logged and counts as no record.
    /// </summary>
    private async Task<ListedToolList?> RecordedListAsync()
    {
        if (_recordedList is not { } reading)
        {
            return null;
        }

        // Bounded, because the relay answers nothing else while it waits here.
        await ((Task)reading).WaitAsync(RelayConstants.RecordedListBound, _clock).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        if (!reading.IsCompleted)
        {
            RelayLog.ToolListRecordSlow(_logger, RelayConstants.RecordedListBound.TotalSeconds);
            return null;
        }

        if (!reading.IsCompletedSuccessfully)
        {
            if (reading.Exception?.InnerException is { } failure)
            {
                RelayLog.ToolListRecordUnread(_logger, failure.GetType().Name, failure.HResult);
            }

            return null;
        }

        return await reading.ConfigureAwait(false);
    }

    private async Task OnClientNotificationAsync(RelayFrame frame, DateTimeOffset at)
    {
        if (frame.Method is NotificationMethods.InitializedNotification)
        {
            // The SDK's server is told, and the background gets the relay's own when it is greeted.
            await AnswerLocallyAsync(frame).ConfigureAwait(false);
            return;
        }

        if (CancelledBy(frame) is { } cancelled && DropAnUnansweredCall(cancelled))
        {
            return;
        }

        PassOnOrDrop(frame, at);
    }

    /// <summary>The request that a message cancels, or <see langword="null"/> for any other message.</summary>
    private static RequestId? CancelledBy(RelayFrame frame) =>
        frame is { Kind: FrameKind.Notification, Method: NotificationMethods.CancelledNotification }
            ? RelayFrame.IdMember(frame.Params, "requestId"u8)
            : null;

    /// <summary>
    /// Drops a cancelled call that nothing has answered yet, with no answer, as MCP has it; or forgets a
    /// passed-on one, whose cancellation then goes on to the background.
    /// </summary>
    /// <param name="id">The call that the client's <c>notifications/cancelled</c> names.</param>
    /// <returns><see langword="true"/> when the cancellation was used up here.</returns>
    private bool DropAnUnansweredCall(RequestId id)
    {
        if (_subscriptions.Remove(id))
        {
            // The relay's own subscription: no answer, and nothing for the background to hear of.
            _ = _modern.Remove(id);
            return true;
        }

        var held = _held.FindIndex(call => call.Id == id);

        if (held >= 0)
        {
            _held.RemoveAt(held);
            _ = _modern.Remove(id);
            ArmHoldTimer();
            RelayLog.HeldCallCancelled(_logger, id);
            return true;
        }

        var deferred = _deferred.FindIndex(waiting => waiting.Frame.Kind is FrameKind.Request && waiting.Frame.Id == id);

        if (deferred >= 0)
        {
            _deferred.RemoveAt(deferred);
            _ = _modern.Remove(id);
            RelayLog.HeldCallCancelled(_logger, id);
            return true;
        }

        if (_awaitingExplanation.Remove(id))
        {
            _ = _modern.Remove(id);
            RelayLog.HeldCallCancelled(_logger, id);
            return true;
        }

        if (_forwarded.Remove(id))
        {
            if (_modern.TryGetValue(id, out var request))
            {
                request.IsCancelled = true;
            }

            UpdateProbing();
        }

        return false;
    }

    /// <summary>
    /// Passes a client notification or answer on when the relay is connected, holds it while the relay has
    /// agreed to end, and drops it otherwise.
    /// </summary>
    private void PassOnOrDrop(RelayFrame frame, DateTimeOffset at)
    {
        if (_agreed)
        {
            _deferred.Add(new Deferred(frame, at));
            return;
        }

        if (_phase is LinkPhase.Ready)
        {
            _link?.Send(frame.Bytes);
        }
    }

    /// <summary>Answers a frame through the handshake: the SDK's own server, in memory.</summary>
    private async Task AnswerLocallyAsync(RelayFrame frame)
    {
        byte[]? answer;

        try
        {
            answer = frame.Id is { } asked && _modern.ContainsKey(asked)
                ? await _handshake.AnswerModernAsync(frame.Bytes, _stopping).ConfigureAwait(false)
                : await _handshake.AnswerAsync(frame.Bytes, _stopping).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is JsonException or ArgumentException)
        {
            // The relay could read the frame and the SDK could not: the client is answered as for a frame
            // nobody can read.
            await AnswerUnreadableAsync(frame).ConfigureAwait(false);
            return;
        }

        if (answer is not null && frame.Id is { } id)
        {
            await AnswerClientAsync(id, RelayFrame.Read(answer)).ConfigureAwait(false);
        }
        else if (frame.Kind is FrameKind.Request)
        {
            RelayLog.HandshakeUnanswered(_logger, frame.Method ?? "<none>");
        }
    }

    /// <summary>Answers a frame that is not a JSON-RPC message, when it carries an id to answer.</summary>
    private async Task AnswerUnreadableAsync(RelayFrame frame)
    {
        RelayLog.UnreadableClientFrame(_logger, frame.Bytes.Length);

        var id = frame.Id
            ?? (JsonLines.TryRecoverRequestId(new ReadOnlySequence<byte>(frame.Bytes), out var recovered) ? recovered : null);

        if (id is { } answerable)
        {
            // An error is the same at either revision, and an unreadable frame was never admitted at one, so
            // its id may be that of another request still waiting.
            if (frame.Kind is FrameKind.Request)
            {
                _ = _modern.Remove(answerable);
            }

            await WriteToClientAsync(RelayWire.Error(answerable, (int)McpErrorCode.ParseError, RelayErrors.UnreadableFrame())).ConfigureAwait(false);
        }
    }

    /// <summary>Answers a call in the background's place, with a sentence.</summary>
    /// <param name="id">The call.</param>
    /// <param name="sentence">The sentence.</param>
    /// <param name="reason">Why, for the log, which names the call by its id alone.</param>
    /// <returns>A task that completes once the answer is written.</returns>
    private async Task AnswerInPlaceAsync(RequestId id, string sentence, string reason)
    {
        RelayLog.AnsweredWithoutTheBackground(_logger, id, reason);
        await AnswerClientAsync(id, RelayFrame.Read(RelayWire.ToolError(id, sentence))).ConfigureAwait(false);
    }

    /// <summary>Writes one frame to the client. A client whose output cannot be written has gone, so the relay ends.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="beforeItsEnd">Done before the client can have all of it (<see cref="RelayLines.WriteAsync"/>).</param>
    private async Task WriteToClientAsync(ReadOnlyMemory<byte> frame, Action? beforeItsEnd = null)
    {
        if (_clientGone)
        {
            return;
        }

        try
        {
            await RelayLines.WriteAsync(_clientOutput, frame, CancellationToken.None, beforeItsEnd).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException or NotSupportedException)
        {
            _clientGone = true;
            RelayLog.ClientOutputFailed(_logger, failure);
            _end ??= new RelayEnd(RelayEnding.ClientWentAway, null);
        }
    }
}
