// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Protocol;

/// <summary>
/// Which side of the proxy a transport is, which is the only thing the two legs
/// genuinely disagree about.
/// </summary>
internal enum JsonLinesRole
{
    /// <summary>
    /// The caller's leg. It <b>answers</b> a frame it cannot parse, because the
    /// peer on this side is waiting for a response.
    /// </summary>
    CallerFacing,

    /// <summary>
    /// The child's leg. It <b>retains</b> the raw bytes of responses the proxy
    /// asked it to watch, because those bytes are what byte-identical
    /// passthrough is made of and nothing above the transport can see them.
    /// </summary>
    ChildFacing,
}

/// <summary>
/// The half of a newline-delimited JSON-RPC transport that is identical on both
/// sides of the proxy: frame in, frame out, and a read loop that ends on EOF.
/// </summary>
/// <remarks>
/// <para>
/// BrowserAI replaces <b>both</b> of the SDK's stdio transports, for two
/// unrelated reasons -- <c>StdioClientTransport</c> interposes <c>cmd.exe</c>,
/// and <c>StreamServerTransport</c> re-escapes every result. What is left over
/// once those two are removed is the same code twice, so it is written once
/// here and the two subclasses supply only what genuinely differs: where the
/// bytes go, and what has to be shut down.
/// </para>
/// <para>
/// The read loop runs on <see cref="PipeReader"/> and not
/// <see cref="StreamReader"/>. That is not a preference: a
/// <see cref="StreamReader"/> would decode every frame to a string and the JSON
/// reader would immediately re-encode it, which is a UTF-16 round trip in the
/// middle of the path whose entire purpose is that bytes survive it.
/// </para>
/// </remarks>
internal abstract class JsonLinesTransport : TransportBase
{
    private readonly ArrayBufferWriter<byte> _outgoing = new();
    private readonly Utf8JsonWriter _writer;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<RequestId, VerbatimPayload?> _watched = new();
    private readonly ConditionalWeakTable<JsonRpcNotification, Arrival> _arrival = [];
    private readonly Dictionary<long, TaskCompletionSource> _waitingForTurn = [];
    private readonly Lock _relayGate = new();
    private readonly JsonLinesRole _role;

    private Task _readLoop = Task.CompletedTask;
    private long _arrivals;
    private long _relayed;
    private int _disposed;

    /// <summary>Initialises the shared half of a transport.</summary>
    /// <param name="name">The transport's name, used in diagnostics.</param>
    /// <param name="role">Which side of the proxy this transport serves.</param>
    /// <param name="loggerFactory">Where the transport logs, or <see langword="null"/> to log nowhere.</param>
    protected JsonLinesTransport(string name, JsonLinesRole role, ILoggerFactory? loggerFactory)
        : base(name, loggerFactory)
    {
        _role = role;
        ShutdownToken = _shutdown.Token;

        // TransportBase exposes a Logger, and it is `private protected`:
        // measured 2026-08-16 against 2.2.0, an assembly outside the SDK cannot
        // reach it, and neither can it reach LogTransportSendingMessageSensitive.
        // A transport written against the public TransportBase therefore has to
        // carry its own, which is why the factory is taken twice.
        Log = loggerFactory?.CreateLogger(GetType()) ?? NullLogger.Instance;
        _writer = JsonLines.CreateWriter(_outgoing);
    }

    /// <summary>Cancelled once <see cref="DisposeAsync"/> has begun.</summary>
    /// <remarks>
    /// Read once, at the start: a token outlives its source, so a frame that is still being
    /// written while the transport is disposed asks it and meets no disposed source.
    /// </remarks>
    protected CancellationToken ShutdownToken { get; }

    /// <summary>Where this transport logs.</summary>
    protected ILogger Log { get; }

