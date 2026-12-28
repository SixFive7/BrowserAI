// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.App.Page;
using BrowserAI.Coordination;
using BrowserAI.Hosting;
using BrowserAI.Interop;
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
    /// An update installs and is not handed over yet: a new relay is refused with the update
    /// sentence, and everything else is served as before.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The update tells the relays it knows to end and closes the
    /// sessions, which takes a minute at most each, and only then hands over. A relay that
    /// connected meanwhile was admitted, was told nothing of the update, and lost the session
    /// it opened, or its call, when the background went. A hand-over that fails sets
    /// <see cref="Serving"/> again.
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

    /// <summary>The uninstall hook's stop, or the suite's: close every session cleanly and end.</summary>
    void Stop();

    /// <summary>A folder link's start: whether the link carries the page's token, and what it opens.</summary>
    /// <remarks><b>Added 2026-10-12 for the maintainer's 55 a</b>, of 2026-10-11.</remarks>
    /// <param name="ask">What the link asks for.</param>
    /// <returns>The folder, or the refusal.</returns>
    Task<LinkAnswer> LinkAsync(LinkAsk ask);
}

/// <summary>
/// The background's pipe: every relay, every person's start and the uninstall hook
/// reach the background here.
/// </summary>
/// <remarks>
/// <para>
/// <b>The first message on a connection says what the connection is</b>
/// (<see cref="BackgroundPipe"/>): a relay's greeting makes it a relay's, carrying its
/// client's MCP traffic for as long as it stays open; a person's <c>show</c> and the
/// uninstall hook's <c>stop</c> are answered and closed. Anything else is refused and
/// closed.
/// </para>
/// <para>
/// <b>The name is taken in the constructor, with
/// <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c></b>, so a second background for the same user,
/// install root and data root fails there, before it has served anybody, and exits.
/// That is the one-background rule, beside the task's own <c>IgnoreNew</c> (S a).
/// </para>
/// <para>
/// <b>It never ends on its own</b> (S a, decided 2026-10-08, reversing option c's
/// minute-long linger): a relay, a session, a tab or nothing at all, the background
/// stays until sign-out, an update, a stop or a crash.
/// </para>
/// </remarks>
internal sealed partial class BackgroundServer : IAsyncDisposable
{
    /// <summary>The longest first message accepted: a greeting is a few hundred bytes.</summary>
    public const int FirstFrameLimit = 64 * 1024;

    /// <summary>
    /// The kind of the refusal a connection meets when its first message has not come
    /// within <see cref="FirstFrameBound"/>, in <c>data.refusal</c>.
    /// </summary>
    public const string RefusedForNoFirstMessage = Relay.RelayProtocol.RefusedForNoFirstMessage;

    /// <summary>
    /// How long a connection may take to send its first message: as long as a relay leaves a
    /// silent background before it calls it hung.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>34 d, the maintainer's decision, in his words verbatim <i>"24 d"</i>, which he
    /// meant as 34 d</b>: a connection whose first message has not come by then is
    /// answered with a refusal of the kind <see cref="RefusedForNoFirstMessage"/>, a
    /// sentence and a null id, since it asked nothing, and is closed after it; and the
    /// bound is <see cref="RelayConstants.HoldBound"/>, not a number of its own. A stop
    /// that ends the wait first closes the connection with no frame, as before.
    /// </para>
    /// <para>
    /// <i>Corrected 2026-10-11 (previously <c>ProcessBounds.BackgroundFirstFrameBound</c>,
    /// 10 s, "a hang detector, since every caller of ours writes it first, at once", and a
    /// connection that missed it closed with no frame and no line)</i>: in the Git Bash half
    /// of the gate at <c>07ea5d60</c> and in that half run again, a suite's connection met
    /// that close about 10 s after the refusal before it, which reads as the bound spent by
    /// a test host too busy to read its greeting, and nothing said which side had waited
    /// (<c>internals/HAZARDS.md</c>).
    /// </para>
    /// <para>
    /// ⚠️ <i>Corrected 2026-12-28 (previously <see cref="RelayConstants.HoldBound"/>)</i>:
    /// still 150 s, and <see cref="RelayConstants.HangBound"/> since that day, when a held
    /// call got 45 s because every call has to be answered inside the shortest client's
    /// limit. A connection that says nothing is no call, and its reason above is a busy
    /// machine. The build's choice, for his review.
    /// </para>
    /// </remarks>
    public static TimeSpan FirstFrameBound { get; } = RelayConstants.HangBound;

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

