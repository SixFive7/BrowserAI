// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Protocol;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Proxy;

/// <summary>
/// One <c>@playwright/mcp</c> child: the SDK client, the transport its raw bytes
/// can be read from, and the request ids BrowserAI puts on what it sends.
/// </summary>
/// <remarks>
/// <para>
/// <b>There is one of these per child, and there are several children per
/// process.</b> Each session owns one. Splitting it out of
/// <see cref="BrowserProxy"/> is what made that possible: the proxy is the
/// caller-facing server and decides <i>which</i> child a call goes to, and this
/// type is everything about speaking to one. ⚠️ <i>Corrected 2026-10-08
/// (previously "Each session owns one, plus one for the run itself -- the child
/// that answers <c>tools/list</c> before any session exists"): the tool list is
/// compiled into the binary, and the run starts no child of its own.</i>
/// </para>
/// <para>
/// <b>The id on the outgoing request is ours, and the SDK names it when the
/// caller cancels.</b> Since ModelContextProtocol 2.4.0 the SDK's own
/// <c>McpSessionHandler.SendRequestAsync</c> sends <c>notifications/cancelled</c>
/// for a request whose token fires: csharp-sdk#1917 starts the wait before it
/// registers the notification's callback, so the callback runs first, after the
/// request was sent. ⚠️ <i>Corrected 2026-11-17 (previously "The id on the
/// outgoing request is ours, and that is what makes cancellation possible. The SDK
/// never emits <c>notifications/cancelled</c> downstream on either the raw or the
/// typed path: <c>McpSessionHandler</c> has the machinery, but its registration is
/// disposed as <c>tcs.Task.WaitAsync(ct)</c> unwinds and CTS callbacks run LIFO, so
/// the callback is unregistered before it can run. An id we chose is an id we can
/// name in a notification we send ourselves, from the <c>catch</c> -- where it is
/// awaited and cannot fire before the request it names was sent.")</i>: that send
/// became a second notification at 2.4.0, which
/// <c>LosslessPassthroughTests.CancellingACallIsObservedAtTheFakeChild</c> refused,
/// and it is deleted. The id stays ours, because the verbatim payload is kept
/// under it.
/// </para>
/// </remarks>
internal sealed class ChildConnection : IAsyncDisposable
{
    private readonly McpClient _client;
    private readonly ChildLink _link;
    private readonly ILogger _logger;
    private readonly IAsyncDisposable _progressRelay;
    private readonly string _idPrefix;

    /// <summary>
    /// How many processes the job held once the handshake had finished, before any
    /// call could start a browser: node, and the console host Windows puts beside it.
    /// </summary>
    private readonly int _ownProcesses;

    /// <summary>Set once the child has ended, for whoever ends it while it is being ended.</summary>
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private long _requests;
    private int _disposed;

    private ChildConnection(
        McpClient client,
        ChildLink link,
        ILogger logger,
        string idPrefix,
        Func<JsonRpcNotification, CancellationToken, ValueTask> relay)
    {
        _client = client;
        _link = link;
        _logger = logger;
        _idPrefix = idPrefix;
        NegotiatedProtocolVersion = client.NegotiatedProtocolVersion;
        _ownProcesses = JobProcessIds().Count;

        // The child→caller direction, and the only one the SDK gives no
        // server-side seam for: McpClientOptions has no Filters. A *named*
        // notification needs no decorator either way --
        // RegisterNotificationHandler is public on McpSession, which McpClient
        // inherits.
        //
        // ⚠️ IT GOES THROUGH THE TRANSPORT, AND THAT IS WHAT KEEPS THE ORDER.
        // The SDK starts each inbound message's handling without awaiting it, so
        // this handler is entered in an order that is already a race; the
        // transport read the frames in one sequential loop and is the last place
        // the child's own order still exists. link.Session is what ChildLink is
        // for -- see deviation 7 -- and RelayInArrivalOrderAsync is where the
        // wait happens.
        //
        // ⚠️ IT CANNOT KEEP A CALL TO A CHILD THAT HAS DIED WAITING ON A CALLER THAT
        // IS SLOW OR GONE, though the SDK faults such a call only once every running
        // handler has returned (re-verification row 132): the one thing this one waits
        // for is the write to the caller's relay, which reads the background's pipe
        // into a queue without a bound whether or not its client reads, a relay that
        // has gone fails that write or is not written to at all, and the shipped child
        // sends no progress in the first place (row 104, read again 2026-12-26 at
        // @playwright/mcp 0.0.88).
        _progressRelay = client.RegisterNotificationHandler(
            NotificationMethods.ProgressNotification,
            (notification, token) => link.Session.RelayInArrivalOrderAsync(notification, relay, token));
    }

