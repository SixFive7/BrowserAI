// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Collections.Concurrent;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Relay;

/// <summary>The relay's handshake, answered by the MCP SDK's own server in memory.</summary>
/// <remarks>
/// <para>
/// The SDK's server is built from <see cref="BrowserProxy.CallerFacingOptions"/>, so nothing about the protocol is
/// written twice. There is a server for each revision a client may open at, because the SDK offers either one revision
/// or every revision it implements, and a later SDK would then offer one that BrowserAI writes no answers for.
/// </para>
/// <para>
/// The servers have no tool handlers. The engine serves <c>tools/list</c>, <c>tools/call</c> and
/// <c>subscriptions/listen</c>, and any of them that gets here throws: the SDK would answer a tool call with a quiet
/// <c>-32601</c>, and would hold a subscription open and stop the engine's loop at it. Only
/// <see cref="RefuseAsync"/> takes any method, because the SDK refuses wrong metadata before it looks at the method.
/// </para>
/// <para>
/// The SDK gets no logger, because at its finer levels it writes whole messages and the relay logs no frame's
/// contents.
/// </para>
/// </remarks>
internal sealed class SdkHandshake : IHandshake, IAsyncDisposable
{
    private readonly Dictionary<string, Lazy<InMemoryServer>> _handshakes = BrowserProxy.HandshakeProtocolVersions.ToDictionary(
        static revision => revision,
        static revision => new Lazy<InMemoryServer>(() => new(BrowserProxy.CallerFacingOptions(revision))),
        StringComparer.Ordinal);

    private readonly Lazy<InMemoryServer> _modern = new(static () => new(ModernOptions()));

    /// <summary>The revision of the last <c>initialize</c>, whose server answers what comes after it.</summary>
    private string _revision = BrowserProxy.CallerProtocolVersion;

    private int _disposed;

    private SdkHandshake()
    {
    }

    /// <summary>
    /// Makes the handshake. Each server starts with the first frame that is its own, because most connections need one
    /// of them and the client waits for whatever is started before its first answer.
    /// </summary>
    public static SdkHandshake Start() => new();

    /// <inheritdoc />
    /// <remarks>The engine asks one frame at a time, so the revision an <c>initialize</c> chose stands before the next one.</remarks>
    public Task<byte[]?> AnswerAsync(byte[] frame, CancellationToken cancellationToken)
    {
        var message = MessageOf(frame);

        if (message is JsonRpcRequest { Method: RequestMethods.Initialize } opening)
        {
            _revision = BrowserProxy.RevisionFor(opening.Params);
        }

        return AskAsync(_handshakes[_revision], message, IsAToolMethod, cancellationToken);
    }

    /// <inheritdoc />
    public Task<byte[]?> AnswerModernAsync(byte[] frame, CancellationToken cancellationToken) =>
        AskAsync(_modern, MessageOf(frame), static request => IsAToolMethod(request) || request.Method is RequestMethods.SubscriptionsListen, cancellationToken);

