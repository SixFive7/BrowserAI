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

/// <summary>
/// The relay's handshake, answered by the MCP SDK's own server in memory, built
/// from the options every caller-facing server of this product is built from.
/// </summary>
/// <remarks>
/// <para>
/// <b>The SDK answers, so nothing about the protocol is written twice.</b> The
/// revision negotiated at <c>initialize</c>, the answer to <c>server/discover</c>,
/// <c>ping</c>, the <c>-32601</c> for a method nobody serves and the removal of the
/// logging capability the SDK would otherwise advertise all come from
/// <see cref="BrowserProxy.CallerFacingOptions"/> and the SDK behind it, so a pin
/// added there applies to the relay by construction and the relay can never
/// introduce itself differently from the server it replaced.
/// </para>
/// <para>
/// ⚠️ <b>Two servers since 2026-12-25, one for each revision a client may open at</b>
/// (previously one, pinned to <c>2025-11-25</c>). The SDK offers one revision or every
/// revision it implements, and BrowserAI offers two, so each server is pinned to its own
/// and the engine says which one a frame is for. The one of <c>2025-11-25</c> is the
/// server that answered before, built from the same options and handed the same frames, so
/// a client at that revision reads what it read.
/// </para>
/// <para>
/// <b>It has no tool handlers, deliberately.</b> <c>tools/list</c> is answered by the
/// engine from the list built into the binary and <c>tools/call</c> goes to the
/// background; handed either, this refuses with an exception, so a routing mistake
/// cannot turn into a quiet <c>-32601</c>. <i>Added 2026-12-25 by addition:</i>
/// <c>subscriptions/listen</c> is the engine's as well, and the SDK's own handler for it
/// would hold the request open for as long as the client does, which would stop the
/// engine's loop at it. A request whose metadata is wrong is the exception to all three:
/// the SDK refuses it before it looks at the method (<see cref="RefuseAsync"/>).
/// </para>
/// <para>
/// <b>The SDK is given no logger, on purpose.</b> At its finer levels it writes whole
/// messages, <c>params</c> and all, and the relay's rule is that no record carries a
/// frame's contents. What this server answers is the protocol's own bookkeeping, and
/// a frame it cannot read is logged by the engine, by its length.
/// </para>
/// </remarks>
internal sealed class SdkHandshake : IHandshake, IAsyncDisposable
{
    private readonly Lazy<InMemoryServer> _handshake = new(static () => new(BrowserProxy.CallerFacingOptions()));
    private readonly Lazy<InMemoryServer> _modern = new(static () => new(ModernOptions()));

    private int _disposed;

    private SdkHandshake()
    {
    }

    /// <summary>Makes the handshake, whose servers each start with the first frame that is theirs.</summary>
    /// <remarks>
    /// <b>Most connections need one of the two</b>, and a client that waits three seconds for
    /// its first answer waits for whatever is started before it. <i>Added 2026-12-26
    /// (previously both were started here).</i>
    /// </remarks>
    /// <returns>The handshake, serving.</returns>
    public static SdkHandshake Start() => new();

    /// <inheritdoc />
    public Task<byte[]?> AnswerAsync(byte[] frame, CancellationToken cancellationToken) =>
        AskAsync(_handshake, frame, IsAToolMethod, cancellationToken);

    /// <inheritdoc />
    public Task<byte[]?> AnswerModernAsync(byte[] frame, CancellationToken cancellationToken) =>
        AskAsync(_modern, frame, static request => IsAToolMethod(request) || request.Method is RequestMethods.SubscriptionsListen, cancellationToken);

    /// <inheritdoc />
    public async Task<byte[]> RefuseAsync(byte[] frame, CancellationToken cancellationToken) =>
        await AskAsync(_modern, frame, static _ => false, cancellationToken).ConfigureAwait(false)
            ?? throw new ArgumentException("Only a request can be refused.", nameof(frame));

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        foreach (var server in new[] { _handshake, _modern })
        {
            if (server.IsValueCreated)
            {
                await server.Value.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static bool IsAToolMethod(JsonRpcRequest request) =>
        request.Method is RequestMethods.ToolsList or RequestMethods.ToolsCall;

    private static async Task<byte[]?> AskAsync(Lazy<InMemoryServer> server, byte[] frame, Func<JsonRpcRequest, bool> isRoutedElsewhere, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);

        var message = JsonLines.Parse(new ReadOnlySequence<byte>(frame))
            ?? throw new ArgumentException("The frame is JSON null, not a message.", nameof(frame));

        if (message is JsonRpcRequest routed && isRoutedElsewhere(routed))
        {
            throw new InvalidOperationException(
                $"'{routed.Method}' reached the handshake. The relay answers the tool list from the binary, passes calls to the background and keeps subscriptions itself; none may reach the SDK's server, which has no tool handlers and would hold a subscription open.");
        }

        return await server.Value.AskAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The options of the server for the later revision, whose subscriptions nobody opens here.</summary>
    /// <remarks>
    /// <b>A handler that refuses, in the place of the SDK's own</b>, which keeps the request
    /// open: a subscription reaches this server only when the engine could not read its
    /// metadata, and the SDK refuses that before it comes here, unless the two ever differ
    /// over what is readable.
    /// </remarks>
    /// <returns>The options.</returns>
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

        /// <summary>Hands the server one message and waits for its answer, when it is a request.</summary>
        /// <param name="message">The message.</param>
        /// <param name="cancellationToken">Ends the wait.</param>
        /// <returns>The answer's frame, or <see langword="null"/> for a message nobody answers.</returns>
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

            // Completing the channel is what ends the server's read loop; the token
            // alone ends a read only between messages.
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

    /// <summary>
    /// A transport with no wire: the engine's frames go in through its channel, and the
    /// server's answers come out to whoever is waiting for that id.
    /// </summary>
    private sealed class HandshakeTransport : TransportBase
    {
        private readonly ConcurrentDictionary<RequestId, TaskCompletionSource<JsonRpcMessage>> _waiting = new();

        public HandshakeTransport()
            : base("BrowserAI relay handshake", NullLoggerFactory.Instance)
        {
            SetConnected();
        }

        /// <summary>Registers interest in the answer to one request, before it is delivered.</summary>
        /// <param name="id">The request's id.</param>
        /// <returns>The answer, when the server sends it.</returns>
        public Task<JsonRpcMessage> Expect(RequestId id)
        {
            var answer = new TaskCompletionSource<JsonRpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

            return _waiting.TryAdd(id, answer)
                ? answer.Task
                : throw new InvalidOperationException($"A request with the id {id} is already waiting for the handshake's answer.");
        }

        /// <summary>Stops waiting for one request's answer.</summary>
        /// <param name="id">The request's id.</param>
        public void Forget(RequestId id) => _waiting.TryRemove(id, out _);

        /// <summary>Hands one client message to the server.</summary>
        /// <param name="message">The message.</param>
        /// <param name="cancellationToken">Ends the hand-over.</param>
        /// <returns>The hand-over.</returns>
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

            // Anything else the server sends of its own accord has nobody to go to:
            // the relay's client hears only answers to what it asked.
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