    /// <summary>
    /// The protocol revision BrowserAI speaks <b>to a child</b>, pinned to the
    /// child's measured ceiling.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Pinning is not a tidiness choice.</b> Left null, the SDK client
    /// prefers <c>2026-07-28</c> and probes the child with <c>server/discover</c>
    /// first, bounded by <c>DiscoverProbeTimeout</c> -- five seconds by default.
    /// A child that drops the unknown method instead of answering costs that on
    /// <i>every</i> spawn, against a baseline of about 450 to 500 ms, and it presents
    /// as "browser automation got slow" with no error anywhere. <i>Corrected
    /// 2026-12-26 (previously "a ~300 ms baseline", which had no dated run).</i>
    /// </para>
    /// <para>
    /// It is a provenance stamp, not a target: <c>@playwright/mcp</c> caps here, and
    /// still does at <b>0.0.82</b> -- re-read 2026-09-23 from the resolved payload,
    /// *corrected then (previously "0.0.79 caps here, verified 2026-08-16")*, which
    /// named a version three releases behind what the tree ships. The child never
    /// <i>rejects</i> a version, so a mis-negotiation produces nothing to catch
    /// and <see cref="ConnectAsync"/> asserts on the negotiated value instead.
    /// </para>
    /// </remarks>
    public const string ChildProtocolVersion = "2025-11-25";

    /// <summary>
    /// How long a child gets to answer <c>initialize</c> before BrowserAI calls
    /// it hung.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Set here because the SDK's default is sixty seconds and inheriting it
    /// silently is the worst version of this decision.</b> Measured by reflection
    /// on <c>ModelContextProtocol.Core</c> 2.2.0, 2026-08-18:
    /// <c>McpClientOptions.InitializationTimeout</c> defaults to <c>00:01:00</c>.
    /// Nothing in this repository chose that number, nothing documented it, and
    /// the failure it produces -- <c>Initialization timed out</c> -- carries no
    /// elapsed time, no child identity and none of the child's stderr, so it
    /// reads as a protocol fault and not as a slow start.
    /// </para>
    /// <para>
    /// <b>What is on the far side of it is a node process starting.</b> The child
    /// is <c>node.exe</c> loading <c>cli.js</c> out of a bundled payload; a warm
    /// spawn hands shakes in about half a second (<i>corrected 2026-12-26, previously
    /// "roughly 300 ms"</i>), and a cold one on a contended machine takes seconds. Sixty seconds is therefore not a hang detector at all on a
    /// loaded box -- it is a promptness assertion on somebody else's process
    /// start. Ten minutes is more than two orders of magnitude above the warm
    /// cost and <b>must never be reached by a slow machine</b>; a child that has
    /// not spoken in ten minutes is not starting slowly, it is not starting.
    /// </para>
    /// <para>
    /// <b>Measured 2026-08-17 at unbounded suite parallelism, before this
    /// existed:</b> 46 <c>Initialization timed out</c> failures in one twenty-run
    /// session, none of them a logic fault, all of them this bound expiring while
    /// 419 tests contended for one machine. The suite pins the same value for the
    /// same reason in <c>TestDefaults.InitializationHang</c>.
    /// </para>
    /// </remarks>
    public static TimeSpan ChildInitializationHang { get; } = SessionTimes.ChildInitializationHang;

    /// <summary>The revision actually negotiated, as opposed to the one asked for.</summary>
    public string? NegotiatedProtocolVersion { get; }

    /// <summary>
    /// The child's own process id, or <see langword="null"/> when the child is
    /// not a process at all -- which is the in-process test layer and nothing
    /// else.
    /// </summary>
    public int? ProcessId => (_link.Session as ChildProcessSession)?.ProcessId;

    /// <summary>
    /// Whether the child behind this connection has gone, so that nothing sent
    /// to it can ever be answered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two instruments, and the weaker one is not enough on its own.</b>
    /// <c>IsConnected</c> is the transport's own state and goes false when the
    /// read loop reaches end-of-stream -- which is what a killed child looks like
    /// and the only signal a transport with no process behind it has.
    /// <see cref="ChildProcessSession.HasExited"/> is the process handle, and it
    /// answers the case the first one cannot see: a grandchild that inherited
    /// the write end holds the pipe open after the child itself is gone, so the
    /// transport reads as connected to a process that no longer exists.
    /// </para>
    /// <para>
    /// ⚠️ <b>Neither is a pid lookup, and that is deliberate and not
    /// incidental.</b> Asking the machine whether a number is running answers
    /// about whoever wears that number now; the handle answers about the process
    /// this connection started, and a handle held open is what stops the number
    /// being reused at all.
    /// </para>
    /// <para>
    /// <b>A child on its way out is alive until one of the two says otherwise.</b>
    /// That is what keeps a resume from tearing down a child that was merely
    /// slow, and it is why this asks the kernel and not a timer.
    /// </para>
    /// </remarks>
    public bool ChildHasGone =>
        !_link.Session.IsConnected
        || (_link.Session is ChildProcessSession process && process.HasExited);

