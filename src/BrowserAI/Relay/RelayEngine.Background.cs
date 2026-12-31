// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using BrowserAI.Protocol;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>The background's half: finding it, greeting it, passing calls to it, and noticing when it stops answering.</summary>
internal sealed partial class RelayEngine
{
    private readonly Dictionary<RequestId, Forwarded> _forwarded = [];

    /// <summary>The calls the relay answered in the background's place, whose own answers are dropped when they come.</summary>
    private readonly HashSet<RequestId> _answeredByRelay = [];

    /// <summary>The calls whose next answer carries a result that the background keeps until it hears what became of it.</summary>
    private readonly HashSet<RequestId> _keptResults = [];

    /// <summary>The requests whose cancellation was read from the client and still waits for its turn in the queue.</summary>
    private readonly ConcurrentDictionary<RequestId, byte> _cancelsWaiting = new();

    /// <summary>Held while a message of the client is read, noted and counted, so that whoever asks for the count waits for a message that has come.</summary>
    private readonly Lock _reading = new();

    /// <summary>The number of the message read last from the client (<see cref="RelayFrame.Number"/>). Read and written under <see cref="_reading"/>.</summary>
    private long _lastRead;

    private readonly HashSet<RequestId> _probes = [];

    private LinkPhase _phase = LinkPhase.NotLooking;
    private BackgroundLink? _link;
    private int _epoch;
    private int? _backgroundPid;
    private RequestId? _helloId;
    private RequestId? _replayId;
    private DateTimeOffset _lookAt;

    private bool _probing;
    private bool _hung;
    private long _probeCount;
    private DateTimeOffset _lastLife;
    private DateTimeOffset _lastLifeOnTheWall;
    private DateTimeOffset _nextProbeAt;

    /// <summary>Where the relay stands with its background.</summary>
    private enum LinkPhase
    {
        /// <summary>No <c>initialize</c> yet, so there is no greeting to replay and the relay does not look.</summary>
        NotLooking,

        /// <summary>No background; the next look is armed.</summary>
        Looking,

        /// <summary>The finder is trying the pipe.</summary>
        Connecting,

        /// <summary>The pipe is open and the greeting is not yet answered.</summary>
        Greeting,

        /// <summary>The greeting was accepted, and the client's replayed <c>initialize</c> is not yet answered.</summary>
        Replaying,

        /// <summary>Calls are passed on.</summary>
        Ready,
    }

    /// <summary>Whether the background is to be asked whether it is alive.</summary>
    /// <remarks>It is also asked while it is reported hung or in doubt, so that its first answer clears that.</remarks>
    private bool WantsProbes =>
        _link is not null && (_hung || _doubted || _forwarded.Count > 0 || _phase is LinkPhase.Greeting or LinkPhase.Replaying);

    /// <summary>Asks the finder for the pipe, on the thread pool.</summary>
    private void Look()
    {
        _phase = LinkPhase.Connecting;

        var stopping = _stopping;

        _ = Beside(
            Task.Run(() => _finder.TryConnectAsync(stopping), CancellationToken.None),
            attempt => Post(new LookFinished(attempt)));
    }

    /// <summary>Arms the next look, sooner while a call is held.</summary>
    private void ScheduleLook()
    {
        _phase = LinkPhase.Looking;
        _lookAt = Now + (_held.Count > 0 ? RelayConstants.LookWhileHolding : RelayConstants.LookWhileIdle);
        Arm(RelayTimer.Look, _lookAt);
    }

    /// <summary>Brings the next look forward when a call has just become held.</summary>
    private void LookSooner()
    {
        if (_phase is LinkPhase.Looking && _lookAt > Now + RelayConstants.LookWhileHolding)
        {
            _lookAt = Now + RelayConstants.LookWhileHolding;
            Arm(RelayTimer.Look, _lookAt);
        }
    }

    /// <summary>The look's moment has come: the relay looks, or arms the timer again for a moment that has not.</summary>
    /// <remarks>
    /// A timer often fires before its moment by the clock read here: on .NET 10.0.12 and Windows
    /// 10.0.26300, 146 of 200 two-second timers did, by at most 1.8 ms. An early fire that did nothing
    /// would leave the timer unarmed, and the relay would never look again. Every timer of the engine arms
    /// itself again for that reason.
    /// </remarks>
    private Task OnLookTimer()
    {
        if (_phase is not LinkPhase.Looking)
        {
            return Task.CompletedTask;
        }

        if (Now < _lookAt)
        {
            Arm(RelayTimer.Look, _lookAt);
            return Task.CompletedTask;
        }

        Look();
        return Task.CompletedTask;
    }