    /// <inheritdoc />
    /// <remarks>
    /// ⚠️ <b>A frame that has begun is finished, whatever becomes of the caller's token</b>,
    /// which ends the wait for a turn before it and the wait for the write after that, and
    /// never the write. <i>Corrected 2026-12-28 (previously the write itself was handed the
    /// caller's token)</i>: a call cancelled while its answer was on its way cut the answer
    /// off, or its newline, and the peer read what was left and the next frame as one line it
    /// could not parse, so the answer in that next frame was lost
    /// (<c>JsonLinesTransportTests</c>). A caller that cancels is let go at once all the same,
    /// so a peer that reads nothing holds up no cancelled call.
    /// </remarks>
    public override async Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (!IsConnected)
        {
            // Dropped, not thrown, because this is reached during
            // teardown when the peer has already gone and an exception storm
            // there hides the reason the session ended. Logged, because a
            // dropped protocol message that nothing records is precisely the
            // failure class this project exists to eliminate.
            TransportLog.SendOnDisconnectedTransport(Log, Name);
            return;
        }

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        await FinishFrameAsync(message, ShutdownToken).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Encodes one message, writes it whole and lets the next sender in. The caller holds the send lock.</summary>
    /// <param name="message">The message, which is encoded before this first waits.</param>
    /// <param name="ending">The transport's own end, never a caller's token.</param>
    /// <returns>A task that completes once the frame is on the wire.</returns>
    /// <exception cref="IOException">The frame could not be sent.</exception>
    private async Task FinishFrameAsync(JsonRpcMessage message, CancellationToken ending)
    {
        try
        {
            // One buffer and one writer for the life of the session, reset per
            // frame under this lock. The buffer keeps the high-water mark of
            // the largest message seen, which for a proxy carrying screenshots
            // is the point.
            _outgoing.ResetWrittenCount();
            _writer.Reset();

            // A message the proxy marked verbatim is written from the bytes the
            // child produced, envelope and all, and not serialised from a
            // JsonNode. Anything else takes the ordinary contract path.
            if (Verbatim.TryGet(message, out var payload) && IdOf(message) is { } answering)
            {
                JsonLines.WriteVerbatim(_writer, answering, payload, message is JsonRpcError);
            }
            else
            {
                JsonLines.Write(_writer, message);
            }

            await WriteFrameAsync(_outgoing.WrittenMemory, ending).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Every send failure is reported the same way, and the inner exception carries what it was.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            throw new IOException($"'{Name}' could not send a JSON-RPC frame.", ex);
        }
        finally
        {
            try
            {
                _ = _sendLock.Release();
            }
            catch (ObjectDisposedException)
            {
                // The transport was disposed while the frame was being written, so nobody is
                // waiting for a turn any more.
            }
        }
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        try
        {
            // Before anything blocks: a relay parked waiting for its turn is
            // waiting for a message that is no longer coming.
            AbandonEveryTurn();

            await _shutdown.CancelAsync().ConfigureAwait(false);

            // Closing the peer's end is what actually wakes a read blocked in a
            // syscall; cancellation alone does not, which is the SDK's own
            // finding and the reason this is a separate step and not a
            // token.
            //
            // ⚠️ AND ONLY A TRANSPORT THAT OWNS THE PEER CAN DO IT, which is
            // why this now answers instead of returning. Corrected 2026-09-15
            // (previously "await ShutdownPeerAsync(); await _readLoop;"): the
            // sentence above is true of the child leg, where this process owns
            // the pipe and closing it really does produce end-of-file, and
            // FALSE of the caller leg, where the other end of stdin belongs to
            // somebody else. Measured on .NET 10 against
            // Console.OpenStandardInput(): once a read has parked, neither
            // cancelling the token nor disposing the stream completes it --
            // 3 s each, both still WaitingForActivation, with a console stdin
            // and with a pipe stdin alike.
            var woken = await ShutdownPeerAsync().ConfigureAwait(false);

            // ⚠️ ABANDONED, NOT AWAITED, and that is what makes this
            // process's exit independent of its caller. A caller-facing read
            // parked on a console never returns, so awaiting it made the exit
            // conditional on a client -- and an installer is not a client. That
            // shipped as v1.0.0 and left a server, a node child and a terminal
            // window standing for 215 s on the first non-silent install.
            //
            // Nothing is leaked by giving up on it: the read is parked on a
            // thread-pool thread, which is a background thread and does not
            // keep the process alive. Measured the same day, by returning from
            // Main with one parked and watching the process exit anyway.
            //
            // A loop that has already ended is still awaited, whoever the peer
            // is -- that is the ordinary shutdown, where the client closed its
            // end first -- so the record of a read loop that faulted is not
            // lost to this.
            if (woken || _readLoop.IsCompleted)
            {
                try
                {
                    await _readLoop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected: the token above is what ended the loop.
                }
#pragma warning disable CA1031 // Teardown reports and continues; nothing above this can act on the difference.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    TransportLog.ReadLoopFailedDuringShutdown(Log, Name, ex);
                }
            }
            else
            {
                TransportLog.ReadLoopAbandoned(Log, Name);
            }
        }
        finally
        {
            _shutdown.Dispose();
            _writer.Dispose();
            _sendLock.Dispose();
            SetDisconnected();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Relays one notification to the caller in the order the child wrote it,
    /// whatever order the SDK dispatched it in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The defect is upstream's and it cannot be fixed where it shows.</b>
    /// The SDK's <c>ProcessMessagesCoreAsync</c> starts each inbound message's
    /// handling without awaiting it -- its own comment says <i>"Fire and forget
    /// the message handling to avoid blocking the transport"</i> -- so by the time
    /// a notification handler runs, two notifications written by the child in
    /// order can already be racing. Two <c>notifications/progress</c> written in
    /// order were observed reaching the caller as <b>2 then 1</b>
    /// (<see href="../../../internals/kb/mcp/sdk.md">kb</see>). The <c>progressToken</c> and
    /// the params survive; only the order does not.
    /// </para>
    /// <para>
    /// <b>So the order is taken where it still exists: here.</b>
    /// <see cref="DispatchAsync"/> is one sequential loop over framed bytes, so a
    /// ticket handed out there IS wire order, by construction and not by timing.
    /// This is the seam
    /// <see href="../../../internals/STACK.md#nine-places-where-the-sdk-must-be-deviated-from">deviation
    /// 7</see> predicted an <c>ITransport</c> decorator would be needed for, and
    /// it is reached the way that deviation's correction describes: <c>ChildLink</c>
    /// keeps the live transport, and <c>ChildConnection</c> wraps the caller's
    /// relay in this call.
    /// </para>
    /// <para>
    /// ⚠️ <b>A ticket is issued only to a notification that WILL be relayed</b>,
    /// which is <c>notifications/progress</c> on the child's leg and nothing else.
    /// A ticket nobody returns would park every later one behind it forever, so
    /// the set that takes a number and the set that gives it back are the same
    /// set by construction. An unstamped message is sent straight through, which
    /// is exactly today's behaviour for everything this does not govern.
    /// </para>
    /// <para>
    /// ⚠️ <b>It waits, and it does not time out.</b> A bound here would be a
    /// promptness assertion on a relay, and the two things that can really end
    /// the wait both do: the caller's token, and disposal, which releases every
    /// waiter. A notification whose relay is abandoned mid-flight therefore costs
    /// the ones behind it nothing beyond the teardown that abandoned it.
    /// </para>
    /// </remarks>
    /// <param name="notification">What the child sent.</param>
    /// <param name="relay">What to do with it, once it is this one's turn.</param>
    /// <param name="cancellationToken">Gives up waiting for a turn.</param>
    /// <returns>A task that completes when the relay has run.</returns>
    public async ValueTask RelayInArrivalOrderAsync(
        JsonRpcNotification notification,
        Func<JsonRpcNotification, CancellationToken, ValueTask> relay,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(relay);

        if (!_arrival.TryGetValue(notification, out var arrival))
        {
            await relay(notification, cancellationToken).ConfigureAwait(false);
            return;
        }

        Task? turn = null;

        lock (_relayGate)
        {
            if (_relayed != arrival.Number - 1)
            {
                var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waitingForTurn[arrival.Number] = waiting;
                turn = waiting.Task;
            }
        }

        if (turn is not null)
        {
            await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await relay(notification, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseTurn(arrival.Number);
        }
    }

    /// <summary>Hands the turn to the next arrival, whether this one sent or threw.</summary>
    /// <param name="number">The arrival that is finished with its turn.</param>
    private void ReleaseTurn(long number)
    {
        lock (_relayGate)
        {
            _relayed = number;

            if (_waitingForTurn.Remove(number + 1, out var next))
            {
                _ = next.TrySetResult();
            }
        }
    }

    /// <summary>Releases every waiter, because nothing is coming after a teardown.</summary>
    private void AbandonEveryTurn()
    {
        lock (_relayGate)
        {
            foreach (var waiting in _waitingForTurn.Values)
            {
                _ = waiting.TrySetResult();
            }

            _waitingForTurn.Clear();
        }
    }

    /// <summary>One inbound notification's place in the order the child wrote it.</summary>
    /// <param name="Number">Its one-based arrival number on this transport.</param>
    private sealed record Arrival(long Number);

    /// <summary>
    /// Asks this transport to keep the raw bytes of the response to one
    /// request.
    /// </summary>
    /// <param name="id">The id the proxy put on the outgoing request.</param>
    /// <remarks>
    /// <b>Opt-in, so the registry cannot grow.</b> Only ids the proxy is
    /// actually waiting on are retained, and
    /// <see cref="TryTakePayload(RequestId, out VerbatimPayload)"/> removes each
    /// one. A transport that kept every response would hold the last screenshot
    /// alive for the life of the session.
    /// </remarks>

    public void Watch(RequestId id) => _watched[id] = null;

    /// <summary>Takes back what <see cref="Watch"/> asked for, and stops watching.</summary>
    /// <param name="id">The id the proxy put on the outgoing request.</param>
    /// <param name="payload">The response's <c>result</c> or <c>error</c>, exactly as it arrived.</param>
    /// <returns><see langword="true"/> when the bytes were captured.</returns>
    public bool TryTakePayload(RequestId id, out VerbatimPayload payload)
    {
        if (_watched.TryRemove(id, out var captured) && captured is { } value)
        {
            payload = value;
            return true;
        }

        payload = default;
        return false;
    }

    /// <summary>Stops watching an id whose call ended without a response.</summary>
    /// <param name="id">The id the proxy put on the outgoing request.</param>
    public void Forget(RequestId id) => _watched.TryRemove(id, out _);

    /// <summary>
    /// Writes one already-encoded frame, terminator included, and flushes it.
    /// </summary>
    /// <param name="utf8Payload">The frame body. Never contains a newline.</param>
    /// <param name="cancellationToken">Cancels the write: the transport's own end, never a caller's token.</param>
    /// <returns>A task that completes once the frame is on the wire.</returns>
    protected abstract ValueTask WriteFrameAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken cancellationToken);

    /// <summary>
    /// Closes whatever the read loop is blocked on, and answers whether closing
    /// it actually ends the read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The answer is about ownership, never about timing.</b> A transport
    /// that started the peer owns the handle the loop is parked on, and closing
    /// it produces end-of-file; a transport whose peer is somebody else's
    /// process owns only its own end, and closing that wakes nothing at all.
    /// </para>
    /// <para>
    /// <b><see langword="false"/> is not a failure and must not be reported as
    /// one.</b> It is the ordinary state of the caller-facing leg, and what it
    /// buys is an exit that does not depend on the caller.
    /// </para>
    /// </remarks>
    /// <returns>
    /// <see langword="true"/> when the read loop will now end on its own,
    /// <see langword="false"/> when it has to be abandoned.
    /// </returns>
    protected abstract ValueTask<bool> ShutdownPeerAsync();

    /// <summary>
    /// Marks the transport connected and starts reading frames from
    /// <paramref name="source"/>. Called by a subclass once its own state is
    /// complete, never from this constructor: the loop can deliver a message
    /// before a derived constructor has finished running.
    /// </summary>
    /// <param name="source">The stream carrying inbound frames.</param>
    protected void StartReading(Stream source)
    {
        SetConnected();
        _readLoop = Task.Run(() => ReadLoopAsync(source), CancellationToken.None);
    }

    /// <summary>
    /// Removes a frame's trailing carriage return, if it has one.
    /// </summary>
    /// <remarks>
    /// Strict on the way out, tolerant on the way in. BrowserAI never emits
    /// CRLF -- <see cref="StdioChannel"/> exists to guarantee that -- but a peer
    /// that does is answerable and not mysterious, and the alternative is a
    /// session that dies on a stray byte nobody can see in a log.
    /// </remarks>
    private static RequestId? IdOf(JsonRpcMessage message) => message switch
    {
        JsonRpcResponse response => response.Id,
        JsonRpcError error => error.Id,
        _ => null,
    };

    private static ReadOnlySequence<byte> TrimTerminator(in ReadOnlySequence<byte> frame) =>
        frame.Length > 0 && frame.Slice(frame.Length - 1).FirstSpan[0] is (byte)'\r'
            ? frame.Slice(0, frame.Length - 1)
            : frame;

    private static bool TrySliceFrame(ref ReadOnlySequence<byte> buffer, out ReadOnlySequence<byte> frame)
    {
        var newline = buffer.PositionOf((byte)'\n');

        if (newline is null)
        {
            frame = default;
            return false;
        }

        frame = buffer.Slice(0, newline.Value);
        buffer = buffer.Slice(buffer.GetPosition(1, newline.Value));
        return true;
    }

    private async Task ReadLoopAsync(Stream source)
    {
        // leaveOpen: the subclass owns the stream and closes it in
        // ShutdownPeerAsync, which is also what ends this loop.
        var reader = PipeReader.Create(source, new StreamPipeReaderOptions(leaveOpen: true));
        Exception? error = null;

        try
        {
            while (true)
            {
                var result = await reader.ReadAsync(_shutdown.Token).ConfigureAwait(false);
                var buffer = result.Buffer;

                while (TrySliceFrame(ref buffer, out var frame))
                {
                    await DispatchAsync(frame).ConfigureAwait(false);
                }

                if (result.IsCompleted)
                {
                    // A last frame with no terminator. A peer that closes its
                    // end mid-write would otherwise have its final message
                    // dropped without a word.
                    await DispatchAsync(buffer).ConfigureAwait(false);
                    reader.AdvanceTo(buffer.End);
                    TransportLog.EndOfStream(Log, Name);
                    break;
                }

                // Every ReadAsync must be answered by exactly one AdvanceTo,
                // including the one that ends the loop above.
                reader.AdvanceTo(buffer.Start, buffer.End);
            }
        }
        catch (OperationCanceledException)
        {
            // Disposal. Not an error, and not a disconnect reason worth
            // reporting: the caller asked for it.
        }
#pragma warning disable CA1031 // Whatever ended the loop becomes the transport's disconnect reason and not an unobserved task exception.
        catch (Exception ex) when (!_shutdown.IsCancellationRequested)
#pragma warning restore CA1031
        {
            TransportLog.ReadLoopFailed(Log, Name, ex);
            error = ex;
        }
#pragma warning disable CA1031 // Same, for the shutdown race below.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Disposal closed the stream out from under a read that was already
            // in flight. Reporting that as the session's failure reason would
            // bury whatever actually ended it.
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
            SetDisconnected(error);
        }
    }

