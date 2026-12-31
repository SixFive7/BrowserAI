// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Page;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Background;

/// <summary>Where the background stands, as a new connection meets it.</summary>
internal enum BackgroundState
{
    /// <summary>Serving.</summary>
    Serving,

    /// <summary>
    /// An update installs and is not handed over yet: a new relay is refused with the update sentence,
    /// and everything else is served.
    /// </summary>
    /// <remarks>
    /// The relays already known are told to end and the sessions are closed first, which can take a
    /// minute each. A relay let in meanwhile would hear nothing of the update and lose its session with
    /// the background. A hand-over that fails sets <see cref="Serving"/> again.
    /// </remarks>
    Installing,

    /// <summary>Ending for an update: a new relay is refused with the update sentence.</summary>
    Updating,

    /// <summary>Ending for any other reason.</summary>
    Stopping,
}

/// <summary>What the background does for a connection that is not a relay's.</summary>
internal interface IBackgroundVerbs
{
    /// <summary>Where the background stands.</summary>
    BackgroundState State { get; }

    /// <summary>A person's start: a new tab's address on a page.</summary>
    /// <param name="page">The page asked for, or <see langword="null"/> for the status page.</param>
    /// <returns>The address, or <see langword="null"/> with the reason when none could be handed out.</returns>
    Task<(string? Address, string? Refusal)> ShowAsync(string? page);

    /// <summary>The uninstall hook's stop: close every session cleanly and end.</summary>
    void Stop();

    /// <summary>A folder link's start: whether the link carries the page's token, and what it opens.</summary>
    Task<LinkAnswer> LinkAsync(LinkAsk ask);
}

/// <summary>
/// The background's pipe, where every relay, every person's start and the uninstall hook reach it.
/// </summary>
/// <remarks>
/// <para>
/// The first message on a connection says what the connection is (<see cref="BackgroundPipe"/>). A
/// relay's greeting makes it a relay's, which carries its client's MCP traffic for as long as it
/// stays open. The others are answered and closed.
/// </para>
/// <para>
/// The constructor takes the name with <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c>, so a second background
/// for the same user, install root and data root fails there, before it has served anybody. It never
/// ends on its own: it stays until sign-out, an update, a stop or a crash.
/// </para>
/// </remarks>
internal sealed partial class BackgroundServer : IAsyncDisposable
{
    /// <summary>The longest first message accepted: a greeting is a few hundred bytes.</summary>
    public const int FirstFrameLimit = 64 * 1024;

    /// <summary>The kind of the refusal in <c>data.refusal</c> when no first message came within <see cref="FirstFrameBound"/>.</summary>
    public const string RefusedForNoFirstMessage = Relay.RelayProtocol.RefusedForNoFirstMessage;

    /// <summary>
    /// How long a connection may take to send its first message, after which it is refused with a
    /// sentence and closed. As long as a relay leaves a silent background before it calls it hung,
    /// because a busy PC can keep a connection from its first message for a long time.
    /// </summary>
    public static TimeSpan FirstFrameBound { get; } = RelayConstants.HangBound;

    /// <summary>
    /// The refusal while an update installs. No model reads the sentence: a relay reads the kind and
    /// answers its own update text. A JSON-RPC error must carry a message, and this is it.
    /// </summary>
    private static readonly (string Kind, string Sentence) RefusedForTheInstall =
        (RelayProtocol.RefusedForAnUpdate, "BrowserAI is installing an update, so this background takes no new client.");

    private readonly SessionHost _host;
    private readonly BackgroundIdentity _identity;
    private readonly RelayRoster _roster;
    private readonly IBackgroundVerbs _verbs;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<Task> _serving = [];

    private Task _listening = Task.CompletedTask;
    private SafeFileHandle? _first;
    private int _started;
    private int _disposed;