        // ⚠️ IN THE CONSTRUCTOR, so a second background fails here and says why.
        _first = NamedPipes.CreateStreamServer(identity.PipeName);
    }

    /// <summary>The pipe it serves.</summary>
    public string Name => _identity.PipeName;

    /// <summary>
    /// Awaited by the listener once a connection is accepted and before it is served: the
    /// suite's seam, which holds the listener there.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-10</b> for the arm that connects while a stop is under way
    /// (<c>BackgroundServerTests</c>): nothing else can hold the listener between taking
    /// a connection and handing it over. The product sets nothing here. <i>Awaited since
    /// 2026-10-11 (previously called on the listener's own thread, which the arm held by
    /// waiting on it).</i>
    /// </remarks>
    internal Func<Task>? Accepted { get; init; }

    /// <summary>
    /// Awaited by an accepted connection's conversation once it has begun and before it
    /// reads its first message: the suite's seam, which holds the connection open there.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-13</b> for the arm that connects while a stop is under way
    /// (<c>BackgroundServerTests</c>): a connection accepted as the stop begins reads its
    /// first message under the stop's cancelled token and ends at once, so whether the stop
    /// found it still open when it took its list was the scheduler's. Held here, it is open
    /// then. The product sets nothing here, and while nothing is set the conversation goes
    /// straight to its first message.
    /// </remarks>
    internal Func<Task>? Serving { get; init; }

    /// <summary>
    /// The clock <see cref="FirstFrameBound"/> runs on: the suite's seam, which moves it by
    /// hand.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-11</b> for the arms that hold the bound on a connection's first
    /// message (<c>BackgroundServerTests</c>): on the machine's clock an arm reaches the
    /// bound only by waiting it out, which measures the machine. The product sets nothing
    /// here, so the bound runs on <see cref="TimeProvider.System"/>.
    /// </remarks>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Makes the pipe's next instance: the suite's seam, which makes one fail.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b> for the arm that holds the listener to going on after Windows
    /// refused an instance (<c>BackgroundServerTests</c>), which nothing on a healthy machine
    /// makes it do. The product sets nothing here.
    /// </remarks>
    internal Func<string, SafeFileHandle> NextInstance { get; init; } = NamedPipes.CreateStreamInstance;

    /// <summary>How many connections are still open, which is what a stop waits for.</summary>
    /// <remarks>
    /// <b>Added 2026-10-10 for round 2 of the texts review, #190</b>, so the suite can
    /// tell a connection that has ended from one that is still served before it stops
    /// the background. The list itself drops an ended connection only when the next one
    /// is accepted.
    /// </remarks>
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
    /// <remarks>
    /// <b>The listener is a loop of awaits since 2026-10-11</b>, the maintainer's decision
    /// 54, in his words verbatim: <i>"Never block a worker anywhere."</i> It awaits each
    /// connection through an overlapped connect (<see cref="NamedPipes.WaitForClientAsync"/>),
    /// and a stop cancels the wait. <i>Previously a thread of its own, which waited for each
    /// connection or the stop's event.</i>
    /// </remarks>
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
    /// <remarks>
    /// ⚠️ <b>The listener is awaited BEFORE the list of connections is taken</b>, so a
    /// connection it accepted while the stop was under way is in the list and is waited
    /// for, and none runs on past the stop's own events. <i>Corrected 2026-10-10
    /// (previously the list was taken first and the listener joined after it), found by
    /// a reading of the code on 2026-10-09 and held by
    /// <c>BackgroundServerTests.AConnectionAcceptedWhileTheBackgroundStopsIsWaitedFor</c>.
    /// Awaited and not joined since 2026-10-11, with the listener.</i>
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        Stop();

        // Nothing adds a connection once the listener has left its loop.
        await _listening.ConfigureAwait(false);

        Task[] serving;

        // Only the connections still open: the list drops an ended one only when the
        // next is accepted. And with none, no line. Corrected 2026-10-10, round 2 of the
        // texts review, #190 (previously the whole list, counted on every stop, so a stop
        // with no connection read "it waits for the 0 connection(s) on its list").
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
    /// ⚠️ <b>Only the stop ends it.</b> <i>Corrected 2026-12-28 (previously any failure ended
    /// the listener with a line in the log, and the process ran on with its sessions and took
    /// no client again until a person repaired it).</i> A failure is a line and another try
    /// <see cref="ProcessBounds.BackgroundAcceptRetry"/> later, the first of a run of them
    /// only, so a failure that lasts does not fill the log. A client that had connected
    /// keeps its instance meanwhile and is served once the next one is made; an instance that
    /// could not be connected is replaced, and let go only after its successor exists, so the
    /// name never stands without one of ours.
    /// </remarks>
    /// <returns>A task that completes once the stop has ended it.</returns>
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
                    // Once per instance: after a failure the client it has is still there, or
                    // it has none and is replaced below.
                    if (!waited)
                    {
                        waited = true;
                        connected = await NamedPipes.WaitForClientAsync(listening, _stopping.Token).ConfigureAwait(false);

                        if (!connected)
                        {
                            break;
                        }
                    }

                    // The next instance BEFORE the connected one is handed over, so the
                    // name never stands without an instance of ours.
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

        // Every path closes it here. A relay's transport closes it as well, when the
        // relay goes, and a second close of a stream does nothing.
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
                        // The texts polish, 2026-10-10, page #156 (previously "The
                        // background's pipe starts with ..."): a connection starts with one.
                        await WriteAsync(stream, Refusal(request.Id, (int)McpErrorCode.MethodNotFound, $"A connection to the background's pipe starts with '{RelayProtocol.Hello}', '{BackgroundPipe.Show}', '{BackgroundPipe.Stop}' or '{BackgroundPipe.Link}', and this one sent '{request.Method}'.", "method")).ConfigureAwait(false);
                        return;
                }
            }
            catch (OperationCanceledException)
            {
                // The background is stopping. A connection whose first message the bound
                // ran out on was refused in ReadOrRefuseAsync, unless the stop came first.
            }