    private async ValueTask DispatchAsync(ReadOnlySequence<byte> frame)
    {
        frame = TrimTerminator(frame);

        if (frame.IsEmpty)
        {
            return;
        }

        JsonRpcMessage? message;

        try
        {
            message = JsonLines.Parse(frame);
        }
        catch (JsonException ex)
        {
            // The loop survives a malformed frame: one bad message from a peer
            // must not end a session that is otherwise healthy. It is reported
            // at Error because the log is where the cause lives.
            TransportLog.FrameNotParsed(Log, Name, frame.Length, ex);

            await AnswerUnparseableFrameAsync(frame).ConfigureAwait(false);
            return;
        }

        if (message is null)
        {
            TransportLog.FrameWasNotAMessage(Log, Name, frame.Length);
            return;
        }

        // Before the message is handed on, never after: the peer's session may
        // complete the proxy's pending call the instant it sees the response,
        // and a payload captured afterwards would arrive too late for the very
        // request that asked for it.
        Capture(message, frame);

        // The same reason, for the other property. This loop IS wire order, so a
        // number taken here is the order the child wrote in; taken anywhere
        // downstream it would already be a guess, because the SDK dispatches
        // inbound messages fire-and-forget. Only the notifications that will be
        // relayed take a number -- see RelayInArrivalOrderAsync.
        if (_role is JsonLinesRole.ChildFacing
            && message is JsonRpcNotification { Method: NotificationMethods.ProgressNotification } relayed)
        {
            _arrival.Add(relayed, new Arrival(Interlocked.Increment(ref _arrivals)));
        }

        await WriteMessageAsync(message, _shutdown.Token).ConfigureAwait(false);
    }

