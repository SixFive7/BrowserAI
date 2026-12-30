// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Protocol;

/// <summary>Which side of the proxy a transport is.</summary>
internal enum JsonLinesRole
{
    /// <summary>The caller's side. It answers a frame it cannot parse, because the peer waits for a response.</summary>
    CallerFacing,

    /// <summary>The child's side. It keeps the raw bytes of the responses the proxy asked it to watch.</summary>
    ChildFacing,
}

/// <summary>
/// What a newline-delimited JSON-RPC transport does on both sides of the proxy: frame in, frame out, and a read loop
/// that ends at the end of the stream.
/// </summary>
/// <remarks>
/// It reads through a <see cref="PipeReader"/>, because a <see cref="StreamReader"/> would decode every frame to a string
/// and the bytes have to pass unchanged. A trailing carriage return is accepted on the way in and never written.
/// </remarks>
internal abstract class JsonLinesTransport : TransportBase
{
    /// <summary>The longest line that is taken from a child, in bytes. A longer one is thrown away while it is read.</summary>
    /// <remarks>
    /// A web page decides how long an answer is, by its title, its text or what it downloads, and the memory is that of
    /// every conversation. The largest answer that is any use is a full-page screenshot: in a window of the standard width
    /// and as high as Chromium draws one right (<see cref="Proxy.ScreenshotLimit.LargestFaithfulSide"/>) it has 126 MB as
    /// text when nothing in it can be compressed, and a few when it can.
    /// </remarks>
    internal const long LongestAnswer = 128L * 1024 * 1024;

    private const double BytesPerMebibyte = 1024 * 1024;

    /// <summary>How many bytes of a line that is thrown away stay for the next look, so that an id that two reads cut in half is found.</summary>
    private const int KeptForTheNextLook = 256;

    private readonly ArrayBufferWriter<byte> _outgoing = new();
    private readonly Utf8JsonWriter _writer;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<RequestId, VerbatimPayload?> _watched = new();
    private readonly ConcurrentDictionary<RequestId, Action> _placed = new();
    private readonly ConditionalWeakTable<JsonRpcNotification, Arrival> _arrival = [];
    private readonly Dictionary<long, TaskCompletionSource> _waitingForTurn = [];
    private readonly Lock _relayGate = new();
    private readonly JsonLinesRole _role;
    private readonly long _longestLine;

    /// <summary>The calls that the line in hand answers, when it cannot be taken. Only the read loop uses it.</summary>
    private readonly HashSet<RequestId> _answered = [];

    /// <summary>How many bytes of the line in hand were thrown away before its end came. Only the read loop uses it.</summary>
    private long _thrownAway;

    private Task _readLoop = Task.CompletedTask;
    private long _arrivals;
    private long _relayed;
    private int _disposed;

    /// <summary>Initialises the shared half of a transport.</summary>
    /// <param name="name">The transport's name, used in diagnostics.</param>
    /// <param name="role">Which side of the proxy this transport serves.</param>
    /// <param name="loggerFactory">Where the transport logs, or <see langword="null"/> to log nowhere.</param>
    /// <param name="longestAnswer">The longest line taken from a child, in bytes. Only a test gives another one.</param>
    protected JsonLinesTransport(string name, JsonLinesRole role, ILoggerFactory? loggerFactory, long longestAnswer = LongestAnswer)
        : base(name, loggerFactory)
    {
        _role = role;
        _longestLine = role is JsonLinesRole.ChildFacing ? longestAnswer : long.MaxValue;
        ShutdownToken = _shutdown.Token;

        // The logger of the SDK's TransportBase (2.2.0) cannot be reached from another assembly.
        Log = loggerFactory?.CreateLogger(GetType()) ?? NullLogger.Instance;
        _writer = JsonLines.CreateWriter(_outgoing);
    }

    /// <summary>Cancelled once <see cref="DisposeAsync"/> has begun.</summary>
    /// <remarks>Read once at the start: a token outlives its source, so a late write meets no disposed source.</remarks>
    protected CancellationToken ShutdownToken { get; }

    /// <summary>Where this transport logs.</summary>
    protected ILogger Log { get; }