    /// <summary>Takes the pipe's name.</summary>
    /// <param name="host">The sessions.</param>
    /// <param name="identity">Who this background is, for a relay's greeting.</param>
    /// <param name="roster">Every relay, kept for the update.</param>
    /// <param name="verbs">What a person's start and a stop are answered with.</param>
    /// <param name="loggerFactory">Where the connections log.</param>
    /// <exception cref="IOException">
    /// The name is taken: another background serves it, and <see cref="Exception.HResult"/> is
    /// <c>HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED)</c>, the answer <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c> gives.
    /// </exception>
    /// <exception cref="System.ComponentModel.Win32Exception">The current user's security descriptor for the pipe could not be built.</exception>
    public BackgroundServer(SessionHost host, BackgroundIdentity identity, RelayRoster roster, IBackgroundVerbs verbs, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(verbs);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _host = host;
        _identity = identity;
        _roster = roster;
        _verbs = verbs;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<BackgroundServer>();

        // Here and not in Start, so that a second background fails before it does anything else.
        _first = NamedPipes.CreateStreamServer(identity.PipeName);
    }

    /// <summary>The pipe it serves.</summary>
    public string Name => _identity.PipeName;

    /// <summary>For tests, which hold the listener here: awaited once a connection is accepted and before it is served.</summary>
    internal Func<Task>? Accepted { get; init; }

    /// <summary>
    /// For tests, which hold a connection open here: awaited once its conversation has begun and before
    /// its first message is read.
    /// </summary>
    internal Func<Task>? Serving { get; init; }

    /// <summary>
    /// For tests, which hold a relay here: awaited once its greeting is answered and before it is in the
    /// roster.
    /// </summary>
    internal Func<Task>? Greeted { get; init; }

    /// <summary>The clock <see cref="FirstFrameBound"/> runs on. A test moves one by hand.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Makes the pipe's next instance. A test makes one fail.</summary>
    internal Func<string, SafeFileHandle> NextInstance { get; init; } = NamedPipes.CreateStreamInstance;

    /// <summary>How many connections are still open, which is what a stop waits for. For tests.</summary>
    internal int OpenConnections
    {
        get
        {
            lock (_serving)
            {
                return _serving.Count(static task => !task.IsCompleted);
            }
        }
    }

    /// <summary>Starts accepting.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) is not 0)
        {
            return;
        }