    private async Task OnLookFinishedAsync(Task<Stream?> attempt)
    {
        Stream? pipe = null;

        if (attempt.IsCompletedSuccessfully)
        {
            pipe = await attempt.ConfigureAwait(false);
        }
        else if (attempt.IsFaulted)
        {
            RelayLog.LookFailed(_logger, attempt.Exception);
        }

        if (_phase is not LinkPhase.Connecting || _end is not null)
        {
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            return;
        }

        if (pipe is null)
        {
            ScheduleLook();
            return;
        }

        Greet(pipe);
    }

    /// <summary>Opens a connection over a pipe the finder found and sends the relay's greeting.</summary>
    /// <remarks>
    /// The greeting carries every fact about the client, because the background never sees the client's
    /// environment. <see cref="RelayProtocol"/> has its shape.
    /// </remarks>
    /// <param name="pipe">The connected pipe.</param>
    private void Greet(Stream pipe)
    {
        _epoch++;
        _explaining = false;
        _explainAgain = false;
        _link = new BackgroundLink(this, _epoch, pipe);
        _phase = LinkPhase.Greeting;

        var hello = RelayWire.IdPrefix + "hello";
        _helloId = new RequestId(hello);

        var greeting = new JsonObject
        {
            ["build"] = _facts.Build,
            ["relayPid"] = _facts.RelayPid,
            ["clientPid"] = _facts.ClientPid,
            ["client"] = new JsonObject { ["name"] = _clientName, ["version"] = _clientVersion },
            ["reconnect"] = NameOf(_reconnect),
            ["folder"] = _facts.Folder,
            ["dataRoot"] = _facts.DataRoot,
            ["idleAt"] = RelayWire.Instant(_idle.At),
        };

        // Only when they were read: a client BrowserAI reads no records of has neither.
        if (_conversation?.ToJson() is { Count: > 0 } conversation)
        {
            greeting[ConversationFacts.Member] = conversation;
        }

        if (_window is { Length: > 0 } window)
        {
            greeting[ConversationFacts.WindowMember] = window;
        }

        _link.Send(RelayWire.Request(hello, RelayProtocol.Hello, greeting));

        // The greeting tells the background the countdown, so the next activity report is spaced from it.
        _reportedIdleAt = _idle.Planned;
        _lastReportAt = Now;

        UpdateProbing();
        ArmHoldTimer();
    }

    private async Task OnBackgroundFrameAsync(RelayFrame frame)
    {
        switch (frame.Kind)
        {
            case FrameKind.Response:
                await OnBackgroundResponseAsync(frame).ConfigureAwait(false);
                break;

            case FrameKind.Request when frame.Method!.StartsWith(RelayProtocol.MethodPrefix, StringComparison.Ordinal):
                OnBackgroundOwnRequest(frame);
                break;

            case FrameKind.Notification when frame.Method!.StartsWith(RelayProtocol.MethodPrefix, StringComparison.Ordinal):
                await OnBackgroundOwnNotificationAsync(frame).ConfigureAwait(false);
                break;

            case FrameKind.Request or FrameKind.Notification when _opening is Opening.PerRequest:
                await OnBackgroundTrafficForTheLaterRevisionAsync(frame).ConfigureAwait(false);
                break;

            case FrameKind.Request or FrameKind.Notification:
                // Progress, or a request the background makes of the client: the client's, byte for byte.
                await WriteToClientAsync(frame.Bytes).ConfigureAwait(false);
                break;

            default:
                RelayLog.UnreadableBackgroundFrame(_logger, frame.Bytes.Length);
                break;
        }
    }