    private void Capture(JsonRpcMessage message, in ReadOnlySequence<byte> frame)
    {
        if (_role is not JsonLinesRole.ChildFacing || IdOf(message) is not { } id || !_watched.ContainsKey(id))
        {
            return;
        }

        if (JsonLines.TryReadPayload(frame, out var payload))
        {
            _watched[id] = payload;
        }
    }

    /// <summary>
    /// Answers a frame that failed to parse, so the sender fails instead of
    /// waiting for a response that is never coming.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Only on the caller's leg.</b> The peer on the child's leg sends
    /// responses, and a response is not a thing one answers -- a <c>-32700</c>
    /// aimed at a child would be a frame it has no pending request for.
    /// </para>
    /// <para>
    /// The wording is deliberately transport-level. <b>Every string a model is
    /// meant to act on lives in <see cref="Sessions.SessionErrors"/></b>, where
    /// each one is provoked by a real condition and checked by
    /// <c>ErrorCatalogueTests</c>. This is the one string that cannot live there:
    /// it is emitted below the session layer, by a transport that has no session
    /// to name, and the alternative to emitting it is a caller that hangs.
    /// </para>
    /// </remarks>
    private async ValueTask AnswerUnparseableFrameAsync(ReadOnlySequence<byte> frame)
    {
        if (_role is not JsonLinesRole.CallerFacing || !JsonLines.TryRecoverRequestId(frame, out var id))
        {
            return;
        }

        var answer = new JsonRpcError
        {
            Id = id,
            Error = new JsonRpcErrorDetail
            {
                Code = (int)McpErrorCode.ParseError,
                Message = "Parse error: BrowserAI could not read that frame as JSON-RPC. Nothing was forwarded to the browser; send the request again.",
            },
        };

        try
        {
            await SendMessageAsync(answer, _shutdown.Token).ConfigureAwait(false);
            TransportLog.ParseErrorAnswered(Log, Name, id.ToString());
        }
#pragma warning disable CA1031 // A peer that has already gone cannot be told its frame was bad, and that is not this loop's failure.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            TransportLog.ParseErrorNotAnswered(Log, Name, ex);
        }
    }
}