    /// <inheritdoc />
    /// <remarks>
    /// The caller's token ends the wait and never the write. A frame cut off halfway would run into the next one, and the
    /// peer would lose both.
    /// </remarks>
    public override async Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (!IsConnected)
        {
            // A request to a child that has gone is refused. The SDK fails its open requests once, at the end of the
            // connection, and one that it adds later would wait for ever (2.5.0). One that passes here is among them.
            if (_role is JsonLinesRole.ChildFacing && message is JsonRpcRequest)
            {
                throw new PeerHasGoneException($"'{Name}' did not send the request, because the child has gone.");
            }

            // Everything else is dropped and not thrown: during a teardown the peer has gone, and exceptions here
            // would hide why the session ended.
            TransportLog.SendOnDisconnectedTransport(Log, Name);
            return;
        }

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        // With the lock held, everything sent from now on goes out behind this message.
        if (message is JsonRpcRequest request && _placed.TryRemove(request.Id, out var placed))
        {
            placed();
        }

        await FinishFrameAsync(message, ShutdownToken).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Encodes one message, writes it whole and lets the next sender in. The caller holds the send lock.</summary>
    /// <param name="message">The message, which is encoded before the first await.</param>
    /// <param name="ending">The transport's own end, never a caller's token.</param>
    /// <returns>A task that completes once the frame is on the wire.</returns>
    /// <exception cref="IOException">The frame could not be sent.</exception>
    private async Task FinishFrameAsync(JsonRpcMessage message, CancellationToken ending)
    {
        try
        {
            // One buffer and one writer for the life of the session, reset per frame under the send lock.
            _outgoing.ResetWrittenCount();
            _writer.Reset();

            // A message marked verbatim is written from the bytes the child produced.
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
                // The transport was disposed during the write, so nobody waits for a turn any more.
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
            // Before anything blocks: a relay waiting for its turn waits for a message that no longer comes.
            AbandonEveryTurn();

            await _shutdown.CancelAsync().ConfigureAwait(false);

            // Cancellation does not end a read that waits in the system; closing the peer's end does, but only
            // where this process owns that end.
            var woken = await ShutdownPeerAsync().ConfigureAwait(false);

            // A read on the caller's side that has not ended is given up and not awaited: nothing here can end
            // it, and the exit must not depend on the client. It waits on a pool thread, which does not keep the
            // process alive. A loop that has ended is awaited, so that its fault is not lost.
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

    /// <summary>Relays one notification to the caller in the order the child wrote it.</summary>
    /// <remarks>
    /// <para>
    /// The SDK (2.2.0) handles each inbound message without awaiting it, so two progress notifications can reach their
    /// handlers in the wrong order. The read loop is the last place that has the right order, so
    /// <see cref="DispatchAsync"/> numbers them there and this method waits for the number's turn.
    /// </para>
    /// <para>
    /// Number only a notification that will certainly be relayed: one that never comes here would hold up every later
    /// one for good. The wait has no time limit; the caller's token and disposal end it.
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

    /// <summary>Releases every waiter, because nothing comes after a teardown.</summary>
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

    /// <summary>One notification's place in the order the child wrote them, counted from one.</summary>
    private sealed record Arrival(long Number);

    /// <summary>Asks this transport to keep the raw bytes of the response to one request.</summary>
    /// <remarks>
    /// Only for ids the proxy waits for, each ended with <see cref="TryTakePayload(RequestId, out VerbatimPayload)"/> or
    /// <see cref="Forget"/>. Keeping every response would hold large screenshots for the life of the session.
    /// </remarks>

    public void Watch(RequestId id) => _watched[id] = null;

    /// <summary>Says when a request has its place on the wire, so that whatever is sent after that goes out behind it.</summary>
    /// <param name="id">The id of a request that is about to be sent. <see cref="Forget"/> takes this back.</param>
    /// <param name="placed">Told once, at the start of the write. It must not throw and must not wait.</param>
    public void TellWhenPlaced(RequestId id, Action placed) => _placed[id] = placed;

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

    /// <summary>Stops watching an id whose call has ended.</summary>
    public void Forget(RequestId id)
    {
        _ = _watched.TryRemove(id, out _);
        _ = _placed.TryRemove(id, out _);
    }

    /// <summary>Writes one encoded frame and its newline, and flushes.</summary>
    /// <param name="utf8Payload">The frame, without a newline.</param>
    /// <param name="cancellationToken">The transport's own end, never a caller's token.</param>
    /// <returns>A task that completes once the frame is on the wire.</returns>
    protected abstract ValueTask WriteFrameAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken cancellationToken);

    /// <summary>Closes what the read loop waits on, where this process owns it.</summary>
    /// <returns>
    /// <see langword="true"/> when the read loop will now end by itself; <see langword="false"/> when the other end belongs
    /// to another process and the loop has to be given up, which is normal on the caller's side.
    /// </returns>
    protected abstract ValueTask<bool> ShutdownPeerAsync();

    /// <summary>Marks the transport connected and starts reading frames.</summary>
    /// <remarks>
    /// A subclass calls it at the end of its own constructor. This constructor must not: the loop can deliver a message
    /// before the subclass is complete.
    /// </remarks>
    /// <param name="source">The stream carrying inbound frames.</param>
    protected void StartReading(Stream source)
    {
        SetConnected();
        _readLoop = Task.Run(() => ReadLoopAsync(source), CancellationToken.None);
    }

    /// <summary>The id a response or an error answers, or <see langword="null"/> for any other message.</summary>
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

    private async Task ReadLoopAsync(Stream source)
    {
        // The subclass closes the stream in ShutdownPeerAsync, which also ends this loop.
        var reader = PipeReader.Create(source, LineCutter.ReaderOptions);
        var lines = new LineCutter();
        Exception? error = null;

        try
        {
            while (true)
            {
                var result = await reader.ReadAsync(_shutdown.Token).ConfigureAwait(false);
                var buffer = result.Buffer;

                while (lines.TryCut(ref buffer, out var line))
                {
                    await TakeAsync(line).ConfigureAwait(false);
                }

                if (result.IsCompleted)
                {
                    // A last frame without a newline: the peer closed its end halfway.
                    await TakeAsync(buffer).ConfigureAwait(false);
                    reader.AdvanceTo(buffer.End);
                    TransportLog.EndOfStream(Log, Name);
                    break;
                }

                if (_thrownAway > 0 || buffer.Length > _longestLine)
                {
                    NoteTheCallsItAnswers(buffer);
                    _thrownAway += lines.Drop(ref buffer, KeptForTheNextLook);
                }

                // Every ReadAsync needs exactly one AdvanceTo, the one that ends the loop included.
                reader.AdvanceTo(buffer.Start, buffer.End);
            }
        }
        catch (OperationCanceledException)
        {
            // Disposal, and no reason to report.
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
            // Disposal closed the stream under a read in flight. Reporting that would hide what ended the session.
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
            SetDisconnected(error);
        }
    }

    /// <summary>Takes one line, or what is left of one that was too long and is thrown away.</summary>
    private async ValueTask TakeAsync(ReadOnlySequence<byte> line)
    {
        var length = _thrownAway + line.Length;

        if (length <= _longestLine)
        {
            await DispatchAsync(line).ConfigureAwait(false);
            return;
        }

        _thrownAway = 0;
        TransportLog.LineTooLong(Log, Name, length, _longestLine);

        NoteTheCallsItAnswers(line);
        await EndTheCallsItAnswersAsync(McpErrorCode.InternalError, TooLong(length, _longestLine)).ConfigureAwait(false);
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
            // One bad message must not end a healthy session.
            TransportLog.FrameNotParsed(Log, Name, frame.Length, ex);

            await AnswerUnparseableFrameAsync(frame).ConfigureAwait(false);

            NoteTheCallsItAnswers(frame);
            await EndTheCallsItAnswersAsync(McpErrorCode.ParseError, Unreadable).ConfigureAwait(false);
            return;
        }

        if (message is null)
        {
            TransportLog.FrameWasNotAMessage(Log, Name, frame.Length);
            return;
        }

        // Before the message is handed on: the SDK can complete the pending call the instant it sees the
        // response, and the bytes would then come too late.
        Capture(message, frame);

        // Numbered here for the same reason: this loop is the last place that has the order of the wire.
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
            Keep(id, payload);
        }
    }

    /// <summary>
    /// Keeps an answer's bytes for the call that waits for them. A long answer takes a while to copy, and one whose
    /// call has ended meanwhile is not kept: nobody would take it out again.
    /// </summary>
    internal void Keep(RequestId id, VerbatimPayload payload) => _ = _watched.TryUpdate(id, payload, null);

    /// <summary>What a caller reads of an answer that is no JSON-RPC message.</summary>
    private const string Unreadable =
        "The session's browser server answered this call with something that BrowserAI could not read, so what the call did is not known. The session goes on. Look at the page before you make the call again.";

    /// <summary>What a caller reads of an answer that is longer than BrowserAI takes.</summary>
    private static string TooLong(long length, long longest) => string.Create(
        CultureInfo.InvariantCulture,
        $"The session's browser server answered this call with {length / BytesPerMebibyte:0.#} MiB, and BrowserAI takes at most {longest / BytesPerMebibyte:0.#} MiB in one answer. The answer was thrown away, so what the call did is not known. The session goes on. Ask for less of the page, or give the tool a 'filename' if it takes one. When every call on this page ends like this, open another page.");

    /// <summary>Notes the open calls whose id stands in a line, or in a part of one, that cannot be taken as a message.</summary>
    /// <remarks>
    /// The bytes are searched and not parsed, because Playwright (1.66) writes the id behind the result, and so behind what
    /// cannot be read. It writes no space behind a colon (<c>JSON.stringify</c>), so none is looked for. Nothing on a page
    /// can name a call: the quotes of a text are escaped inside JSON, and an id has random characters. Nothing is watched on
    /// the caller's side, so nothing is noted there.
    /// </remarks>
    private void NoteTheCallsItAnswers(in ReadOnlySequence<byte> bytes)
    {
        foreach (var (id, answer) in _watched)
        {
            var reader = new SequenceReader<byte>(bytes);

            if (answer is null && reader.TryReadTo(out ReadOnlySequence<byte> _, Encoding.UTF8.GetBytes($"\"id\":\"{id}\"")))
            {
                _ = _answered.Add(id);
            }
        }
    }

    /// <summary>Ends the calls that were noted, so that their callers do not wait for ever: the child has answered them and will not do so again.</summary>
    /// <remarks>
    /// The error is BrowserAI's own and stays inside. Nothing of the answer goes further, because any part of it may be wrong,
    /// and the child is told nothing.
    /// </remarks>
    private async ValueTask EndTheCallsItAnswersAsync(McpErrorCode code, string message)
    {
        foreach (var id in _answered)
        {
            TransportLog.AnswerNotTaken(Log, Name, id.ToString());

            await WriteMessageAsync(
                new JsonRpcError { Id = id, Error = new JsonRpcErrorDetail { Code = (int)code, Message = message } },
                _shutdown.Token).ConfigureAwait(false);
        }

        _answered.Clear();
    }

    /// <summary>Answers a frame that failed to parse, so that its sender does not wait for ever.</summary>
    /// <remarks>
    /// Only on the caller's side: the child sends responses, and those are not answered. Every other text for a model is in
    /// <see cref="Sessions.SessionErrors"/>; those in this file are below the sessions and have none to name.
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