    private async Task OnBackgroundResponseAsync(RelayFrame frame)
    {
        if (frame.Id is not { } id)
        {
            // The one answer the background sends with no id refuses a connection whose first message did
            // not come in time. The close that follows it is handled as every close is.
            if (frame.IsError
                && RelayFrame.Node(frame.Payload) is { } error
                && Text(Member(Member(error, "data"), "refusal")) is RelayProtocol.RefusedForNoFirstMessage)
            {
                RelayLog.ClosedForNoFirstMessage(_logger, RelayProtocol.RefusedForNoFirstMessage, Text(Member(error, "message")) ?? string.Empty);
                return;
            }

            RelayLog.UnreadableBackgroundFrame(_logger, frame.Bytes.Length);
            return;
        }

        if (id == _helloId)
        {
            await OnHelloAnsweredAsync(frame).ConfigureAwait(false);
            return;
        }

        if (id == _replayId)
        {
            await OnReplayAnsweredAsync(frame).ConfigureAwait(false);
            return;
        }

        if (_probes.Remove(id))
        {
            SignOfLife();
            return;
        }

        if (RelayWire.IsRelays(id))
        {
            // An answer to something of the relay's own that nobody waits for any more. Never the client's.
            return;
        }

        var isKept = _keptResults.Remove(id);

        if (_answeredByRelay.Remove(id))
        {
            RelayLog.LateAnswerDropped(_logger, id);

            if (isKept)
            {
                SayWhetherItWasReceived(id, wasAwaited: false, readBefore: 0);
            }

            return;
        }

        // A call that the client cancelled is not awaited: MCP has the client drop what still comes for it.
        var isAwaited = _forwarded.Remove(id);

        if (isAwaited)
        {
            UpdateProbing();
        }

        var readBefore = 0L;

        await AnswerClientAsync(id, frame, isKept ? () => readBefore = CountOfWhatHasCome() : null).ConfigureAwait(false);

        if (isKept)
        {
            SayWhetherItWasReceived(id, isAwaited && !_clientGone, readBefore);
        }
    }

    /// <summary>The number of the last message that has come from the client, once the one that is being read is counted too.</summary>
    private long CountOfWhatHasCome()
    {
        lock (_reading)
        {
            return _lastRead;
        }
    }

    /// <summary>
    /// Tells the background what became of a result that it keeps. In the same step as the answer, so that it goes out
    /// before anything the client sends after it has read that answer.
    /// </summary>
    /// <remarks>
    /// With it goes the number of the last message that was read before the client could have the whole answer. A call up to
    /// that number was sent without it, although it is passed on after this. One that is read later can be the client's reply
    /// to it, however long this process waits for its next turn on a busy PC.
    /// </remarks>
    /// <param name="id">The request.</param>
    /// <param name="wasAwaited">Whether the client still waited for the answer and could be written to.</param>
    /// <param name="readBefore">That number.</param>
    private void SayWhetherItWasReceived(RequestId id, bool wasAwaited, long readBefore)
    {
        // Asked after the number was taken. The reader notes a cancellation and counts it in one step, so one that had come
        // by then is seen here.
        var received = wasAwaited && !_cancelsWaiting.ContainsKey(id);

        _link?.Send(RelayWire.Notification(
            RelayProtocol.ResultReceived,
            new JsonObject { ["requestId"] = RelayWire.IdOf(id), ["received"] = received, ["read"] = readBefore }));
    }

    private async Task OnHelloAnsweredAsync(RelayFrame frame)
    {
        _helloId = null;
        SignOfLife();

        if (frame.IsError)
        {
            await RefusedAsync(RelayFrame.Node(frame.Payload)).ConfigureAwait(false);
            return;
        }

        _backgroundPid = WireJson.Value<int>(Member(RelayFrame.Node(frame.Payload), "pid"));
        RelayLog.Connected(_logger, _backgroundPid);

        // The client's own handshake under an id of the relay's, so the background meets the client as the
        // client introduced itself. The answer never reaches the client, which has had one already. For a
        // client at the revision with no handshake, the relay wrote one (Introduce).
        _phase = LinkPhase.Replaying;
        var replay = RelayWire.IdPrefix + "initialize-" + _epoch.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _replayId = new RequestId(replay);
        _link?.Send(_initialize!.WithId(replay)!);
    }

    private async Task OnReplayAnsweredAsync(RelayFrame frame)
    {
        _replayId = null;
        SignOfLife();

        if (frame.IsError)
        {
            await RefusedAsync(RelayFrame.Node(frame.Payload)).ConfigureAwait(false);
            return;
        }

        _link?.Send(RelayWire.Notification(NotificationMethods.InitializedNotification, null));
        _phase = LinkPhase.Ready;

        // In the order they arrived, which is the order the client asked in.
        var held = _held.ToList();
        _held.Clear();
        ArmHoldTimer();

        foreach (var call in held)
        {
            PassOn(call.Frame, call.Id, call.Tool, call.ArrivedAt);
        }

        UpdateProbing();
        ReportActivity();
    }