    /// <summary>
    /// Every process the kernel currently reports in this child's job: the node
    /// child, the browser it launched and every helper under it.
    /// </summary>
    /// <remarks>
    /// <b>The kernel's own membership list and not a tally anybody keeps</b>,
    /// which is what lets the idle close report <c>11 → 1</c> as evidence instead
    /// of asserting that a browser went. It is also the only question about
    /// browser processes this product can ask <i>per session</i>: an image-path
    /// scan of the machine cannot tell one session's Chromium from another's.
    /// <i>Corrected 2026-10-03 by addition: the idle close reports
    /// <c>11 → 0</c> since it ends the whole child, and the node child never stood
    /// alone in the job. See <see cref="HoldsMoreThanItsOwnProcesses"/>.</i>
    /// </remarks>
    /// <returns>The pids, or empty when the child is not a process.</returns>
    public IReadOnlyList<int> JobProcessIds() =>
        (_link.Session as ChildProcessSession)?.Job.ProcessIds() ?? [];

    /// <summary>
    /// The child's job, which holds the node child, its console host and the browser it
    /// launched, or <see langword="null"/> when the child is not a process.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-12 for the page's CPU and memory (59 b)</b>: the job's own CPU total
    /// and its members are what one session uses, and nothing outside the session is in it.
    /// </remarks>
    internal Interop.JobObject? Job => (_link.Session as ChildProcessSession)?.Job;

    /// <summary>
    /// Whether the job holds more processes than the child had of its own when it
    /// connected: a browser, or what is left of one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Counted against the child's own processes and never against one.</b>
    /// <i>Corrected 2026-10-03 (previously every reader asked whether the job held
    /// more than one process, "anything in the child's job besides the node child
    /// itself")</i>: Windows puts a console host in the job beside node
    /// ([kb](../../../internals/kb/windows/job-objects.md)), so the job holds two processes
    /// before any browser starts and two again after a <c>browser_close</c>,
    /// measured 2026-10-03 at <c>@playwright/mcp</c> 0.0.82 and 0.0.83 in every run
    /// of both families. Counted against one, every real child read as having a
    /// browser up, and a <c>browser_close</c> sent on that reading starts a browser
    /// in order to close it.
    /// </para>
    /// <para>
    /// <b>Read at the handshake</b>, because no browser can be up before the first
    /// call, so whatever the job holds then is the child's own. A child that is not
    /// a process holds nothing and reads <see langword="false"/>.
    /// </para>
    /// </remarks>
    /// <returns>Whether processes beyond the child's own are in its job.</returns>
    public bool HoldsMoreThanItsOwnProcesses() => JobProcessIds().Count > _ownProcesses;