        _listening = Task.Run(ListenAsync, CancellationToken.None);
        BackgroundServerLog.Listening(_logger, _identity.PipeName);
    }

    /// <summary>Stops accepting and ends every connection.</summary>
    public void Stop()
    {
        try
        {
            _stopping.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Disposal is already under way.
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        Stop();

        // Before the list is taken: the listener may still add a connection until it has left its loop, and
        // one that is missed here would run on past the stop.
        await _listening.ConfigureAwait(false);

        Task[] serving;

        // The list drops an ended connection only when the next is accepted, so the ended ones go here.
        lock (_serving)
        {
            _ = _serving.RemoveAll(static task => task.IsCompleted);
            serving = [.. _serving];
        }

        if (serving.Length > 0)
        {
            BackgroundServerLog.WaitingForConnections(_logger, serving.Length);
        }

        try
        {
            await Task.WhenAll(serving).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Each connection reports its own failure; disposal only waits for them to end.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        _first?.Dispose();
        _stopping.Dispose();
    }

    /// <summary>Takes connections until the stop, and hands each one over.</summary>
    /// <remarks>
    /// Only the stop ends it: a listener that gave up would leave a background with sessions that no
    /// client can reach. A failure is tried again after <see cref="ProcessBounds.BackgroundAcceptRetry"/>,
    /// and only the first of a run of them is logged. An instance is let go only once the next one
    /// exists, because without one of ours another process could take the name.
    /// </remarks>
    private async Task ListenAsync()
    {
        var listening = Interlocked.Exchange(ref _first, null)!;
        var waited = false;
        var connected = false;
        var failing = false;

        try
        {
            while (!_stopping.IsCancellationRequested)
            {
                try
                {
                    // Once per instance: after a failure the client it has is still there, or it has none and is
                    // replaced below.
                    if (!waited)
                    {
                        waited = true;
                        connected = await NamedPipes.WaitForClientAsync(listening, _stopping.Token).ConfigureAwait(false);

                        if (!connected)
                        {
                            break;
                        }
                    }

                    // The next instance before the connected one is handed over, so that the name never stands without
                    // one of ours.
                    var next = NextInstance(_identity.PipeName);
                    var taken = listening;
                    var serve = connected;

                    listening = next;
                    waited = false;
                    connected = false;

                    if (!serve)
                    {
                        taken.Dispose();
                        continue;
                    }

                    var client = NamedPipes.ClientProcessIdOf(taken);

                    if (Accepted is { } accepted)
                    {
                        await accepted().ConfigureAwait(false);
                    }

                    Serve(taken, client);
                    failing = false;
                }
#pragma warning disable CA1031 // The listener's own boundary: a pipe that fails is a log line and another try, and the sessions run on.
                catch (Exception failure)
#pragma warning restore CA1031
                {
                    if (!failing)
                    {
                        BackgroundServerLog.ListenerFailed(_logger, _identity.PipeName, ProcessBounds.BackgroundAcceptRetry.TotalSeconds, failure);
                    }

                    failing = true;
                    await Task.Delay(ProcessBounds.BackgroundAcceptRetry, Clock, _stopping.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }
        }
        finally
        {
            listening.Dispose();
        }
    }

    private void Serve(SafeFileHandle connected, int? client)
    {
        var serving = Task.Run(() => ConverseAsync(connected, client), CancellationToken.None);

        lock (_serving)
        {
            _ = _serving.RemoveAll(static task => task.IsCompleted);
            _serving.Add(serving);
        }
    }

    private async Task ConverseAsync(SafeFileHandle connected, int? client)
    {
        FileStream stream;

        try
        {
            stream = new FileStream(connected, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
        }
        catch
        {
            // The stream never took the handle, so nothing else will close it.
            connected.Dispose();
            throw;
        }

        // Every path closes it here. A relay's transport closes it as well, and a second close of a stream
        // does nothing.
        await using (stream.ConfigureAwait(false))
        {
            try
            {
                if (Serving is { } serving)
                {
                    await serving().ConfigureAwait(false);
                }

                var (first, refused) = await ReadOrRefuseAsync(stream, client).ConfigureAwait(false);

                if (refused)
                {
                    return;
                }

                if (first is not JsonRpcRequest request)
                {
                    BackgroundServerLog.NotARequest(_logger, client ?? 0);
                    return;
                }

                switch (request.Method)
                {
                    case BackgroundPipe.Show:
                        await AnswerShowAsync(stream, request).ConfigureAwait(false);
                        return;

                    case BackgroundPipe.Alive:
                        // Of the pipe alone: whatever the page or a session waits for, it says that this process serves.
                        await WriteAsync(stream, new JsonRpcResponse { Id = request.Id, Result = new JsonObject { ["pid"] = Environment.ProcessId } }).ConfigureAwait(false);
                        return;

                    case BackgroundPipe.Stop:
                        await AnswerStopAsync(stream, request, client).ConfigureAwait(false);
                        return;

                    case BackgroundPipe.Link:
                        await AnswerLinkAsync(stream, request, client).ConfigureAwait(false);
                        return;

                    case RelayProtocol.Hello:
                        await ServeRelayAsync(stream, request, client).ConfigureAwait(false);
                        return;

                    default:
                        await WriteAsync(stream, Refusal(request.Id, (int)McpErrorCode.MethodNotFound, $"A connection to the background's pipe starts with '{RelayProtocol.Hello}', '{BackgroundPipe.Show}', '{BackgroundPipe.Alive}', '{BackgroundPipe.Stop}' or '{BackgroundPipe.Link}', and this one sent '{request.Method}'.", "method")).ConfigureAwait(false);
                        return;
                }
            }
            catch (OperationCanceledException)
            {
                // The background is stopping.
            }
#pragma warning disable CA1031 // A connection's own boundary: one that fails costs that connection, never the background.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                BackgroundServerLog.ConnectionFailed(_logger, client ?? 0, failure);
            }
        }
    }

    /// <summary>
    /// A stop: answered first, because the asker reads the pid from the answer, and done even when the
    /// answer cannot be written. An install or uninstall hook that is ended in that moment has asked all
    /// the same.
    /// </summary>
    private async Task AnswerStopAsync(FileStream stream, JsonRpcRequest request, int? client)
    {
        BackgroundServerLog.StopAsked(_logger, client ?? 0);

        try
        {
            await WriteAsync(stream, new JsonRpcResponse { Id = request.Id, Result = new JsonObject { ["stopping"] = true, ["pid"] = Environment.ProcessId } }).ConfigureAwait(false);
        }
        catch (IOException failure)
        {
            BackgroundServerLog.StopNotAnswered(_logger, client ?? 0, failure);
        }
        finally
        {
            _verbs.Stop();
        }
    }

    private async Task AnswerShowAsync(FileStream stream, JsonRpcRequest request)
    {
        var (address, refusal) = await _verbs.ShowAsync(WireJson.TextMember(request.Params, "page")).ConfigureAwait(false);

        // The product's own verbs always say why they give no address. An error needs a message, whatever
        // another implementation answers.
        await WriteAsync(
            stream,
            address is { } handed
                ? new JsonRpcResponse { Id = request.Id, Result = new JsonObject { ["address"] = handed, ["pid"] = Environment.ProcessId } }
                : Refusal(request.Id, (int)McpErrorCode.InternalError, refusal ?? "The background could not hand out a tab.", "show")).ConfigureAwait(false);
    }

    /// <summary>
    /// A folder link's start: the verbs say whether the link is the page's and what it opens. The process
    /// that asked opens the folder itself: the browser had Windows start it, so its window may come to
    /// the front, and one of the background's may not.
    /// </summary>
    private async Task AnswerLinkAsync(FileStream stream, JsonRpcRequest request, int? client)
    {
        var parameters = request.Params;
        var ask = LinkAskOf(parameters);

        if (ask is null)
        {
            await WriteAsync(stream, Refusal(request.Id, (int)McpErrorCode.InvalidParams, "This folder link's question names no folder and no session the page draws.", "link")).ConfigureAwait(false);
            return;
        }

        var answer = await _verbs.LinkAsync(ask).ConfigureAwait(false);
        var described = PageLinks.Described(ask);

        switch (answer)
        {
            case LinkAnswer.Open open:
                BackgroundServerLog.LinkAnswered(_logger, client ?? 0, described);
                await WriteAsync(stream, new JsonRpcResponse { Id = request.Id, Result = new JsonObject { ["open"] = open.Directory } }).ConfigureAwait(false);
                return;

            case LinkAnswer.Refused refused:
                BackgroundServerLog.LinkRefused(_logger, client ?? 0, described, refused.Sentence);
                await WriteAsync(stream, Refusal(request.Id, (int)McpErrorCode.InvalidParams, refused.Sentence, "link")).ConfigureAwait(false);
                return;
        }
    }

    /// <summary>A link start's question, as its parameters carry it, or <see langword="null"/> for one that names nothing the page draws.</summary>
    private static LinkAsk? LinkAskOf(JsonNode? parameters) =>
        (WireJson.TextMember(parameters, "verb"), WireJson.TextMember(parameters, "token")) switch
        {
            (_, null or "") => null,
            ("open-folder", { } token) when WireJson.TextMember(parameters, "folder") is { Length: > 0 } folder => new LinkAsk(LinkVerb.OpenFolder, token, Folder: folder),
            ("open-session", { } token) when WireJson.TextMember(parameters, "session") is { Length: > 0 } session => new LinkAsk(LinkVerb.OpenSession, token, Session: session),
            _ => null,
        };

    private async Task ServeRelayAsync(FileStream stream, JsonRpcRequest hello, int? relayPid)
    {
        var parameters = hello.Params;
        var build = WireJson.TextMember(parameters, "build");
        var dataRoot = WireJson.TextMember(parameters, "dataRoot");

        if (Judge(build, dataRoot) is { } refused)
        {
            await RefuseRelayAsync(stream, hello.Id, relayPid, refused).ConfigureAwait(false);
            return;
        }

        // The client's folder, for the words a model reads about this conversation.
        var connection = new CallerConnection(relayPid) { Folder = WireJson.TextMember(parameters, "folder") };
        var greeting = new RelayGreeting(
            Id: string.Create(CultureInfo.InvariantCulture, $"{relayPid ?? 0}-{connection.Number}"),
            RelayPid: relayPid ?? 0,
            ClientPid: WireJson.Value<int>(parameters?["clientPid"]),
            ClientName: WireJson.TextMember(parameters?["client"], "name"),
            ClientVersion: WireJson.TextMember(parameters?["client"], "version"),
            Folder: WireJson.TextMember(parameters, "folder"),
            Reconnect: Enum.TryParse<RelayReconnect>(WireJson.TextMember(parameters, "reconnect"), out var reconnect) ? reconnect : RelayReconnect.Unknown,
            Conversation: ConversationFacts.From(parameters?[ConversationFacts.Member]),
            Window: WireJson.TextMember(parameters, ConversationFacts.WindowMember));
        var idleAt = RelayWire.Instant(WireJson.TextMember(parameters, "idleAt")) ?? DateTimeOffset.UtcNow;

        // Before the answer: from the answer on the relay passes on its client's calls, and an update that
        // did not see it could cut one off.
        if (!_roster.TryReserve(greeting, idleAt))
        {
            await RefuseRelayAsync(stream, hello.Id, relayPid, RefusedForTheInstall).ConfigureAwait(false);
            return;
        }

        try
        {
            await ServeAdmittedRelayAsync(stream, hello.Id, greeting, connection, idleAt).ConfigureAwait(false);
        }
        finally
        {
            _roster.Release(greeting.Id);
        }
    }

    /// <summary>Tells a relay why it is not served.</summary>
    private async Task RefuseRelayAsync(FileStream stream, RequestId hello, int? relayPid, (string Kind, string Sentence) refused)
    {
        var inWords = RefusalInWords(refused.Kind);

        BackgroundServerLog.RelayRefused(_logger, relayPid ?? 0, inWords);
        await WriteAsync(stream, Refusal(hello, (int)McpErrorCode.InvalidRequest, refused.Sentence, refused.Kind)).ConfigureAwait(false);
    }

    /// <summary>Answers the greeting of a relay the roster has a place for, and serves it until its connection ends.</summary>
    private async Task ServeAdmittedRelayAsync(FileStream stream, RequestId hello, RelayGreeting greeting, CallerConnection connection, DateTimeOffset idleAt)
    {
        await WriteAsync(stream, new JsonRpcResponse
        {
            Id = hello,
            Result = new JsonObject { ["build"] = _identity.Build, ["pid"] = Environment.ProcessId },
        }).ConfigureAwait(false);

        if (Greeted is { } greeted)
        {
            await greeted().ConfigureAwait(false);
        }

        BackgroundServerLog.RelayConnected(_logger, greeting.Id, greeting.ClientName ?? "unnamed client", greeting.ClientPid ?? 0);

#pragma warning disable CA2000 // The link owns the transport from here and closes it; the transport owns the stream.
        var transport = new PipeServerTransport(stream, $"BrowserAI relay {greeting.Id}", _loggerFactory);
#pragma warning restore CA2000

        // A client has left when its connection closes, and not only when the MCP server's end below
        // returns: that waits for every handler, and one may still be writing to a session's store, or
        // running a page's script that has no limit. Another conversation would be told meanwhile that this
        // one drives the session. What a call still running holds is judged by CallInHand.
        var link = new RelayLink(transport, $"BrowserAI relay link {greeting.Id}", (_, notice) => _roster.Heard(greeting.Id, notice), connection, () => TheClientWent(greeting.Id, connection), _loggerFactory);

        await using var linkScope = link.ConfigureAwait(false);

        // The relay's process is held while it is connected, for the page's CPU and memory. The pid is the
        // one Windows read off this connection, which still stands.
        var ending = _roster.Add(greeting, link, idleAt, connection.ClientProcessId is { } pid ? BrowserProcesses.HoldConnected(pid) : null, _stopping.Token);

        if (ending is not null)
        {
            // An update that a person installs ended the relays while this one's greeting was answered. A session
            // that one of its calls opened now would end with this process.
            await WaitForItsEndAsync(ending, greeting.Id, connection).ConfigureAwait(false);
            return;
        }

        var proxy = _host.Accept(connection);

        try
        {
            var server = McpServer.Create(link, proxy.ServerOptions(), _loggerFactory);

            await using var serverScope = server.ConfigureAwait(false);

            try
            {
                await server.RunAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The background is stopping. The detach below still runs.
            }
        }
        finally
        {
            // A connection the background itself ended, by stopping, closed no pipe first.
            TheClientWent(greeting.Id, connection);

            _roster.Remove(greeting.Id);

            // The detach: what this connection drove is judged, kept or let go, and nothing else in the
            // background is touched.
            await proxy.DisposeAsync().ConfigureAwait(false);

            BackgroundServerLog.RelayDisconnected(_logger, greeting.Id, _roster.Count, _host.Sessions.HeldCount);
        }
    }

    /// <summary>Waits until a relay that an update ends has gone, without serving it anything.</summary>
    private async Task WaitForItsEndAsync(Task ending, string relay, CallerConnection connection)
    {
        try
        {
            await ending.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            // The background is stopping, and closes the connection.
        }
        finally
        {
            TheClientWent(relay, connection);
            _roster.Remove(relay);
            BackgroundServerLog.RelayDisconnected(_logger, relay, _roster.Count, _host.Sessions.HeldCount);
        }
    }

    /// <summary>
    /// Records that a relay's conversation is over, and that an update ended it when one did. That is
    /// said before the end itself, because a session that a call opens in this moment is judged as soon
    /// as the connection counts as ended.
    /// </summary>
    /// <param name="relay">The relay's id in the roster.</param>
    /// <param name="connection">Its conversation.</param>
    private void TheClientWent(string relay, CallerConnection connection)
    {
        if (_roster.WasToldToEnd(relay))
        {
            connection.EndsFor(SessionCloseCause.Updating);
        }

        _ = connection.End();
    }

    /// <summary>A refusal's kind as a clause for the log line.</summary>
    /// <param name="kind">One of <see cref="RelayProtocol"/>'s refusal kinds.</param>
    internal static string RefusalInWords(string kind) => kind switch
    {
        RelayProtocol.RefusedForTheBuild => "it is another build of BrowserAI",
        RelayProtocol.RefusedForTheDataRoot => "it was registered for another data root",
        RelayProtocol.RefusedForAnUpdate => "an update is installing",
        RelayProtocol.RefusedWhileStopping => "the background is stopping",
        _ => $"for a reason this build does not name ({kind})",
    };

    /// <summary>Whether a relay's greeting is refused, and the sentence that says why.</summary>
    /// <param name="build">The relay's build.</param>
    /// <param name="dataRoot">The data root the relay was registered for.</param>
    /// <returns>The refusal, or <see langword="null"/> when the relay is served.</returns>
    private (string Kind, string Sentence)? Judge(string? build, string? dataRoot)
    {
        switch (_verbs.State)
        {
            case BackgroundState.Installing:
            case BackgroundState.Updating:
                return RefusedForTheInstall;

            case BackgroundState.Stopping:
                return (RelayProtocol.RefusedWhileStopping, "BrowserAI's background is stopping, so it takes no new client.");
        }

        if (!string.Equals(build, _identity.Build, StringComparison.Ordinal))
        {
            return (RelayProtocol.RefusedForTheBuild, $"This background is BrowserAI {_identity.Build} and the client's BrowserAI is {build ?? "of no stated version"}, and the two speak to each other only within one version.");
        }

        if (dataRoot is null || !RootKey.Same(dataRoot, _identity.DataRoot))
        {
            return (RelayProtocol.RefusedForTheDataRoot, $"This background serves the data root '{_identity.DataRoot}', and the client's BrowserAI was registered for {(dataRoot is null ? "no data root" : $"'{dataRoot}'")}, so it is not served here.");
        }

        return null;
    }

    /// <summary>
    /// Reads a connection's first message within <see cref="FirstFrameBound"/>, and refuses the
    /// connection when the bound runs out first.
    /// </summary>
    /// <param name="stream">The connection.</param>
    /// <param name="client">The pid Windows reads off the pipe, when it could.</param>
    /// <returns>
    /// The message, or <see langword="null"/> for a connection that closed or sent no JSON-RPC message;
    /// and whether the connection was refused for sending none in time.
    /// </returns>
    /// <exception cref="OperationCanceledException">The background is stopping.</exception>
    private async Task<(JsonRpcMessage? First, bool Refused)> ReadOrRefuseAsync(Stream stream, int? client)
    {
        // The bound ends with the read: nothing a connection does after its first message is timed here.
        using var bound = new CancellationTokenSource(FirstFrameBound, Clock);
        using var firstFrame = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, bound.Token);

        try
        {
            return (await ReadFirstFrameAsync(stream, firstFrame.Token).ConfigureAwait(false), false);
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested && !_stopping.IsCancellationRequested)
        {
            var seconds = FirstFrameBound.TotalSeconds;

            BackgroundServerLog.NoFirstMessage(_logger, client ?? 0, seconds);

            // No request arrived, so the answer carries a null id, as JSON-RPC answers a request whose id it
            // could not read.
            await WriteAsync(stream, Refusal(
                default,
                (int)McpErrorCode.InvalidRequest,
                string.Create(CultureInfo.InvariantCulture, $"This connection sent no complete first message in the {seconds:0} s after it opened, so the background closes it."),
                RefusedForNoFirstMessage)).ConfigureAwait(false);

            return (null, true);
        }
    }

    private static async Task<JsonRpcMessage?> ReadFirstFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        // One byte at a time: whatever follows the first newline belongs to the transport that takes the
        // stream over, and a buffered read would swallow it.
        var buffer = new byte[FirstFrameLimit];
        var length = 0;
        var one = new byte[1];

        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);

            if (read is 0)
            {
                return null;
            }

            if (one[0] is (byte)'\n')
            {
                break;
            }

            buffer[length++] = one[0];
        }

        try
        {
            return JsonSerializer.Deserialize(buffer.AsSpan(0, length), McpJsonUtilities.DefaultOptions.GetTypeInfo<JsonRpcMessage>());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task WriteAsync(Stream stream, JsonRpcMessage message)
    {
        var bytes = RelayWire.Encode(message);
        await stream.WriteAsync(bytes).ConfigureAwait(false);
        await stream.WriteAsync("\n"u8.ToArray()).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    private static JsonRpcError Refusal(RequestId id, int code, string sentence, string kind) => new()
    {
        Id = id,
        Error = new JsonRpcErrorDetail { Code = code, Message = sentence, Data = JsonSerializer.SerializeToElement(new JsonObject { ["refusal"] = kind }, McpJsonUtilities.DefaultOptions.GetTypeInfo<JsonObject>()) },
    };
}

/// <summary>Who a background is, as a relay's greeting is judged against it.</summary>
/// <param name="PipeName">Its pipe.</param>
/// <param name="Build">Its version.</param>
/// <param name="DataRoot">Its data root.</param>
internal sealed record BackgroundIdentity(string PipeName, string Build, string DataRoot);

/// <summary>The records of <see cref="BackgroundServer"/>.</summary>
internal static partial class BackgroundServerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The background serves {Name}.")]
    public static partial void Listening(ILogger logger, string name);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Relay {Relay} connected, for {Client} (client pid {ClientPid}).")]
    public static partial void RelayConnected(ILogger logger, string relay, string client, int clientPid);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Relay {Relay} disconnected; {Relays} relay(s) and {Sessions} session(s) are left.")]
    public static partial void RelayDisconnected(ILogger logger, string relay, int relays, int sessions);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "A relay (pid {Relay}) was refused: {Kind}.")]
    public static partial void RelayRefused(ILogger logger, int relay, string kind);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "A connection from pid {Client} failed and was dropped. The background goes on serving the others.")]
    public static partial void ConnectionFailed(ILogger logger, int client, Exception failure);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "The background could not take a connection on {Name}. It tries again every {Seconds} s until it can, and its sessions run on.")]
    public static partial void ListenerFailed(ILogger logger, string name, double seconds, Exception failure);

    [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "A connection from pid {Client} sent no request first, and was closed.")]
    public static partial void NotARequest(ILogger logger, int client);

    [LoggerMessage(EventId = 8, Level = LogLevel.Information, Message = "Process {Client} asked the background to stop.")]
    public static partial void StopAsked(ILogger logger, int client);

    [LoggerMessage(EventId = 9, Level = LogLevel.Information, Message = "The background's pipe is closed; it waits for {Connections} open connection(s) to end before it stops.")]
    public static partial void WaitingForConnections(ILogger logger, int connections);

    [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "A connection from pid {Client} sent no complete first message in {Seconds} s, and was refused and closed.")]
    public static partial void NoFirstMessage(ILogger logger, int client, double seconds);

    // Never with the token: the log would hold what opens a folder.
    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "A folder link's start (pid {Client}) asked to {Link}, and was answered.")]
    public static partial void LinkAnswered(ILogger logger, int client, string link);

    [LoggerMessage(EventId = 12, Level = LogLevel.Information, Message = "A folder link's start (pid {Client}) asked to {Link}, and was refused: {Sentence}")]
    public static partial void LinkRefused(ILogger logger, int client, string link, string sentence);

    [LoggerMessage(EventId = 13, Level = LogLevel.Information, Message = "Process {Client} closed its connection before the answer to its stop was written. The background stops all the same.")]
    public static partial void StopNotAnswered(ILogger logger, int client, Exception failure);
}