    /// <summary>
    /// The background refused the greeting: every held call is answered with its sentence, or with the
    /// update sentence when it is installing one, and the relay looks again.
    /// </summary>
    /// <param name="error">The refusal's <c>error</c> member.</param>
    /// <returns>A task that completes once every held call is answered.</returns>
    private async Task RefusedAsync(JsonNode? error)
    {
        var sentence = Text(Member(error, "message"));
        var refusal = Text(Member(Member(error, "data"), "refusal"));

        // The kind and never the sentence: a log record names, it does not quote.
        RelayLog.Refused(
            _logger,
            refusal is RelayProtocol.RefusedForTheBuild or RelayProtocol.RefusedForTheDataRoot or RelayProtocol.RefusedForAnUpdate or RelayProtocol.RefusedWhileStopping
                ? refusal
                : "other");

        var held = _held.ToList();
        _held.Clear();
        ArmHoldTimer();

        foreach (var call in held)
        {
            await AnswerInPlaceAsync(
                call.Id,
                refusal is RelayProtocol.RefusedForAnUpdate
                    ? RelayErrors.UpdateInstalling(call.Tool, null, _clientName)
                    : RelayErrors.BackgroundRefused(call.Tool, sentence),
                "the background refused this relay").ConfigureAwait(false);
        }

        await DropTheLinkAsync().ConfigureAwait(false);
        ScheduleLook();
    }

    /// <summary>
    /// Passes a call to the background as the client wrote it and remembers it until it is answered. Right
    /// before it goes <see cref="RelayProtocol.Arrived"/>, because the background counts its time to answer from
    /// when the call reached the relay.
    /// </summary>
    /// <remarks>
    /// The moment is said and not how long the call has waited, because its waiting is not over here: on a busy PC the
    /// writer, the pipe and the background each come to it seconds later.
    /// </remarks>
    /// <param name="frame">The call.</param>
    /// <param name="id">Its id.</param>
    /// <param name="tool">The tool it named.</param>
    /// <param name="arrivedAt">When it reached the relay.</param>
    private void PassOn(RelayFrame frame, RequestId id, string tool, DateTimeOffset arrivedAt)
    {
        _link?.Send(RelayWire.Notification(
            RelayProtocol.Arrived,
            new JsonObject { ["requestId"] = RelayWire.IdOf(id), ["at"] = AwakeAt(arrivedAt), ["number"] = frame.Number }));

        _forwarded[id] = new Forwarded(id, tool, arrivedAt);
        _link?.Send(frame.Bytes);
        UpdateProbing();
        ArmAnswerTimer();
    }

    private void OnBackgroundOwnRequest(RelayFrame frame)
    {
        if (frame.Id is not { } id)
        {
            return;
        }

        if (frame.Method is RelayProtocol.ReadyToEnd)
        {
            AnswerReadyToEnd(id);
            return;
        }

        RelayLog.UnknownBackgroundMethod(_logger, frame.Method!);
        _link?.Send(RelayWire.Error(id, (int)McpErrorCode.MethodNotFound, $"This relay does not serve '{frame.Method}'."));
    }

    private async Task OnBackgroundOwnNotificationAsync(RelayFrame frame)
    {
        switch (frame.Method)
        {
            case RelayProtocol.CalledOff:
                await OnCalledOffAsync().ConfigureAwait(false);
                break;

            case RelayProtocol.KeptResult:
                if (RelayFrame.IdMember(frame.Params, "requestId"u8) is { } call)
                {
                    _ = _keptResults.Add(call);
                }

                break;

            case RelayProtocol.End:
                await OnEndAsync(RelayFrame.Node(frame.Params)).ConfigureAwait(false);
                break;

            default:
                RelayLog.UnknownBackgroundMethod(_logger, frame.Method!);
                break;
        }
    }