    /// <summary>Connects to a child over a transport and completes the handshake.</summary>
    /// <param name="transport">The transport. The SDK client owns it once this returns.</param>
    /// <param name="loggerFactory">Where this connection and its transport log.</param>
    /// <param name="idPrefix">The namespace for the request ids this connection allocates.</param>
    /// <param name="relay">Where a child's progress notifications go.</param>
    /// <param name="cancellationToken">Cancels the connect.</param>
    /// <returns>The connected child.</returns>
    /// <exception cref="InvalidOperationException">The child negotiated a revision other than the pinned one.</exception>
    public static async Task<ChildConnection> ConnectAsync(
        IClientTransport transport,
        ILoggerFactory loggerFactory,
        string idPrefix,
        Func<JsonRpcNotification, CancellationToken, ValueTask> relay,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        var logger = loggerFactory.CreateLogger<ChildConnection>();
        var link = new ChildLink(transport);

        var client = await McpClient.CreateAsync(
            link,
            new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "BrowserAI", Version = BuildVersion.Current },
                ProtocolVersion = ChildProtocolVersion,

                // Never left at the SDK's 60 s default. See ChildInitializationHang.
                InitializationTimeout = ChildInitializationHang,
            },
            loggerFactory,
            cancellationToken).ConfigureAwait(false);

        try
        {
            var negotiated = client.NegotiatedProtocolVersion;

            ProxyLog.ChildProtocolNegotiated(logger, ChildProtocolVersion, negotiated ?? "<none>");

            // The SDK refuses EVERY value but the pinned one, not only a lower
            // one, so this cannot currently fire -- seven arms, measured
            // 2026-09-23 @ ModelContextProtocol 2.2.0
            // ([kb](../../../internals/kb/mcp/protocol.md#the-sdk-refuses-every-protocol-version-but-the-pinned-one----measured-2026-09-23)).
            // Kept deliberately:
            // the SDK documents only that it "refuses to downgrade below it", so
            // an upward or lateral echo is unpoliced BY CONTRACT even though
            // 2.2.0 polices it in fact, and this is the only place a
            // mis-negotiation would ever be visible.
            // *Corrected 2026-09-23 (previously "The SDK refuses to negotiate
            // BELOW a pinned version and throws, so this fires only on a
            // disagreement it does not police".)*
            if (!string.Equals(negotiated, ChildProtocolVersion, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The child negotiated protocol '{negotiated ?? "<none>"}', not the requested '{ChildProtocolVersion}'. The child caps or echoes silently and never rejects, so this is the only place a mis-negotiation is visible.");
            }

            return new ChildConnection(client, link, logger, idPrefix, relay);
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Sends one request to the child and reports whatever came back.</summary>
    /// <param name="method">The JSON-RPC method.</param>
    /// <param name="parameters">Its parameters, forwarded as they arrived.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The answer, which may be a result, the child's own error, or a failure to answer at all.</returns>
    /// <exception cref="OperationCanceledException">The caller cancelled. The child has been told.</exception>
    public async Task<ChildAnswer> AskAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
    {
        // Before anything is registered or sent: a request whose caller has already
        // gone is not sent at all.
        cancellationToken.ThrowIfCancellationRequested();

        var name = _idPrefix + Interlocked.Increment(ref _requests).ToString(CultureInfo.InvariantCulture);
        var childId = new RequestId(name);

        var request = new JsonRpcRequest
        {
            Id = childId,
            Method = method,
            Params = parameters,
        };

        _link.Session.Watch(childId);

        ProxyLog.Forwarding(_logger, method, name, cancellationToken.CanBeCanceled);

        try
        {
            var response = await _client.SendRequestAsync(request, cancellationToken).ConfigureAwait(false);

            return new ChildAnswer
            {
                Response = response,
                Payload = TakePayload(childId, wantError: false),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller's own cancellation, which the SDK reports to the child
            // by the id above. It is the caller's to see, and the catch below must
            // not turn it into the child failing to answer.
            throw;
        }
        catch (OperationCanceledException failure)
        {
            // ⚠️ NOT THE CALLER'S, added 2026-10-03. The SDK ends a request it
            // is still waiting on with a TaskCanceledException when its own
            // client is disposed -- watched that day in the rig, from
            // `McpSessionHandler.SendRequestAsync` -- which is what happens to a
            // call outstanding when a resume or a shutdown ends the child under
            // it, and the armed-close wedge is exactly that call. Rethrown, it
            // reached the caller's server as a cancellation the caller never
            // made, and the caller was answered with nothing at all. It is the
            // child failing to answer, and is reported as that.
            return new ChildAnswer { TransportFailure = failure };
        }
        catch (McpProtocolException failure)
        {
            return new ChildAnswer
            {
                ProtocolFailure = failure,
                Payload = TakePayload(childId, wantError: true),
            };
        }
#pragma warning disable CA1031 // Anything else is the child failing to answer at all, and the caller must be told and not left waiting.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return new ChildAnswer { TransportFailure = failure };
        }
        finally
        {
            _link.Session.Forget(childId);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// ⚠️ <b>Every caller returns once the child has ended, since 2026-12-26</b> (previously
    /// only the first, and any other returned at once). A caller that leaves its close leaves
    /// the end of the child behind it, and a destroy or a resume that comes meanwhile is about
    /// to delete or open what the child's tree still holds. A failure is the first caller's
    /// alone.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            await _ended.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            await _progressRelay.DisposeAsync().ConfigureAwait(false);

            // Disposing the client closes the transport, which closes the child's
            // stdin -- upstream's own graceful teardown path -- and then closes the
            // job handle, which is what guarantees no browser is left behind.
            await _client.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _ = _ended.TrySetResult();
        }
    }

    private VerbatimPayload? TakePayload(RequestId childId, bool wantError) =>
        _link.Session.TryTakePayload(childId, out var payload) && payload.IsError == wantError
            ? payload
            : null;
}

/// <summary>What one request to a child produced.</summary>
/// <remarks>
/// Three outcomes and not two, because they reach the caller as three
/// different frames: the child's result, the child's own JSON-RPC error, and the
/// child not answering at all. Collapsing the last two would produce the failure
/// shape this project exists to eliminate -- an error naming no cause.
/// </remarks>
internal sealed record ChildAnswer
{
    /// <summary>The child's response, when it answered.</summary>
    public JsonRpcResponse? Response { get; init; }

    /// <summary>The child's own JSON-RPC error, when it answered with one.</summary>
    public McpProtocolException? ProtocolFailure { get; init; }

    /// <summary>Why the child did not answer at all, when it did not.</summary>
    public Exception? TransportFailure { get; init; }

    /// <summary>
    /// The exact bytes of the child's <c>result</c> or <c>error</c> member, when
    /// the transport captured them.
    /// </summary>
    public VerbatimPayload? Payload { get; init; }
}