/// <summary>Source-generated log messages for the transports.</summary>
internal static partial class TransportLog
{
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "{Transport}: a JSON-RPC message was dropped because the transport is no longer connected.")]
    public static partial void SendOnDisconnectedTransport(ILogger logger, string transport);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Error,
        Message = "{Transport}: a {Bytes}-byte frame could not be parsed and was dropped.")]
    public static partial void FrameNotParsed(ILogger logger, string transport, long bytes, Exception exception);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Error,
        Message = "{Transport}: a {Bytes}-byte frame parsed as JSON null, not a message, and was dropped.")]
    public static partial void FrameWasNotAMessage(ILogger logger, string transport, long bytes);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Information,
        Message = "{Transport}: the peer closed its end of the connection.")]
    public static partial void EndOfStream(ILogger logger, string transport);

    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Error,
        Message = "{Transport}: the read loop ended with an error.")]
    public static partial void ReadLoopFailed(ILogger logger, string transport, Exception exception);

    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Warning,
        Message = "{Transport}: the read loop faulted while shutting down.")]
    public static partial void ReadLoopFailedDuringShutdown(ILogger logger, string transport, Exception exception);

    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Information,
        Message = "{Transport}: started '{Command}' as pid {ProcessId} in '{WorkingDirectory}'.")]
    public static partial void ChildStarted(ILogger logger, string transport, string command, int processId, string workingDirectory);

    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Information,
        Message = "{Transport}: pid {ProcessId} exited with code {ExitCode}.")]
    public static partial void ChildExited(ILogger logger, string transport, int processId, int exitCode);

    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Warning,
        Message = "{Transport}: pid {ProcessId} did not exit within {Timeout}; killing the tree.")]
    public static partial void ChildKilled(ILogger logger, string transport, int processId, TimeSpan timeout);

    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Warning,
        Message = "{Transport}: these processes of its tree were still ending {Timeout} after they were told to: pid {ProcessIds}. A file one of them has open cannot be deleted until it is gone.")]
    public static partial void TreeStillEnding(ILogger logger, string transport, string processIds, TimeSpan timeout);

    [LoggerMessage(
        EventId = 10,
        Level = LogLevel.Warning,
        Message = "{Transport}: the standard-error callback threw and its exception was discarded.")]
    public static partial void StandardErrorCallbackFailed(ILogger logger, string transport, Exception exception);

    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Debug,
        Message = "{Transport}: child stderr: {Line}")]
    public static partial void ChildStandardError(ILogger logger, string transport, string line);

    /// <summary>
    /// The other half of <see cref="ChildStandardError"/>: a line
    /// <see cref="StandardErrorClassifier"/> found error-shaped.
    /// </summary>
    /// <remarks>
    /// <b>Warning and not Debug is the entire point of the classifier</b>, and
    /// it is the level the reference implementation's own verdict used. Debug is
    /// where the benign <c>Session: &lt;path&gt;</c> line of every healthy start
    /// belongs; a startup diagnostic logged there is a failure that reported
    /// healthy, which is the class this project exists to eliminate.
    /// </remarks>
    /// <param name="logger">Where to log.</param>
    /// <param name="transport">The transport whose child wrote it.</param>
    /// <param name="line">The line, exactly as the child wrote it.</param>
    [LoggerMessage(
        EventId = 14,
        Level = LogLevel.Warning,
        Message = "{Transport}: child stderr looks like a diagnostic: {Line}")]
    public static partial void ChildStandardErrorDiagnostic(ILogger logger, string transport, string line);

    [LoggerMessage(
        EventId = 12,
        Level = LogLevel.Warning,
        Message = "{Transport}: answered -32700 for unparseable frame with recovered id {RequestId}.")]
    public static partial void ParseErrorAnswered(ILogger logger, string transport, string requestId);

    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Error,
        Message = "{Transport}: could not answer an unparseable frame, so its sender is left waiting.")]
    public static partial void ParseErrorNotAnswered(ILogger logger, string transport, Exception exception);

    /// <summary>
    /// The read loop was left parked, not waited for, because the peer
    /// is not this process's to close.
    /// </summary>
    /// <remarks>
    /// <b>Information, not Warning: this is the ordinary end of the
    /// caller-facing leg</b>, and the record exists because the alternative is a
    /// teardown whose only trace of the decision is the absence of an
    /// end-of-stream line. The thread it leaves parked is a thread-pool thread
    /// and does not keep the process alive.
    /// </remarks>
    /// <param name="logger">Where to log.</param>
    /// <param name="transport">The transport that gave up on its own read.</param>
    [LoggerMessage(
        EventId = 15,
        Level = LogLevel.Information,
        Message = "{Transport}: the read loop was abandoned, not awaited -- the peer owns the other end of it, so closing this end cannot wake it and nothing may wait on a read that will never return.")]
    public static partial void ReadLoopAbandoned(ILogger logger, string transport);
}