    /// <summary>
    /// The pipe closed under the relay: every call it was carrying is answered, once the finder has said
    /// whether the background crashed.
    /// </summary>
    private async Task OnBackgroundEndedAsync()
    {
        var interrupted = _forwarded.Values.ToList();
        _forwarded.Clear();

        RelayLog.Disconnected(_logger, interrupted.Count);

        foreach (var call in interrupted)
        {
            _awaitingExplanation[call.Id] = call;
        }

        // What the relay held for an update agreement is still the client's, and goes the way any message
        // goes when there is no background.
        var deferred = _deferred.ToList();
        _deferred.Clear();
        _agreed = false;
        _withdrawn = false;
        _helloId = null;
        _replayId = null;

        await DropTheLinkAsync().ConfigureAwait(false);
        ScheduleLook();
        ArmAnswerTimer();

        // Also for a client that waits for nothing. Only who was connected knows when a background crashed, and the finder
        // writes that down; until then whoever asks is told the time of its own look, and the log of that day.
        Explain(interrupted);

        foreach (var waiting in deferred)
        {
            await OnClientFrameAsync(waiting.Frame, waiting.ArrivedAt, held: true).ConfigureAwait(false);
        }
    }

    /// <summary>Closes the connection, if there is one, and forgets what was outstanding on it.</summary>
    private async Task DropTheLinkAsync()
    {
        if (_link is not { } link)
        {
            return;
        }

        _link = null;
        _epoch++;
        _explaining = false;
        _explainAgain = false;
        _hung = false;
        _doubted = false;
        _probes.Clear();
        _answeredByRelay.Clear();
        _keptResults.Clear();
        ForgetTheCancelled();
        UpdateProbing();

        await link.CloseAsync().ConfigureAwait(false);
    }

    /// <summary>Starts or stops asking the background whether it is alive.</summary>
    private void UpdateProbing()
    {
        if (WantsProbes && !_probing)
        {
            _probing = true;
            _lastLife = Now;
            _lastLifeOnTheWall = WallNow;
            _nextProbeAt = _lastLife + RelayConstants.ProbeInterval;
            Arm(RelayTimer.Probe, _nextProbeAt);
            Arm(RelayTimer.Hang, _lastLife + RelayConstants.HangBound);
        }
        else if (!WantsProbes && _probing)
        {
            _probing = false;
            Disarm(RelayTimer.Probe);
            Disarm(RelayTimer.Hang);
        }
    }

    private Task OnProbeTimer()
    {
        if (!_probing || _link is null)
        {
            return Task.CompletedTask;
        }

        var now = Now;

        if (now >= _nextProbeAt)
        {
            var id = RelayWire.IdPrefix + "ping-" + (++_probeCount).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _ = _probes.Add(new RequestId(id));
            _link.Send(RelayWire.Request(id, RequestMethods.Ping, null));

            _nextProbeAt += RelayConstants.ProbeInterval;

            if (_nextProbeAt <= now)
            {
                _nextProbeAt = now + RelayConstants.ProbeInterval;
            }
        }

        Arm(RelayTimer.Probe, _nextProbeAt);
        return Task.CompletedTask;
    }

    /// <summary>The log of the moment the background was last heard, which is where a person finds what it was doing.</summary>
    /// <remarks>By the time on the wall at that moment: the relay's own clock leaves out a sleep of the PC, and each day has a log of its own.</remarks>
    private string LogOfTheHang => _facts.LogAt(_lastLifeOnTheWall);

    /// <summary>
    /// The background has answered no probe for the hang bound: every call it was carrying is answered with
    /// the hang sentence, and it is reported hung until it answers again. Nothing is ended.
    /// </summary>
    private async Task OnHangTimerAsync()
    {
        if (!_probing || _hung)
        {
            return;
        }

        if (Now - _lastLife < RelayConstants.HangBound)
        {
            Arm(RelayTimer.Hang, _lastLife + RelayConstants.HangBound);
            return;
        }

        _hung = true;

        // Only the calls of the last AnswerWithin are left: an older one has had the relay's own answer
        // (OnAnswerTimerAsync).
        var calls = _forwarded.Values.ToList();

        foreach (var call in calls)
        {
            await AnswerForTheBackgroundAsync(call, RelayErrors.Hung(call.Tool, wasPassedOn: true, LogOfTheHang, _facts.DeveloperStart), "the background stopped answering").ConfigureAwait(false);
        }

        var held = _phase is LinkPhase.Greeting or LinkPhase.Replaying ? _held.ToList() : [];

        foreach (var call in held)
        {
            _ = _held.Remove(call);
            await AnswerInPlaceAsync(call.Id, RelayErrors.Hung(call.Tool, wasPassedOn: false, LogOfTheHang, _facts.DeveloperStart), "the background stopped answering").ConfigureAwait(false);
        }

        ArmHoldTimer();
        RelayLog.Hung(_logger, RelayConstants.HangBound.TotalSeconds, calls.Count + held.Count);
        UpdateProbing();
    }