    /// <inheritdoc />
    public async Task<byte[]> RefuseAsync(byte[] frame, CancellationToken cancellationToken) =>
        await AskAsync(_modern, MessageOf(frame), static _ => false, cancellationToken).ConfigureAwait(false)
            ?? throw new ArgumentException("Only a request can be refused.", nameof(frame));

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        foreach (var server in _handshakes.Values.Append(_modern))
        {
            if (server.IsValueCreated)
            {
                await server.Value.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static bool IsAToolMethod(JsonRpcRequest request) =>
        request.Method is RequestMethods.ToolsList or RequestMethods.ToolsCall;

    private static JsonRpcMessage MessageOf(byte[] frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        return JsonLines.Parse(new ReadOnlySequence<byte>(frame))
            ?? throw new ArgumentException("The frame is JSON null, not a message.", nameof(frame));
    }

    private static async Task<byte[]?> AskAsync(Lazy<InMemoryServer> server, JsonRpcMessage message, Func<JsonRpcRequest, bool> isRoutedElsewhere, CancellationToken cancellationToken)
    {
        if (message is JsonRpcRequest routed && isRoutedElsewhere(routed))
        {
            throw new InvalidOperationException(
                $"'{routed.Method}' reached the handshake. The relay answers the tool list from the binary, passes calls to the background and keeps subscriptions itself; none may reach the SDK's server, which has no tool handlers and would hold a subscription open.");
        }

        return await server.Value.AskAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The options of the server for the later revision.</summary>
    /// <remarks>
    /// Its subscription handler refuses. A subscription gets here only when the engine could not read its metadata; the
    /// SDK normally refuses that first, and its own handler would keep the request open if the two ever differ.
    /// </remarks>
    private static McpServerOptions ModernOptions()
    {
        var options = BrowserProxy.CallerFacingOptions(BrowserProxy.ModernCallerProtocolVersion);

        options.Handlers.SubscriptionsListenHandler = static (_, _) =>
            throw new McpProtocolException($"The metadata of this '{RequestMethods.SubscriptionsListen}' could not be read.", McpErrorCode.InvalidParams);

        return options;
    }

    /// <summary>One SDK server, running over a transport with no wire.</summary>
    private sealed class InMemoryServer : IAsyncDisposable
    {
        private readonly HandshakeTransport _transport = new();
        private readonly McpServer _server;
        private readonly CancellationTokenSource _stopping = new();
        private readonly Task _running;

        public InMemoryServer(McpServerOptions options)
        {
            _server = McpServer.Create(_transport, options, NullLoggerFactory.Instance);
            _running = _server.RunAsync(_stopping.Token);
        }

        /// <summary>Hands the server one message and waits for its answer when it is a request; gives <see langword="null"/> for any other.</summary>
        public async Task<byte[]?> AskAsync(JsonRpcMessage message, CancellationToken cancellationToken)
        {
            if (message is not JsonRpcRequest request)
            {
                await _transport.DeliverAsync(message, cancellationToken).ConfigureAwait(false);
                return null;
            }

            var answer = _transport.Expect(request.Id);

            try
            {
                await _transport.DeliverAsync(message, cancellationToken).ConfigureAwait(false);
                return RelayWire.Encode(await answer.WaitAsync(cancellationToken).ConfigureAwait(false));
            }
            finally
            {
                _transport.Forget(request.Id);
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await _stopping.CancelAsync().ConfigureAwait(false);

            // Completing the channel is what ends the server's read loop; the token alone ends a read only
            // between messages.
            await _transport.DisposeAsync().ConfigureAwait(false);

            try
            {
                await _running.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The token above is what ended it.
            }

            await _server.DisposeAsync().ConfigureAwait(false);
            _stopping.Dispose();
        }
    }

    /// <summary>A transport with no wire: the engine's frames go in through its channel, and the server's answers come out to whoever waits for that id.</summary>
    private sealed class HandshakeTransport : TransportBase
    {
        private readonly ConcurrentDictionary<RequestId, TaskCompletionSource<JsonRpcMessage>> _waiting = new();

        public HandshakeTransport()
            : base("BrowserAI relay handshake", NullLoggerFactory.Instance)
        {
            SetConnected();
        }

        /// <summary>Registers interest in the answer to one request. Call it before the request is delivered, or the answer can come first.</summary>
        public Task<JsonRpcMessage> Expect(RequestId id)
        {
            var answer = new TaskCompletionSource<JsonRpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

            return _waiting.TryAdd(id, answer)
                ? answer.Task
                : throw new InvalidOperationException($"A request with the id {id} is already waiting for the handshake's answer.");
        }

        public void Forget(RequestId id) => _waiting.TryRemove(id, out _);

        public async Task DeliverAsync(JsonRpcMessage message, CancellationToken cancellationToken) =>
            await WriteMessageAsync(message, cancellationToken).ConfigureAwait(false);

        /// <inheritdoc />
        public override Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(message);

            if (message is JsonRpcMessageWithId { Id: var id } and (JsonRpcResponse or JsonRpcError)
                && _waiting.TryRemove(id, out var waiting))
            {
                _ = waiting.TrySetResult(message);
            }

            // Anything else the server sends of its own accord has nobody to go to: the relay's client hears
            // only answers to what it asked.
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public override ValueTask DisposeAsync()
        {
            SetDisconnected();

            foreach (var waiting in _waiting.Values)
            {
                _ = waiting.TrySetCanceled();
            }

            _waiting.Clear();
            return ValueTask.CompletedTask;
        }
    }
}