#pragma warning disable CA1031 // A connection's own boundary: one that fails costs that connection, never the background.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                BackgroundServerLog.ConnectionFailed(_logger, client ?? 0, failure);
            }
        }
    }

    /// <summary>A stop: answered where the asker is still there, and done whether it is or not.</summary>
    /// <remarks>
    /// <b>Corrected 2026-12-26 (previously the background stopped only once its whole answer was
    /// written).</b> The answer goes first, because the asker reads the pid from it, and the pipe
    /// may be closed under it: an install or an uninstall hook that is ended in that moment has
    /// asked all the same. Such a background ran on, with its browsers, seen that day on a
    /// scratch install.
    /// </remarks>
    /// <param name="stream">The connection.</param>
    /// <param name="request">The question.</param>
    /// <param name="client">The pid Windows reads off the pipe, when it could.</param>
    /// <returns>The answer.</returns>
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
        var page = request.Params?["page"] is JsonValue value && value.TryGetValue<string>(out var named) ? named : null;
        var (address, refusal) = await _verbs.ShowAsync(page).ConfigureAwait(false);

        // The fallback is for a verbs that gives neither, which the product's never does:
        // BackgroundVerbs.ShowAsync says why with every address it does not give. Kept because
        // IBackgroundVerbs is a seam a double fills, and an error needs a message (the
        // texts review's #134, 2026-10-10).
        await WriteAsync(
            stream,
            address is { } handed
                ? new JsonRpcResponse { Id = request.Id, Result = new JsonObject { ["address"] = handed, ["pid"] = Environment.ProcessId } }
                : Refusal(request.Id, (int)McpErrorCode.InternalError, refusal ?? "The background could not hand out a tab.", "show")).ConfigureAwait(false);
    }

    /// <summary>
    /// A folder link's start: the verbs say whether the link is the page's and what it opens.
    /// </summary>
    /// <remarks>
    /// <b>55 a, the maintainer's words of 2026-10-11 verbatim: <i>"55 a"</i>.</b> The link start
    /// opens the folder itself: a process the browser had Windows start may bring a window to
    /// the front, and the background the Task Scheduler started may not.
    /// </remarks>
    /// <param name="stream">The connection.</param>
    /// <param name="request">The link start's question.</param>
    /// <param name="client">The pid Windows reads off the pipe, when it could.</param>
    /// <returns>The answer.</returns>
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
        (Text(parameters, "verb"), Text(parameters, "token")) switch
        {
            (_, null or "") => null,
            ("open-folder", { } token) when Text(parameters, "folder") is { Length: > 0 } folder => new LinkAsk(LinkVerb.OpenFolder, token, Folder: folder),
            ("open-session", { } token) when Text(parameters, "session") is { Length: > 0 } session => new LinkAsk(LinkVerb.OpenSession, token, Session: session),
            _ => null,
        };

    private async Task ServeRelayAsync(FileStream stream, JsonRpcRequest hello, int? relayPid)
    {
        var parameters = hello.Params;
        var build = Text(parameters, "build");
        var dataRoot = Text(parameters, "dataRoot");

        if (Judge(build, dataRoot) is { } refused)
        {
            var inWords = RefusalInWords(refused.Kind);

            BackgroundServerLog.RelayRefused(_logger, relayPid ?? 0, inWords);
            await WriteAsync(stream, Refusal(hello.Id, (int)McpErrorCode.InvalidRequest, refused.Sentence, refused.Kind)).ConfigureAwait(false);
            return;
        }

        // The client's folder, for the words a model reads about this conversation.
        var connection = new CallerConnection(relayPid) { Folder = Text(parameters, "folder") };
        var greeting = new RelayGreeting(
            Id: string.Create(CultureInfo.InvariantCulture, $"{relayPid ?? 0}-{connection.Number}"),
            RelayPid: relayPid ?? 0,
            ClientPid: Number(parameters, "clientPid"),
            ClientName: Text(parameters?["client"], "name"),
            ClientVersion: Text(parameters?["client"], "version"),
            Folder: Text(parameters, "folder"),
            Reconnect: Enum.TryParse<RelayReconnect>(Text(parameters, "reconnect"), out var reconnect) ? reconnect : RelayReconnect.Unknown,
            Conversation: ConversationFacts.From(parameters?[ConversationFacts.Member]),
            Window: Text(parameters, ConversationFacts.WindowMember));
        var idleAt = Instant(parameters, "idleAt") ?? DateTimeOffset.UtcNow;

        await WriteAsync(stream, new JsonRpcResponse
        {
            Id = hello.Id,
            Result = new JsonObject { ["build"] = _identity.Build, ["pid"] = Environment.ProcessId },
        }).ConfigureAwait(false);

        BackgroundServerLog.RelayConnected(_logger, greeting.Id, greeting.ClientName ?? "unnamed client", greeting.ClientPid ?? 0);

#pragma warning disable CA2000 // The link owns the transport from here and closes it; the transport owns the stream.
        var transport = new PipeServerTransport(stream, $"BrowserAI relay {greeting.Id}", _loggerFactory);
#pragma warning restore CA2000

        // ⚠️ A CLIENT THAT LEFT WITH NOTHING UNANSWERED HAS LEFT WHEN ITS CONNECTION CLOSES,
        // 2026-12-26 (previously only the detach below said so). The MCP server's end waits
        // for every handler, and one whose answer has gone out still writes the call's
        // outcome to the session's store, which a busy disk holds up. A conversation that
        // began in that moment was told that the one that had gone was driving the session
        // right now, seen in a full run of the suite that day.
        //
        // ⚠️ AND SO HAS ONE THAT LEFT WITH A CALL RUNNING, 2026-12-28, finding 1 of the reading
        // of 2.1.0 that day (previously only a client with every call answered). A page's
        // script has no limit of its own, so a client that went while one ran kept its session,
        // its browser and its connection for as long as the script lasted. The call goes on
        // without the client, and what it still holds is `CallInHand`'s to judge.
        var link = new RelayLink(transport, $"BrowserAI relay link {greeting.Id}", (_, notice) => _roster.Heard(greeting.Id, notice), connection, () => TheClientWent(greeting.Id, connection), _loggerFactory);

        await using var linkScope = link.ConfigureAwait(false);

        // 65 a, 2026-10-11: the relay's own process, held while it is connected, which the
        // page's CPU and memory reading reads; the roster closes it when the relay goes. The
        // pid is the one Windows read off this connection, which still stands.
        _roster.Add(greeting, link, idleAt, relayPid is { } pid ? BrowserProcesses.HoldConnected(pid) : null);

        var proxy = _host.Accept(connection);

        // The relay answers its client's tool list from the binary, and Q261 b's
        // stale-list refusal is the relay's.
        proxy.ListsThroughTheRelay();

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

            // ⚠️ THE DETACH: what this connection drove is judged, kept or let go,
            // and nothing else in the background is touched.
            await proxy.DisposeAsync().ConfigureAwait(false);

            BackgroundServerLog.RelayDisconnected(_logger, greeting.Id, _roster.Count, _host.Sessions.HeldCount);
        }
    }

    /// <summary>Records that a relay's conversation is over, and why when the background ended it.</summary>
    /// <remarks>
    /// ⚠️ <b>An update that told the relay to end is why its connection ended</b>, and what it
    /// drove records that and not a client that went away: the texts review's #24, 2026-10-10.
    /// Said before the end itself, because a session that one of the client's calls opens in
    /// this moment is judged as soon as the connection counts as ended.
    /// </remarks>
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

    /// <summary>A refusal's kind as the log line says it.</summary>
    /// <remarks>
    /// Added 2026-10-10 for round 2 of the texts review, #184: the line printed the
    /// wire's identifier, such as <c>dataRoot</c>, inside its sentence.
    /// </remarks>
    /// <param name="kind">One of <see cref="RelayProtocol"/>'s refusal kinds.</param>
    /// <returns>A clause.</returns>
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
            // No model reads this sentence: a relay reads the kind and answers its own
            // update text (RelayErrors.UpdateInstalling), and both logs name the kind
            // alone. It stays as the error's message, which a JSON-RPC error must carry,
            // for whoever reads the wire (the texts review's #124, 2026-10-10).
            case BackgroundState.Installing:
            case BackgroundState.Updating:
                return (RelayProtocol.RefusedForAnUpdate, "BrowserAI is installing an update, so this background takes no new client.");

            case BackgroundState.Stopping:
                return (RelayProtocol.RefusedWhileStopping, "BrowserAI's background is stopping, so it takes no new client.");
        }

        if (!string.Equals(build, _identity.Build, StringComparison.Ordinal))
        {
            // The texts polish, 2026-10-10, page #154 (previously it went on "Starting
            // BrowserAI from the Start Menu starts the installed version's background."):
            // this background is running, and a person's start only asks it for a page.
            return (RelayProtocol.RefusedForTheBuild, $"This background is BrowserAI {_identity.Build} and the client's BrowserAI is {build ?? "of no stated version"}, and the two speak to each other only within one version.");
        }

        if (dataRoot is null || !RootKey.Same(dataRoot, _identity.DataRoot))
        {
            // The texts polish, 2026-10-10, page #155 (previously "This background keeps
            // its sessions under '...'", and "'no data root'" in quotes): the data root
            // holds the browsers, the session index and the log, not the sessions.
            return (RelayProtocol.RefusedForTheDataRoot, $"This background serves the data root '{_identity.DataRoot}', and the client's BrowserAI was registered for {(dataRoot is null ? "no data root" : $"'{dataRoot}'")}, so it is not served here.");
        }

        return null;
    }

    /// <summary>
    /// Reads a connection's first message within <see cref="FirstFrameBound"/>, and refuses
    /// the connection when the bound runs out first.
    /// </summary>
    /// <remarks>
    /// <b>34 d</b>: never closed without a word. The line goes to the log before the frame
    /// goes out, so a reader of either finds the other.
    /// </remarks>
    /// <param name="stream">The connection.</param>
    /// <param name="client">The pid Windows reads off the pipe, when it could.</param>
    /// <returns>
    /// The message, or <see langword="null"/> for a connection that closed or sent no
    /// JSON-RPC message; and whether the connection was refused for sending none in time.
    /// </returns>
    /// <exception cref="OperationCanceledException">The background is stopping.</exception>
    private async Task<(JsonRpcMessage? First, bool Refused)> ReadOrRefuseAsync(Stream stream, int? client)
    {
        // The bound runs on the server's clock, and a stop ends the wait as well. Both end
        // with the read: nothing a connection does after its first message is timed here.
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

            // No request arrived, so the answer carries a null id, as JSON-RPC answers a
            // request whose id it could not read.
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
        // One byte at a time: whatever follows the first newline belongs to the
        // transport that takes the stream over, and a buffered read would swallow it.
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

    private static string? Text(JsonNode? parameters, string name) =>
        parameters?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? Number(JsonNode? parameters, string name) =>
        parameters?[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static DateTimeOffset? Instant(JsonNode? parameters, string name) =>
        Text(parameters, name) is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? at
            : null;
}

/// <summary>Who a background is, as a relay's greeting is judged against it.</summary>
/// <param name="PipeName">Its pipe.</param>
/// <param name="Build">Its version.</param>
/// <param name="DataRoot">Its data root.</param>
internal sealed record BackgroundIdentity(string PipeName, string Build, string DataRoot);

/// <summary>Source-generated log messages for <see cref="BackgroundServer"/>.</summary>
internal static partial class BackgroundServerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The background serves {Name}.")]
    public static partial void Listening(ILogger logger, string name);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Relay {Relay} connected, for {Client} (client pid {ClientPid}).")]
    public static partial void RelayConnected(ILogger logger, string relay, string client, int clientPid);

    // The texts polish, 2026-10-10, pages #193 to #200: the word that pairs with
    // "connected", a noun after "every other", an object for "accepting", a capital to
    // open the line, and no list.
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

    // 34 d, 2026-10-11: a connection that missed the bound was closed with no line.
    [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "A connection from pid {Client} sent no complete first message in {Seconds} s, and was refused and closed.")]
    public static partial void NoFirstMessage(ILogger logger, int client, double seconds);

    // 55 a, 2026-10-11: never with the token.
    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "A folder link's start (pid {Client}) asked to {Link}, and was answered.")]
    public static partial void LinkAnswered(ILogger logger, int client, string link);

    [LoggerMessage(EventId = 12, Level = LogLevel.Information, Message = "A folder link's start (pid {Client}) asked to {Link}, and was refused: {Sentence}")]
    public static partial void LinkRefused(ILogger logger, int client, string link, string sentence);

    [LoggerMessage(EventId = 13, Level = LogLevel.Information, Message = "Process {Client} closed its connection before the answer to its stop was written. The background stops all the same.")]
    public static partial void StopNotAnswered(ILogger logger, int client, Exception failure);
}