/// <summary>A request that was not sent, because its peer had gone before it.</summary>
internal sealed class PeerHasGoneException : IOException
{
    public PeerHasGoneException()
    {
    }

    public PeerHasGoneException(string message)
        : base(message)
    {
    }

    public PeerHasGoneException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Log messages for the transports.</summary>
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

    /// <summary>A line of the child's stderr that <see cref="StandardErrorClassifier"/> found error-shaped.</summary>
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

    [LoggerMessage(
        EventId = 17,
        Level = LogLevel.Error,
        Message = "{Transport}: the answer to request {RequestId} could not be taken, so that request ends with an error.")]
    public static partial void AnswerNotTaken(ILogger logger, string transport, string requestId);

    [LoggerMessage(
        EventId = 18,
        Level = LogLevel.Error,
        Message = "{Transport}: a line of {Bytes} bytes was thrown away while it was read, because at most {Longest} are taken.")]
    public static partial void LineTooLong(ILogger logger, string transport, long bytes, long longest);

    /// <summary>The read loop was given up, because the peer is not this process's to close. The normal end of the caller's side.</summary>
    [LoggerMessage(
        EventId = 15,
        Level = LogLevel.Information,
        Message = "{Transport}: the read loop was abandoned, not awaited -- the peer owns the other end of it, so closing this end cannot wake it and nothing may wait on a read that will never return.")]
    public static partial void ReadLoopAbandoned(ILogger logger, string transport);
}