    /// <summary>The background answered something: it is alive, and the hang clock starts again.</summary>
    private void SignOfLife()
    {
        _lastLife = Now;
        _lastLifeOnTheWall = WallNow;
        _doubted = false;

        if (_hung)
        {
            _hung = false;
            RelayLog.HangCleared(_logger);
        }

        UpdateProbing();

        if (_probing)
        {
            Arm(RelayTimer.Hang, _lastLife + RelayConstants.HangBound);
        }
    }

    /// <summary>A call passed on to the background and not yet answered.</summary>
    /// <param name="Id">Its id.</param>
    /// <param name="Tool">The tool it named.</param>
    /// <param name="ArrivedAt">When it reached the relay, from which its bound counts.</param>
    private sealed record Forwarded(RequestId Id, string Tool, DateTimeOffset ArrivedAt);

    /// <summary>One connection to the background: a task that reads its frames into the loop, and a task that writes what the loop queues.</summary>
    /// <remarks>
    /// <para>
    /// The writer is a task of its own, so that the loop never waits on the background. A background that
    /// has stopped reading lets its pipe fill, and a loop that wrote into it would stop answering the
    /// client as well.
    /// </para>
    /// <para>
    /// Closing the pipe is what ends the reader, so the finder has to hand over a stream whose disposal ends
    /// a read in progress, as a <see cref="System.IO.Pipes.NamedPipeClientStream"/> opened with
    /// <see cref="System.IO.Pipes.PipeOptions.Asynchronous"/> does. A reader that outlives its connection
    /// does no harm: the loop drops what carries the number of a connection it has left.
    /// </para>
    /// </remarks>
    private sealed class BackgroundLink
    {
        private readonly RelayEngine _engine;
        private readonly int _epoch;
        private readonly Stream _pipe;
        private readonly Channel<byte[]> _outbox =
            Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

        private readonly Task _writing;

        public BackgroundLink(RelayEngine engine, int epoch, Stream pipe)
        {
            _engine = engine;
            _epoch = epoch;
            _pipe = pipe;

            _ = Task.Run(ReadAsync, CancellationToken.None);
            _writing = Task.Run(WriteAsync, CancellationToken.None);
        }

        /// <summary>Queues one frame, without its newline, for the background.</summary>
        public void Send(byte[] frame)
        {
            _engine.Enter();

            if (!_outbox.Writer.TryWrite(frame))
            {
                _engine.Leave();
            }
        }

        /// <summary>Takes no more frames and waits until the queued ones are written, for <see cref="RelayConstants.LastWordsBound"/> at most.</summary>
        public async Task WriteTheRestAsync()
        {
            _ = _outbox.Writer.TryComplete();
            await _writing.WaitAsync(RelayConstants.LastWordsBound, _engine._clock).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        /// <summary>Closes the pipe: the reader stops, and nothing still queued is written.</summary>
        public async Task CloseAsync()
        {
            _ = _outbox.Writer.TryComplete();

            try
            {
                await _pipe.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // A pipe that fails to close is closed for this relay: nothing uses it again.
            }
        }

        private async Task ReadAsync()
        {
            try
            {
                await RelayLines.ReadAsync(_pipe, frame => _engine.Post(new BackgroundFrameArrived(_epoch, frame)), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
                // A pipe that broke ended the connection as surely as one that closed.
            }
            finally
            {
                _engine.Post(new BackgroundEnded(_epoch));
            }
        }

        private async Task WriteAsync()
        {
            var broken = false;

            await foreach (var frame in _outbox.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                try
                {
                    if (!broken)
                    {
                        await RelayLines.WriteAsync(_pipe, frame, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception failure) when (failure is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
                {
                    broken = true;
                    _engine.Post(new BackgroundEnded(_epoch));
                }
                finally
                {
                    _engine.Leave();
                }
            }
        }
    }
}
