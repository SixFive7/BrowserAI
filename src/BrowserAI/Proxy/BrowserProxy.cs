// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Proxy;

/// <summary>
/// The MCP server a caller talks to: BrowserAI's own tools, every <c>@playwright/mcp</c> tool behind them, and the
/// routing that decides which child a call goes to.
/// </summary>
/// <remarks>
/// <para>
/// Nothing that is forwarded goes through a contract type of the SDK. Those lose data without an error:
/// <c>ContentBlock</c> drops unknown members and throws on an unknown content type, <c>Tool</c> drops what it does not
/// know, and <c>ListToolsAsync</c> leaves tools out. Requests go out as raw <see cref="JsonRpcRequest"/>s, and an
/// answer comes back as the exact bytes the child wrote.
/// </para>
/// <para>
/// <c>tools/list</c> is the exception: BrowserAI puts its own tools in front and adds <c>session</c> to every upstream
/// schema. It rewrites the <see cref="JsonNode"/>, so unknown members survive, and never changes a tool's name.
/// </para>
/// <para>
/// The options carry no <c>ListToolsHandler</c> and no <c>CallToolHandler</c> on purpose. If the filter below ever let a
/// call through, the caller gets <c>-32601</c>, which is noticed, and not an answer with something missing.
/// </para>
/// </remarks>
internal sealed class BrowserProxy : IAsyncDisposable
{
    /// <summary>The protocol revision BrowserAI speaks to a child.</summary>
    public const string ChildProtocolVersion = ChildConnection.ChildProtocolVersion;

    /// <summary>The newest protocol revision for a caller that opens with <c>initialize</c>, and the one the background speaks.</summary>
    /// <remarks>
    /// It has to be set: without it the SDK offers every revision it knows, also one that BrowserAI does not write its
    /// answers for, and a client then rejects the tool list (internals/facts/mcp.md). The SDK offers one revision or all of
    /// them, so the relay keeps a server for each one that a client asks for (<see cref="Relay.SdkHandshake"/>).
    /// </remarks>
    public const string CallerProtocolVersion = "2025-11-25";

    /// <summary>Every protocol revision a caller may open at with <c>initialize</c>, the newest first.</summary>
    /// <remarks>
    /// The answers are the same at each of them: what a later one added is a member that an earlier one ignores, and
    /// BrowserAI needs none of it. A client whose library knows only an older one ends the connection when it is answered
    /// with a newer one. The one thing missing is the batch of requests that <c>2025-03-26</c>, and no other, asks a server
    /// to take: the relay does not read one.
    /// </remarks>
    public static IReadOnlyList<string> HandshakeProtocolVersions { get; } = [CallerProtocolVersion, "2025-06-18", "2025-03-26", "2024-11-05"];

    /// <summary>The revision a caller's <c>initialize</c> is answered at: the one it asked for, or the newest when BrowserAI does not have that one.</summary>
    /// <param name="initialize">The parameters of the <c>initialize</c>.</param>
    public static string RevisionFor(JsonNode? initialize) =>
        WireJson.Text(WireJson.Member(initialize, "protocolVersion")) is { } asked && HandshakeProtocolVersions.Contains(asked, StringComparer.Ordinal)
            ? asked
            : CallerProtocolVersion;

    /// <summary>The protocol revision for a caller that opens without <c>initialize</c> and names a revision in each request.</summary>
    /// <remarks>
    /// The relay adds what this revision asks of a result (<see cref="Relay.RelayEngine"/>); the background and every child
    /// stay at <see cref="CallerProtocolVersion"/>. Never offer a revision before the answers are written for it, or Claude
    /// Code finds no tools.
    /// </remarks>
    public const string ModernCallerProtocolVersion = "2026-07-28";

    /// <summary>What the SDK puts in front of every message it takes out of a child's JSON-RPC error.</summary>
    /// <remarks>Only met when the raw error frame was not captured.</remarks>
    private const string RemoteErrorPrefix = "Request failed (remote): ";

    /// <summary>What a session's record and the logs call a tool whose name cannot be read.</summary>
    private const string Unreadable = "<unreadable>";

    private readonly SessionHost _host;
    private readonly bool _ownsHost;
    private readonly SessionManager _sessions;
    private readonly ToolVerdicts _verdicts;
    private readonly UpstreamToolList _upstream;
    private readonly ILogger _logger;

    private int _disposed;

    /// <summary>What every tool takes, read off the list this server answers with, or <see langword="null"/> before the first reading.</summary>
    private ToolSignatures? _signatures;

    /// <summary>Whether this connection has asked for a tool list since its handshake.</summary>
    /// <remarks>Set when the request arrives and not when it is answered: the question is whether the client asked.</remarks>
    private int _toolsListed;

    /// <summary>Whether a relay answers this client's <c>tools/list</c>, and so makes the stale-list refusal itself.</summary>
    private int _listedByTheRelay;

    /// <summary>Whether the one stale-list refusal has been made. The next call is forwarded: refusing them all would stop a working session.</summary>
    private int _staleListRefused;

    private BrowserProxy(SessionHost host, CallerConnection connection, bool ownsHost, ILogger logger)
    {
        _host = host;
        Connection = connection;
        _ownsHost = ownsHost;
        _sessions = host.Sessions;
        _verdicts = host.Verdicts;
        _upstream = host.UpstreamTools;
        _logger = logger;
    }

    /// <summary>The connection this proxy answers.</summary>
    public CallerConnection Connection { get; }

    /// <summary>A proxy for one connection over a host's sessions.</summary>
    /// <param name="host">The host.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="ownsHost">
    /// Whether disposing the proxy disposes the host, which ends every session. Otherwise it only lets go of what its
    /// connection drove.
    /// </param>
    /// <returns>The proxy.</returns>
    internal static BrowserProxy For(SessionHost host, CallerConnection connection, bool ownsHost)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(connection);

        return new BrowserProxy(host, connection, ownsHost, host.LoggerFactory.CreateLogger<BrowserProxy>());
    }

    /// <summary>Every open session's idle countdown, for the update and the dashboard.</summary>
    public IReadOnlyList<SessionCountdown> SessionCountdowns() => _sessions.Countdowns();

    /// <summary>A proxy with one connection and a host of its own, as the in-process tests use it.</summary>
    /// <param name="loggerFactory">Where the proxy and the sessions log.</param>
    /// <param name="environment">Where sessions keep their index, payload and configs, and the list and verdicts.</param>
    /// <returns>The proxy.</returns>
    public static BrowserProxy Create(ILoggerFactory loggerFactory, SessionEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(environment);

#pragma warning disable CA2000 // Ownership moves into the proxy, which disposes the host.
        return For(SessionHost.Create(loggerFactory, environment), new CallerConnection(), ownsHost: true);
#pragma warning restore CA2000
    }

    /// <summary>
    /// Marks this connection as a relay's. The relay answers its client's <c>tools/list</c> itself, so this proxy never sees
    /// one and must not refuse the first call for that.
    /// </summary>
    public void ListsThroughTheRelay() => Volatile.Write(ref _listedByTheRelay, 1);

    /// <summary>The options the MCP server is built from. A message filter answers the tool methods before any handler.</summary>
    public McpServerOptions ServerOptions()
    {
        var options = CallerFacingOptions();

        // The incoming message filter is the only hook that sees the raw JsonNode of a call.
        options.Filters.Message.IncomingFilters.Add(next => (context, cancellationToken) =>
            OnIncomingAsync(next, context, cancellationToken));

        return options;
    }

    /// <summary>What every server of BrowserAI says at <c>initialize</c>: name, version, instructions, revision and capability.</summary>
    /// <param name="revision">The revision to offer: one of those above.</param>
    /// <returns>Options with no incoming filter yet.</returns>
    internal static McpServerOptions CallerFacingOptions(string revision = CallerProtocolVersion)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "BrowserAI", Version = BuildVersion.Current },

            // The only text that reaches a model before its first call. Claude Code cuts it at a limit without
            // a word (see ClientTruncationBudget).
            ServerInstructions = Proxy.ServerInstructions.Text,

            // One server offers one revision. Null would offer every revision the SDK knows.
            ProtocolVersion = revision,

            Capabilities = new ServerCapabilities
            {
                // Without this `initialize` advertises no tools. At 2026-07-28 it also offers the list-changed
                // notification, because there Claude Code only subscribes to what is offered; before it the
                // notification needs no offer.
                Tools = new ToolsCapability { ListChanged = revision is ModernCallerProtocolVersion ? true : null },
            },
        };

        // The SDK advertises logging by itself.
        options.Filters.Message.OutgoingFilters.Add(next => (context, cancellationToken) =>
        {
            UnadvertiseLogging(context);
            return next(context, cancellationToken);
        });

        return options;
    }

    /// <summary>Removes <c>capabilities.logging</c> from the <c>initialize</c> result.</summary>
    /// <remarks>
    /// The SDK (2.2.0) adds it whatever the options say, and BrowserAI never sends a log message, so a client that asked for
    /// them would wait for ever. The property in the options cannot turn it off: the SDK overwrites it.
    /// </remarks>
    private static void UnadvertiseLogging(MessageContext context)
    {
        // Recognised by its shape: only the initialize result has both members, and the two filter
        // directions then need no shared state.
        if (context.JsonRpcMessage is JsonRpcResponse { Result: JsonObject result }
            && result.ContainsKey("protocolVersion")
            && result["capabilities"] is JsonObject capabilities)
        {
            _ = capabilities.Remove("logging");
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // The owner of the host ends every session. Any other proxy lets its connection's sessions live on.
        if (_ownsHost)
        {
            await _host.DisposeAsync().ConfigureAwait(false);
            return;
        }

        await _host.EndAsync(Connection).ConfigureAwait(false);
    }

    /// <summary>A typed error detail from the child's own error bytes. The caller normally gets the bytes themselves.</summary>
    private static JsonRpcErrorDetail DetailFrom(VerbatimPayload payload)
    {
        var error = JsonNode.Parse(payload.Json)?.AsObject();

        return new JsonRpcErrorDetail
        {
            Code = error?["code"]?.GetValue<int>() ?? (int)McpErrorCode.InternalError,
            Message = error?["message"]?.GetValue<string>() ?? "The browser child reported an error carrying no message.",
            Data = error?["data"],
        };
    }

    /// <summary>A tool result carrying one text block.</summary>
    internal static JsonObject TextResult(string text, bool isError) =>
        new()
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            ["isError"] = isError,
        };

    /// <summary>Takes off a call what it says of itself at revision <c>2026-07-28</c>, before it goes to a child.</summary>
    /// <remarks>
    /// Those keys name the caller's revision and client, and the child was opened by BrowserAI at another revision.
    /// Everything else in <c>_meta</c> goes on, a progress token included.
    /// </remarks>
    /// <param name="parameters">The call's parameters, already BrowserAI's own copy.</param>
    private static void WithoutTheCallersEnvelope(JsonObject? parameters)
    {
        if (parameters?["_meta"] is not JsonObject meta)
        {
            return;
        }

        var removed = false;

        foreach (var key in Relay.RequestEnvelope.Keys)
        {
            removed |= meta.Remove(key);
        }

        if (removed && meta.Count is 0)
        {
            _ = parameters.Remove("_meta");
        }
    }

    private async Task OnIncomingAsync(McpMessageHandler next, MessageContext context, CancellationToken cancellationToken)
    {
        // For every message: a child may report progress on the very first call.
        Connection.AnsweredThrough(context.Server);

        if (context.JsonRpcMessage is JsonRpcRequest request)
        {
            switch (request.Method)
            {
                case RequestMethods.Initialize:
                    // Not a return: the SDK answers the handshake.
                    Volatile.Write(ref _toolsListed, 0);
                    Volatile.Write(ref _staleListRefused, 0);
                    break;

                case RequestMethods.ToolsList:
                    Volatile.Write(ref _toolsListed, 1);
                    await AnswerToolsListAsync(context.Server, request, cancellationToken).ConfigureAwait(false);
                    return;

                case RequestMethods.ToolsCall:
                    if (await RefuseAToolListThatPredatesThisServerAsync(context.Server, request, cancellationToken).ConfigureAwait(false))
                    {
                        return;
                    }

                    // Every call is answered in time: with its own answer, or with `still_running` before the client
                    // gives up. Nothing a call waits for below needs a limit of its own.
                    await _host.SlowCalls.ServeAsync(
                        Connection,
                        context.Server,
                        request,
                        (call, work) => AnswerToolsCallAsync(call, request, work),
                        cancellationToken).ConfigureAwait(false);
                    return;

                default:
                    break;
            }
        }

        await next(context, cancellationToken).ConfigureAwait(false);

        // After the SDK has handled the handshake, so that this is what it accepted.
        if (context.JsonRpcMessage is JsonRpcRequest { Method: RequestMethods.Initialize }
            && context.Server.ClientInfo is { } introduced)
        {
            Connection.Introduced(introduced.Name);
        }
    }

    /// <summary>Refuses the first call of a connection that has not asked for a tool list, and tells the client that the list changed.</summary>
    /// <remarks>
    /// <para>
    /// Claude Code (2.1.353) starts a server that has exited again at the next tool call, and calls a tool before it asks for
    /// the list. After an update the model would go on with the tools of the old version and read every error as its own
    /// mistake.
    /// </para>
    /// <para>
    /// The notification goes first, so that a client that acts on it has it before the refusal. The refusal is what reaches the
    /// model; Codex ignores the notification. The tool's name is read without checking its type, because the call's own
    /// refusal for a wrong type comes later.
    /// </para>
    /// </remarks>
    /// <param name="caller">The connection to answer.</param>
    /// <param name="request">The <c>tools/call</c> that arrived.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns><see langword="true"/> when the call was refused and must not be forwarded.</returns>
    private async Task<bool> RefuseAToolListThatPredatesThisServerAsync(
        McpServer caller,
        JsonRpcRequest request,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _toolsListed) is not 0 || Volatile.Read(ref _listedByTheRelay) is not 0)
        {
            return false;
        }

        if (Interlocked.Exchange(ref _staleListRefused, 1) is not 0)
        {
            return false;
        }

        var name = ToolNameOf(request);

        var client = caller.ClientInfo?.Name;

        // A shared host outlives the client's connection, so the client's list may still be the right one.
        var throughTheHost = !_ownsHost;

        if (throughTheHost)
        {
            ProxyLog.ToolListMayPredateTheSessionHost(_logger, name, client ?? "<unnamed>", BuildVersion.Current);
        }
        else
        {
            ProxyLog.ToolListPredatesThisServer(_logger, name, client ?? "<unnamed>", BuildVersion.Current);
        }

        var signatures = Signatures();

        await caller.SendMessageAsync(
            new JsonRpcNotification { Method = NotificationMethods.ToolListChangedNotification },
            cancellationToken).ConfigureAwait(false);

        // Sent past the place that answers every other call: nothing runs for it.
        await caller.SendMessageAsync(
            new JsonRpcResponse
            {
                Id = request.Id,
                Result = TextResult(SessionErrors.ToolListPredatesThisServer(name, BuildVersion.Current, client, signatures), isError: true),
            },
            cancellationToken).ConfigureAwait(false);

        return true;
    }

    /// <summary>The tool a <c>tools/call</c> names; a name that is not a string is <c>&lt;none&gt;</c>.</summary>
    internal static string ToolNameOf(JsonRpcRequest request) =>
        WireJson.Text(WireJson.Member(request.Params, "name")) ?? "<none>";

    /// <summary>Answers <c>tools/list</c> from the list compiled into this binary, rewritten.</summary>
    /// <remarks>
    /// MCP does not let the list differ per connection, so it holds the tools of every capability. A session without one of
    /// them forwards the call, and upstream answers that the tool does not exist.
    /// </remarks>
    private async Task AnswerToolsListAsync(McpServer caller, JsonRpcRequest request, CancellationToken cancellationToken)
    {
        // A fresh copy each time: the rewrite changes the object it is handed.
        var rewritten = SessionToolSurface.Rewrite(_upstream.Result(), _verdicts);

        // A call is checked against the list its caller was given.
        Volatile.Write(ref _signatures, ToolSignatures.From(rewritten));

        await caller.SendMessageAsync(
            new JsonRpcResponse { Id = request.Id, Result = rewritten },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What every tool takes. When a call comes before any list, it is read from the same compiled list.</summary>
    private ToolSignatures Signatures()
    {
        if (Volatile.Read(ref _signatures) is { } known)
        {
            return known;
        }

        var read = ToolSignatures.From(SessionToolSurface.Rewrite(_upstream.Result(), _verdicts));

        Volatile.Write(ref _signatures, read);
        return read;
    }

    /// <summary>Writes a refusal onto the session the call named, when this process holds it.</summary>
    /// <param name="session">The session's directory as the call named it, if it did.</param>
    /// <param name="tool">The tool, as the caller spelled it.</param>
    /// <param name="why">What the caller said it was for.</param>
    /// <param name="refusal">What the caller is told.</param>
    /// <returns>The session's own logger, or the shared one when there is none.</returns>
    private async Task<ILogger> RecordOnTheNamedSessionAsync(string? session, string tool, string? why, string refusal)
    {
        if (string.IsNullOrWhiteSpace(session) || _sessions.Find(session) is not { } named)
        {
            return _logger;
        }

        await RefusedAsync(named, tool, why, refusal).ConfigureAwait(false);
        return named.Logger;
    }

    /// <summary>Writes the refusal of a call that is not as it should be onto the session it names, and restarts that session's countdown.</summary>
    /// <param name="request">The call, of which only what can be read is used.</param>
    /// <param name="refusal">What the caller is told.</param>
    /// <returns>The session's own logger, or the shared one when the call names no open session.</returns>
    private async Task<ILogger> RecordWithWhatCanBeReadAsync(JsonRpcRequest request, string refusal)
    {
        var tool = WireJson.Text(WireJson.Member(request.Params, "name"));
        var arguments = WireJson.Member(request.Params, "arguments");
        var about = WireJson.Text(WireJson.Member(arguments, SessionToolSurface.SessionParameter)) ?? SessionDirectoryNamedBy(tool, arguments);

        _sessions.NoteActivity(about);

        return await RecordOnTheNamedSessionAsync(
            about,
            tool ?? Unreadable,
            WireJson.Text(WireJson.Member(arguments, SessionToolSurface.WhyParameter)),
            refusal).ConfigureAwait(false);
    }

    /// <summary>Refuses a call holding something .NET cannot read, and names the argument that holds it.</summary>
    /// <param name="call">The call to answer.</param>
    /// <param name="request">Its request.</param>
    /// <param name="fault">What it holds.</param>
    /// <returns>The send task.</returns>
    private async Task RefuseACallThatCannotBeReadAsync(CallInHand call, JsonRpcRequest request, JsonFault fault)
    {
        var tool = WireJson.Text(WireJson.Member(request.Params, "name"));

        // Names the argument when one holds it; it may also be the call's own metadata.
        var at = WireJson.Fault(WireJson.Member(request.Params, "arguments")) ?? fault with { Member = null };
        var refusal = SessionErrors.CallCannotBeRead(tool, at.Member, at.NameTwice);
        var logger = await RecordWithWhatCanBeReadAsync(request, refusal).ConfigureAwait(false);

        ProxyLog.CallCannotBeRead(logger, tool ?? Unreadable);
        await RefuseAsync(call, refusal).ConfigureAwait(false);
    }

    /// <summary>Waits until the session's browser is there, and after that until what this call alone needs beside it is.</summary>
    /// <remarks>
    /// The calls behind this one wait for the browser too, so it keeps its place for that. They do not need the recorder,
    /// which can be minutes later, so for that one it steps aside.
    /// </remarks>
    /// <param name="call">The call.</param>
    /// <param name="live">The session it named.</param>
    /// <param name="tool">The tool it named.</param>
    /// <param name="alsoNeeds">The shared component it needs beside the browser, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The call's own token.</param>
    /// <returns>Why the call cannot run after all, or <see langword="null"/> when it goes on in its turn.</returns>
    private async Task<string?> WaitForTheDownloadsAsync(CallInHand call, LiveSession live, string tool, string? alsoNeeds, CancellationToken cancellationToken)
    {
        var theBrowserIsThere = alsoNeeds is not null
            && await _sessions.Browsers.LookForTheBrowserAsync(tool, alsoNeeds: null, live).ConfigureAwait(false) is (null, null);

        if (!theBrowserIsThere
            && await _sessions.Browsers.WaitForTheBrowserAsync(tool, alsoNeeds: null, live, Connection, call.WaitsFor, cancellationToken).ConfigureAwait(false) is { } noBrowser)
        {
            return noBrowser;
        }

        if (alsoNeeds is null)
        {
            return null;
        }

        await call.StepsAsideAsync(cancellationToken).ConfigureAwait(false);

        if (await _sessions.Browsers.WaitForTheBrowserAsync(tool, alsoNeeds, live, Connection, call.WaitsFor, cancellationToken).ConfigureAwait(false) is { } incomplete)
        {
            return incomplete;
        }

        await call.StepsBackAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    private async Task AnswerToolsCallAsync(CallInHand call, JsonRpcRequest request, CancellationToken cancellationToken)
    {
        // First, because nothing below can read such a call or send it on: half a character throws wherever
        // it is touched, and a name twice throws at the first look into the object.
        if ((WireJson.Fault(request.Params) ?? WireJson.Fault(WireJson.Member(request.Params, "arguments"))) is { } fault)
        {
            await RefuseACallThatCannotBeReadAsync(call, request, fault).ConfigureAwait(false);
            return;
        }

        var parameters = request.Params as JsonObject;
        var arguments = parameters?["arguments"] as JsonObject;

        string? name;
        string? session;
        string? why;

        // Checked before anything reads them as strings: `GetValue<string>` throws on a number, and the caller
        // would get an internal error for an ordinary mistake.
        try
        {
            name = Text(parameters, "name");
            session = Text(arguments, SessionToolSurface.SessionParameter);
            why = Text(arguments, SessionToolSurface.WhyParameter);
        }
        catch (SessionToolException wrongKind)
        {
            var named = WireJson.Text(WireJson.Member(parameters, "name")) ?? Unreadable;
            var logger = await RecordWithWhatCanBeReadAsync(request, wrongKind.Message).ConfigureAwait(false);

            ProxyLog.CallRefused(logger, named, wrongKind.Message);
            await RefuseAsync(call, wrongKind.Message).ConfigureAwait(false);
            return;
        }

        // Every call that names a live session restarts its countdown, refused or not, so this comes before
        // anything that can refuse the call.
        var about = session ?? SessionDirectoryNamedBy(name, arguments);

        _sessions.NoteActivity(about);

        // For the text of `still_running`, and to drop the session's results when it is deleted.
        call.Names(about);

        var signatures = Signatures();
        var signature = signatures.Find(name);

        // A tool the verdict denies is answered as one that does not exist, so that a model does not try it
        // again.
        var verdict = _verdicts.Find(name);

        if (signature is null
            && !SessionToolSurface.IsAuthored(name)
            && verdict is not { Kind: ToolVerdictKind.Allow })
        {
            var named = name ?? "<none>";
            var absent = SessionErrors.ToolDoesNotExist(named, signatures);
            var recordedIn = await RecordOnTheNamedSessionAsync(session, named, why, absent).ConfigureAwait(false);

            ProxyLog.ToolDoesNotExist(recordedIn, named);
            await RefuseAsync(call, absent).ConfigureAwait(false);
            return;
        }

        // An argument the schema does not have is refused, because upstream drops it without a word. Before
        // every other refusal: a misspelt `session` is then told both what it sent and what is needed.
        if (signature?.Unrecognised(arguments) is { Count: > 0 } unrecognised)
        {
            var refusal = SessionErrors.UnrecognisedArguments(signature.Name, unrecognised, signature);
            var logger = await RecordOnTheNamedSessionAsync(about, signature.Name, why, refusal).ConfigureAwait(false);

            ProxyLog.UnrecognisedArguments(logger, signature.Name, string.Join(", ", unrecognised));
            await RefuseAsync(call, refusal).ConfigureAwait(false);
            return;
        }

        // About another call and not about a session.
        if (string.Equals(name, SessionToolSurface.WaitForResult, StringComparison.Ordinal))
        {
            await WaitForResultAsync(call, arguments, cancellationToken).ConfigureAwait(false);
            return;
        }

        // `browserai_page_tool` is BrowserAI's by name but is forwarded to the session's child, so it takes
        // the path below and gets the same checks as every forwarded call.
        if (SessionToolSurface.IsAuthored(name) && !string.Equals(name, SessionToolSurface.PageTool, StringComparison.Ordinal))
        {
            var authored = await _sessions.InvokeAsync(call, name!, arguments, cancellationToken).ConfigureAwait(false);

            if (authored.IsUnrecorded)
            {
                var recordedIn = await RecordOnTheNamedSessionAsync(about, name!, why, authored.Text).ConfigureAwait(false);

                ProxyLog.CallRefused(recordedIn, name!, authored.Text);
            }

            // The answer that opened the window already ends with a longer hint about it.
            var answer = CallAnswer.Text(
                authored.Text,
                authored.IsError,
                authored.Text.Contains(SettingsHoldBack.HeadedHint, StringComparison.Ordinal)
                    ? null
                    : reader => _sessions.HasAVisibleWindow(about, reader));

            await call.AnswerAsync(answer with { GoesOut = authored.GoesOut }).ConfigureAwait(false);

            return;
        }

        var tool = name ?? "<none>";

        // `session` decides which child gets the call, so there is nothing to fall back to.
        if (string.IsNullOrWhiteSpace(session))
        {
            // In the shared log: a call that names no session, or an unknown one, has no session log.
            ProxyLog.SessionMissing(_logger, tool);

            await RefuseAsync(call, SessionErrors.SessionMissing(tool)).ConfigureAwait(false);
            return;
        }

        if (_sessions.Find(session) is not { } live)
        {
            ProxyLog.UnknownSession(_logger, tool, session);
            await RefuseAsync(call, await SessionManager.ExplainUnknownSessionAsync(tool, session).ConfigureAwait(false)).ConfigureAwait(false);
            return;
        }

        // A session whose client has gone is taken over, its browser still open: this is how a client that was
        // restarted gets its session back. One that another client drives is refused.
        switch (live.Claim(Connection, out var holder))
        {
            case SessionClaim.HeldElsewhere:
            {
                var elsewhere = SessionErrors.SessionDrivenByAnotherClient(tool, live.Location.FullPath, holder!.Conversation());

                ProxyLog.SessionDrivenElsewhere(live.Logger, tool, live.Location.FullPath);
                await RefusedAsync(live, tool, why, elsewhere).ConfigureAwait(false);
                await RefuseAsync(call, elsewhere).ConfigureAwait(false);
                return;
            }

            case SessionClaim.Releasing:
                ProxyLog.UnknownSession(_logger, tool, session);
                await RefuseAsync(call, await SessionManager.ExplainUnknownSessionAsync(tool, session).ConfigureAwait(false)).ConfigureAwait(false);
                return;

            case SessionClaim.TakenOver:
                if (live.Logger.IsEnabled(LogLevel.Information))
                {
                    var driving = Connection.Describe();

                    SessionToolLog.TakenOver(live.Logger, live.Location.FullPath, driving);
                }

                break;

            default:
                break;
        }

        // The verdict comes from tool-verdicts.json. A name without a row is refused, because upstream opens a
        // browser before it looks a name up. This is no security boundary: the caller owns the session's
        // folder. BrowserAI's own tool has no row for a forward, so asking about it would refuse it.
        var decision = SessionToolSurface.IsAuthored(tool) ? ToolDecision.Allowed : _verdicts.Decide(tool);

        if (!decision.IsAllowed)
        {
            // A denied tool is answered above and does not come here; if one does, it gets the same answer.
            var refusal = decision.Refusal ?? SessionErrors.ToolDoesNotExist(tool, Signatures());

            ProxyLog.ToolRefused(live.Logger, tool, live.Location.FullPath);
            await RefusedAsync(live, tool, why, refusal).ConfigureAwait(false);
            await RefuseAsync(live, call, refusal).ConfigureAwait(false);
            return;
        }

        // A tool that waits for the person's switch. Read for each call, so that a click on the page counts at
        // once, in a session that is open too.
        if (verdict?.Switch is { } behind && await behind.RefusalAsync(tool, _host.OwnCode).ConfigureAwait(false) is { } off)
        {
            ProxyLog.ToolSwitchedOff(live.Logger, tool, live.Location.FullPath);
            await RefusedAsync(live, tool, why, off).ConfigureAwait(false);
            await RefuseAsync(live, call, off).ConfigureAwait(false);
            return;
        }

        // The verdict file can name an argument that is unsafe while a setting of the session is on. Before the
        // wait for the browser, because a refusal needs none.
        if (verdict?.RefusalFor(arguments, live.Settings.IsOn) is { } narrowed)
        {
            var refusedHere = SessionErrors.ArgumentRefusedWhileOn(tool, narrowed.Argument, narrowed.Setting, narrowed.Refusal);

            ProxyLog.ArgumentRefused(live.Logger, tool, narrowed.Argument, narrowed.Setting, live.Location.FullPath);
            await RefusedAsync(live, tool, why, refusedHere).ConfigureAwait(false);
            await RefuseAsync(live, call, refusedHere).ConfigureAwait(false);
            return;
        }

        // A resumed Firefox session opens its tabs again and then closes Playwright's blank page. A call that
        // came through before that would run on the blank page, so it waits here (see TabRestore).
        if (!live.BrowserStartSettled.IsCompleted)
        {
            ProxyLog.WaitsForTheBrowserStart(live.Logger, tool, live.Location.FullPath);
        }

        await live.BrowserStartSettled.WaitAsync(cancellationToken).ConfigureAwait(false);

        // A closed session refuses every call until browserai_resume. Forwarded, the call would start a new
        // browser on an empty page without the session's settings and tabs, and the model would not notice. A
        // browser that the person closed counts too; the watch on it can be later than this call.
        if (live.Closed is null && live.BrowserWasSeenUp && !live.BrowserIsOpen && !live.Child.ChildHasGone)
        {
            live.TheBrowserEnded(exitCode: null);
        }

        if (live.Closed is { } closure)
        {
            var closed = SessionErrors.SessionWasClosed(tool, live.Location.FullPath, closure, Connection);

            ProxyLog.SessionWasClosed(live.Logger, tool, live.Location.FullPath);
            await RefusedAsync(live, tool, why, closed).ConfigureAwait(false);
            await RefuseAsync(live, call, closed).ConfigureAwait(false);
            return;
        }

        // A browser that is not installed yet would hold the child for the whole download and then answer
        // with upstream's npx advice. The look starts the download; the call meets every other refusal first
        // and waits after them. A video can need a program that is downloaded after the browser.
        var alsoNeeds = ProvisionedBrowsers.NeededBy(live.Config.Browser, tool, WireJson.Text(WireJson.Member(arguments, "filename")));
        var (waitsFor, noBrowser) = await _sessions.Browsers.LookForTheBrowserAsync(tool, alsoNeeds, live).ConfigureAwait(false);

        if (noBrowser is not null)
        {
            await RefusedAsync(live, tool, why, noBrowser).ConfigureAwait(false);
            await RefuseAsync(live, call, noBrowser).ConfigureAwait(false);
            return;
        }

        var waitsForItsBrowser = waitsFor is not null;
        call.WaitsFor(waitsFor);

        // Asked before the wait for a browser and before the row, so that a call to a child that has gone is
        // refused at once. One that ends after this answers as ChildAnswer.WasNotSent, or fails the call.
        if (live.Child.ChildHasGone)
        {
            // The next BrowserAI to open the session says why it was closed.
            await live.RecordTheServerEndedAsync().ConfigureAwait(false);

            var gone = SessionErrors.BrowserServerHasGone(tool, live.Location.FullPath);

            ProxyLog.ChildHasGone(live.Logger, tool, live.Location.FullPath);
            await RefusedAsync(live, tool, why, gone).ConfigureAwait(false);
            await RefuseAsync(live, call, gone).ConfigureAwait(false);
            return;
        }

        // Nothing more goes to a Chromium that runs on another profile than its session's: the pages would
        // have other logins. See LiveSession.ProfileElsewhere.
        if (live.ProfileElsewhere() is { } folder)
        {
            var other = SessionErrors.BrowserRunsOnAnotherProfile(tool, live.Location.FullPath, folder, reached: false);

            ProxyLog.BrowserRunsOnAnotherProfile(live.Logger, tool, live.Location.FullPath, folder);
            await RefusedAsync(live, tool, why, other).ConfigureAwait(false);
            await RefuseAsync(live, call, other).ConfigureAwait(false);
            return;
        }

        // Refused here, because the child does not know `why`: the call would work and the session's log would
        // miss its reason. After the refusals above, which tell the caller something more useful, and before
        // the wait for a browser, which can take minutes.
        if (string.IsNullOrWhiteSpace(why))
        {
            ProxyLog.WhyMissing(live.Logger, tool, live.Location.FullPath);
            await RefusedAsync(live, tool, why, SessionErrors.WhyMissing(tool)).ConfigureAwait(false);
            await RefuseAsync(live, call, SessionErrors.WhyMissing(tool)).ConfigureAwait(false);
            return;
        }

        // Logged before the call goes out, so that a call that never returns has left its reason.
        SessionToolLog.Why(live.Logger, tool, why);

        // The row is written before the call, and a call that cannot be recorded is not forwarded: a gap in the
        // session's record that nobody is told about is worse than a refusal. From here until the row is
        // settled the call counts as running on the session, also when its client has gone.
        using var running = live.Running(onlyWaits: waitsForItsBrowser);
        long row;

        // The calls to one session go into its record and to its browser in the order they came. One that waits for a
        // download takes its turn after that, so that the calls behind it can say what they wait for.
        if (!waitsForItsBrowser)
        {
            await call.ItsTurnAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            row = await live.Lock.AppendAsync(tool, why).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            ProxyLog.LogEntryRefused(live.Logger, tool, live.Location.FullPath, failure);

            await RefuseAsync(live, call, SessionErrors.SessionLogCouldNotBeWritten(tool, live.Lock.Location.DataFile, failure.Message)).ConfigureAwait(false);
            return;
        }

        var outcome = SessionStore.InFlight;
        byte[]? payload = null;

        // The arguments and the answer pass unchanged, apart from `session` and `why`, which BrowserAI added.
        // They are removed from a clone, because the request object is the SDK's and may be read again. The
        // child's allowUnrestrictedFileAccess is false, which is what keeps its files inside output\.
        var isPageTool = string.Equals(tool, SessionToolSurface.PageTool, StringComparison.Ordinal);

        var forwarded = request.Params?.DeepClone() as JsonObject;

        if (forwarded?["arguments"] is JsonObject cloned)
        {
            _ = cloned.Remove(SessionToolSurface.SessionParameter);
            _ = cloned.Remove(SessionToolSurface.WhyParameter);
        }

        WithoutTheCallersEnvelope(forwarded);

        try
        {
            // Holds the session's countdown while the call runs, or a slow call would have its browser closed.
            using var driving = live.Driving(tool, arguments);

            // Released as soon as nobody can want the call any more; its client may go while it runs.
            call.Drives(driving);

            // A call whose browser is still being installed waits here and then runs. Its caller gets
            // `still_running` meanwhile, with how far the download is.
            if (waitsForItsBrowser)
            {
                if (await WaitForTheDownloadsAsync(call, live, tool, alsoNeeds, cancellationToken).ConfigureAwait(false) is { } whyNot)
                {
                    outcome = SessionStore.Failed;
                    payload = Encoding.UTF8.GetBytes(whyNot);

                    await RefuseAsync(live, call, whyNot).ConfigureAwait(false);
                    return;
                }

                running.GoesOn();

                await call.ItsTurnAsync(cancellationToken).ConfigureAwait(false);
            }

            // Read again, because a call can wait minutes for its browser, and the person can have switched the
            // tool off meanwhile. From here on the call runs, and is left to end.
            if (verdict?.Switch is { } still && await still.RefusalAsync(tool, _host.OwnCode).ConfigureAwait(false) is { } offByNow)
            {
                ProxyLog.ToolSwitchedOff(live.Logger, tool, live.Location.FullPath);

                outcome = SessionStore.Failed;
                payload = Encoding.UTF8.GetBytes(offByNow);

                await RefuseAsync(live, call, offByNow).ConfigureAwait(false);
                return;
            }

            // From here on an earlier tab close no longer explains why the browser ends.
            live.NoteTheCall();

            // The name that goes out is upstream's own name for the page's tool. It is looked up in the live tab at
            // every call, because after a navigation the same name is another page's code.
            PageToolResolution? resolved = null;

            if (isPageTool)
            {
                resolved = await PageTools.ResolvePageToolAsync(live, arguments, cancellationToken).ConfigureAwait(false);

                if (resolved.Refusal is { } unresolved)
                {
                    outcome = SessionStore.Failed;
                    payload = Encoding.UTF8.GetBytes(unresolved);

                    await RefuseAsync(live, call, unresolved).ConfigureAwait(false);
                    return;
                }

                forwarded = resolved.Call;
            }

            // A page's own tool can run for ever. Upstream ends it after 30 s (playwright-core 1.66), which cannot
            // be set from here; this limit is shorter, so that the model gets BrowserAI's explanation. The other
            // tools are left alone: browser_evaluate and browser_run_code_unsafe run as long as their script does.
            using var budget = isPageTool ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;

            budget?.CancelAfter(SessionToolSurface.PageToolBudget);

            ChildAnswer answer;

            try
            {
                answer = await live.Child.AskInTurnAsync(request.Method, forwarded, call.PassesItsTurn, budget?.Token ?? cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (budget is { IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested)
            {
                // BrowserAI's own limit and not the caller's cancellation, so the caller gets an answer. The child
                // cannot stop the page's code, and the text says so.
                var abandoned = SessionErrors.PageToolDidNotAnswer(
                    resolved!.Name,
                    resolved.WireName,
                    SessionToolSurface.PageToolBudget);

                ProxyLog.PageToolAbandoned(live.Logger, tool, live.Location.FullPath);

                outcome = SessionStore.Failed;
                payload = Encoding.UTF8.GetBytes(abandoned);

                await RefuseAsync(live, call, abandoned).ConfigureAwait(false);
                return;
            }

            if (answer.WasNotSent)
            {
                // The child ended after the look at it above. The answer is the same, because nothing reached it.
                await live.RecordTheServerEndedAsync().ConfigureAwait(false);

                var gone = SessionErrors.BrowserServerHasGone(tool, live.Location.FullPath);

                ProxyLog.ChildHasGone(live.Logger, tool, live.Location.FullPath);

                outcome = SessionStore.Failed;
                payload = Encoding.UTF8.GetBytes(gone);

                await RefuseAsync(live, call, gone).ConfigureAwait(false);
                return;
            }

            (outcome, payload) = Judge(answer);

            // Whether this call closed the last tab decides how the browser's end after it is described.
            if (outcome is SessionStore.Successful)
            {
                live.NoteWhatATabCloseLeft(tool, arguments, answer.Response?.Result);
            }

            // Before the caller hears the answer: the browser can end right after it, and an end that nobody
            // watched lets the next call start a new browser.
            live.WatchTheBrowser();

            // The answer comes from a page with other logins than the session's, so it is not handed over.
            if (live.ProfileElsewhere() is { } elsewhere)
            {
                var other = SessionErrors.BrowserRunsOnAnotherProfile(tool, live.Location.FullPath, elsewhere, reached: true);

                ProxyLog.BrowserRunsOnAnotherProfile(live.Logger, tool, live.Location.FullPath, elsewhere);

                outcome = SessionStore.Failed;
                payload = Encoding.UTF8.GetBytes(other);

                await RefuseAsync(live, call, other).ConfigureAwait(false);
                return;
            }

            // The one successful answer BrowserAI reads: Chromium repeats a screenshot past 16,384 px on a side and
            // still reports success. Firefox reports an error of its own past its limit. See ScreenshotLimit.
            if (outcome is SessionStore.Successful
                && string.Equals(tool, ScreenshotLimit.ScreenshotTool, StringComparison.Ordinal)
                && !BrowserConfiguration.IsFirefox(live.Config.Browser)
                && await ScreenshotLimit.RefusalAsync(answer.Response?.Result, Path.Combine(live.Location.FullPath, SessionLayout.OutputFolderName)).ConfigureAwait(false) is { } repeated)
            {
                ProxyLog.ScreenshotPastChromiumsLimit(live.Logger, tool, live.Location.FullPath);

                outcome = SessionStore.Failed;
                payload = Encoding.UTF8.GetBytes(repeated);

                await RefuseAsync(live, call, repeated).ConfigureAwait(false);
                return;
            }

            if (answer.Response is { } response)
            {
                // The one answer BrowserAI rewrites: upstream's advice to install a browser with npx, which a model
                // would run. It installs another browser in a folder BrowserAI never uses.
                if (Remediate(response) is { } corrected)
                {
                    ProxyLog.RemediationRewritten(live.Logger, tool, live.Location.FullPath);

                    await call.AnswerAsync(new CallAnswer { Result = corrected }).ConfigureAwait(false);
                    return;
                }

                // While the session's window is on the person's screen, a line of BrowserAI's follows in a text block of
                // its own. See VisibleWindowReminder.
                await AnswerChildResultAsync(live, call, request.Id, response, answer.Payload).ConfigureAwait(false);
                return;
            }

            // The caller and the session's record get a sentence; the exception goes to the log.
            var ended = SessionErrors.BrowserServerEndedDuringTheCall(tool, live.Location.FullPath);

            if (answer.ProtocolFailure is null)
            {
                payload = Encoding.UTF8.GetBytes(ended);
            }

            await AnswerFailureAsync(live.Logger, call, request, answer, ended).ConfigureAwait(false);
        }
        finally
        {
            // In a finally, so that every way out settles the row, a cancelled call too. A row that stays
            // `in-flight` then means that the call really never came back.
            await live.Lock.SettleAsync(
                row,
                outcome is SessionStore.InFlight ? SessionStore.Failed : outcome,
                outcome is SessionStore.InFlight
                    ? Encoding.UTF8.GetBytes("The call did not reach the child, or the caller cancelled it before an answer arrived. BrowserAI never saw a result.")
                    : payload).ConfigureAwait(false);

            // Watched above for an answered call; this is for every other way out.
            live.WatchTheBrowser();
        }
    }

    /// <summary>The session directory in a call's <c>directory</c> argument, for the three tools that take one there, or <see langword="null"/>.</summary>
    /// <remarks>A <c>directory</c> of the wrong type is not refused here: the tool does that itself.</remarks>
    private static string? SessionDirectoryNamedBy(string? tool, JsonNode? arguments) =>
        tool is SessionToolSurface.Init or SessionToolSurface.Resume or SessionToolSurface.Destroy
            ? WireJson.Text(WireJson.Member(arguments, "directory"))
            : null;

    /// <summary>A string argument, or <see langword="null"/> when there is none.</summary>
    /// <param name="node">The object the argument lives in.</param>
    /// <param name="name">The argument.</param>
    /// <returns>The string, or <see langword="null"/>.</returns>
    /// <exception cref="SessionToolException">It is there and it is not a string.</exception>
    private static string? Text(JsonObject? node, string name)
    {
        if (node?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        return value.GetValueKind() is JsonValueKind.String
            ? value.GetValue<string>()
            : throw new SessionToolException(
                $"'{name}' must be a string, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
    }

    /// <summary>Records a refused call on the session it named, as a call that failed.</summary>
    /// <remarks>A failure to record is only logged: the caller gets the refusal it can act on.</remarks>
    /// <param name="live">The session the call named.</param>
    /// <param name="tool">The tool name, as the caller spelled it.</param>
    /// <param name="why">What the caller said it was for, if it said anything.</param>
    /// <param name="refusal">What the caller is told.</param>
    /// <returns>The record, which never fails.</returns>
    private static Task RefusedAsync(LiveSession live, string tool, string? why, string refusal) =>
        SessionClaims.RecordTheRefusalAsync(live.Lock, live.Logger, tool, why ?? string.Empty, refusal);

    /// <summary>How a forwarded call ended, and what the session's record keeps of it: nothing of a call that worked, the whole failure otherwise.</summary>
    /// <remarks>
    /// Upstream answers a tool's error inside an ordinary result, so <c>isError</c> has to be read, or every timeout would be
    /// recorded as a success.
    /// </remarks>
    private static (string Outcome, byte[]? Payload) Judge(ChildAnswer answer)
    {
        if (answer.Response is { } response)
        {
            if ((response.Result as JsonObject)?["isError"]?.GetValueKind() is not JsonValueKind.True)
            {
                return (SessionStore.Successful, null);
            }

            return (
                SessionStore.Failed,
                answer.Payload is { } captured
                    ? captured.Json
                    : Encoding.UTF8.GetBytes(response.Result?.ToJsonString() ?? "the child answered with an error and no content"));
        }

        if (answer.ProtocolFailure is { } protocolFailure)
        {
            return (
                SessionStore.Failed,
                answer.Payload is { } captured ? captured.Json : Encoding.UTF8.GetBytes(protocolFailure.ToString()));
        }

        return (
            SessionStore.Failed,
            Encoding.UTF8.GetBytes(
                answer.TransportFailure?.ToString() ?? "The child answered with neither a result nor an error."));
    }

    /// <summary>Replaces upstream's install advice in a child's answer, or returns <see langword="null"/> when there is none.</summary>
    /// <remarks>
    /// Only an answer with <c>isError</c> is read, because a page that shows the same sentence must pass unchanged. An error
    /// answer can hold text of a page too; <see cref="ProvisioningRemediation"/> then replaces nothing but upstream's exact
    /// sentence.
    /// </remarks>
    private JsonObject? Remediate(JsonRpcResponse response)
    {
        // `GetValueKind()` and WireJson, because the plain reads throw on a wrong type or on half a character.
        if (response.Result is not JsonObject result
            || result["content"] is not JsonArray
            || result["isError"]?.GetValueKind() is not JsonValueKind.True)
        {
            return null;
        }

        var copy = (JsonObject)result.DeepClone();
        var rewritten = false;

        foreach (var block in (JsonArray)copy["content"]!)
        {
            if (block is not JsonObject text
                || WireJson.Text(text["text"]) is not { } original
                || ProvisioningRemediation.Rewrite(original, _sessions.BrowsersDirectory) is not { } replacement)
            {
                continue;
            }

            text["text"] = replacement;
            rewritten = true;
        }

        return rewritten ? copy : null;
    }

    /// <summary>Answers a request for the result of a call that answered <c>still_running</c>.</summary>
    /// <remarks>
    /// The value the caller hands over is a secret, so no refusal and no log line repeats it. No row is written: the call it asks
    /// about has its own.
    /// </remarks>
    private async Task WaitForResultAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken)
    {
        string value;

        try
        {
            value = CallArguments.Required(arguments, SessionToolSurface.CallParameter);
        }
        catch (SessionToolException refusal)
        {
            await RefuseAsync(call, refusal.Message).ConfigureAwait(false);
            return;
        }

        await _host.SlowCalls.WaitAsync(call, value, cancellationToken).ConfigureAwait(false);
    }

    private static Task RefuseAsync(CallInHand call, string text) =>
        call.AnswerAsync(CallAnswer.Text(text, isError: true));

    // About a session this caller drives: with the reminder while its window is up.
    private Task RefuseAsync(LiveSession live, CallInHand call, string text) =>
        call.AnswerAsync(CallAnswer.Text(text, isError: true, WindowOf(live)));

    /// <summary>Asks whether a session's window is up when the answer goes out, which may be long after the call.</summary>
    private Func<CallerConnection, bool> WindowOf(LiveSession live) =>
        _ => _sessions.Find(live.Location.FullPath) is { WindowIsVisible: true };

    private static Task AnswerFailureAsync(ILogger log, CallInHand call, JsonRpcRequest request, ChildAnswer answer, string ended) =>
        answer.ProtocolFailure is { } protocolFailure
            ? AnswerChildErrorAsync(log, call, request.Id, protocolFailure, answer.Payload)
            : AnswerTransportFailureAsync(
                log,
                call,
                request.Id,
                request.Method,
                answer.TransportFailure ?? new InvalidOperationException("The child answered with neither a result nor an error."),
                ended);

    /// <summary>Answers a caller with the child's result, in the child's own bytes.</summary>
    /// <remarks>When the bytes were not captured, the answer is right but escaped by BrowserAI, and that is logged.</remarks>
    /// <param name="live">The session the call was made in.</param>
    /// <param name="call">The call to answer.</param>
    /// <param name="callerId">The caller's own request id.</param>
    /// <param name="response">The child's response.</param>
    /// <param name="payload">The child's frame as captured bytes, when the transport kept it.</param>
    /// <returns>The send task.</returns>
    private Task AnswerChildResultAsync(LiveSession live, CallInHand call, RequestId callerId, JsonRpcResponse response, VerbatimPayload? payload)
    {
        if (payload is null)
        {
            ProxyLog.VerbatimPayloadMissing(live.Logger, callerId.ToString());
        }

        return call.AnswerAsync(new CallAnswer { Result = response.Result, Bytes = payload?.Json, WindowIsUp = WindowOf(live) });
    }

    /// <summary>Answers a caller with the child's own JSON-RPC error, in its own bytes when they were captured.</summary>
    private static Task AnswerChildErrorAsync(ILogger log, CallInHand call, RequestId callerId, McpProtocolException exception, VerbatimPayload? payload)
    {
        if (payload is { } captured)
        {
            return call.AnswerAsync(new CallAnswer { Error = DetailFrom(captured), Bytes = captured.Json });
        }

        ProxyLog.VerbatimPayloadMissing(log, callerId.ToString());

        return call.AnswerAsync(new CallAnswer
        {
            Error = new JsonRpcErrorDetail
            {
                Code = (int)exception.ErrorCode,
                Message = exception.Message.StartsWith(RemoteErrorPrefix, StringComparison.Ordinal)
                    ? exception.Message[RemoteErrorPrefix.Length..]
                    : exception.Message,
            },
        });
    }

    /// <summary>Answers a caller whose call the child never completed.</summary>
    /// <remarks>As a JSON-RPC error and not a tool result: the transport failed, and the message says how to bring the session back.</remarks>
    private static Task AnswerTransportFailureAsync(ILogger log, CallInHand call, RequestId callerId, string method, Exception cause, string ended)
    {
        ProxyLog.ChildDidNotAnswer(log, method, callerId.ToString(), cause);

        return call.AnswerAsync(new CallAnswer
        {
            Error = new JsonRpcErrorDetail
            {
                Code = (int)McpErrorCode.InternalError,
                Message = ended,
            },
        });
    }
}

/// <summary>Log messages for the proxy.</summary>
internal static partial class ProxyLog
{
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Child protocol negotiated. requested={Requested} negotiated={Negotiated}")]
    public static partial void ChildProtocolNegotiated(ILogger logger, string requested, string negotiated);

    /// <summary>A result had to be serialised again, because its raw frame was not captured.</summary>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Error,
        Message = "The raw frame for caller request {CallerRequestId} was not captured, so it is being answered from a re-serialised result. Passthrough is no longer byte-identical.")]
    public static partial void VerbatimPayloadMissing(ILogger logger, string callerRequestId);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Error,
        Message = "The child did not answer '{Method}' for caller request {CallerRequestId}.")]
    public static partial void ChildDidNotAnswer(ILogger logger, string method, string callerRequestId, Exception exception);

    /// <summary>A call goes to the child. <c>cancellable</c> is false when the caller's token cannot be cancelled, and a cancellation would then never reach the child.</summary>
    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Debug,
        Message = "Forwarding '{Method}' to the child as {ChildRequestId}. cancellable={Cancellable}")]
    public static partial void Forwarding(ILogger logger, string method, string childRequestId, bool cancellable);

    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Error,
        Message = "'{Method}' was not forwarded: the browser server for {Session} has gone. Nothing was sent to it.")]
    public static partial void ChildHasGone(ILogger logger, string method, string session);

    [LoggerMessage(
        EventId = 22,
        Level = LogLevel.Information,
        Message = "'{Method}' was not forwarded: the browser for {Session} was closed, and browser calls are refused until browserai_resume.")]
    public static partial void SessionWasClosed(ILogger logger, string method, string session);

    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Information,
        Message = "'{Tool}' named session '{Session}', which is not open in this process; the caller was told to resume it.")]
    public static partial void UnknownSession(ILogger logger, string tool, string session);

    /// <summary>A connection called a tool before it listed them, and the host cannot tell whether its list was this version's.</summary>
    [LoggerMessage(
        EventId = 24,
        Level = LogLevel.Information,
        Message = "'{Tool}' arrived from client '{Client}' before any tools/list on this connection to the session host, BrowserAI {Version}, which cannot tell whether the client's list was its own. Held back once, and notifications/tools/list_changed was sent with the answer.")]
    public static partial void ToolListMayPredateTheSessionHost(ILogger logger, string tool, string client, string version);

    [LoggerMessage(
        EventId = 23,
        Level = LogLevel.Information,
        Message = "'{Tool}' named the session at {Session}, which another client drives right now; the call was refused and nothing was forwarded.")]
    public static partial void SessionDrivenElsewhere(ILogger logger, string tool, string session);

    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Information,
        Message = "'{Tool}' named no session; it was refused, and nothing was sent to a child.")]
    public static partial void SessionMissing(ILogger logger, string tool);

    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Information,
        Message = "'{Tool}' was refused on the session at {Session}: this build's tool-verdicts.json does not allow it to be forwarded. Nothing reached the browser.")]
    public static partial void ToolRefused(ILogger logger, string tool, string session);

    /// <summary>A call came without <c>why</c>. A warning: a client that keeps leaving it out does not read the schema.</summary>
    [LoggerMessage(
        EventId = 14,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} arrived without 'why', which its schema requires. Nothing was forwarded.")]
    public static partial void WhyMissing(ILogger logger, string tool, string session);

    /// <summary>A call was refused because its log entry could not be written, which also puts the session's ownership in doubt.</summary>
    [LoggerMessage(
        EventId = 15,
        Level = LogLevel.Error,
        Message = "'{Tool}' on the session at {Session} was not forwarded: its log entry could not be written.")]
    public static partial void LogEntryRefused(ILogger logger, string tool, string session, Exception failure);

    /// <summary>Upstream's install advice was replaced: the one answer that is not the child's own bytes.</summary>
    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} answered with upstream's 'npx @playwright/mcp install-browser' advice, which does not apply to a BrowserAI install. It was replaced, so that answer is not byte-identical.")]
    public static partial void RemediationRewritten(ILogger logger, string tool, string session);

    [LoggerMessage(
        EventId = 17,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} abandoned a page tool that had not answered. The browser server gives up on it a little later, but the page's own code may go on running; navigating the tab or closing it ends that.")]
    public static partial void PageToolAbandoned(ILogger logger, string tool, string session);

    /// <summary>A Chromium screenshot was too large to be right and was refused. The file is still in the session's output folder.</summary>
    [LoggerMessage(
        EventId = 28,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} returned a screenshot larger than Chromium captures faithfully, so it was refused and not handed over. Chromium's issue: https://issues.chromium.org/issues/41347676")]
    public static partial void ScreenshotPastChromiumsLimit(ILogger logger, string tool, string session);

    /// <summary>A session's Chromium keeps its profile in another folder than the session's. Only the person can remove the policy that does it.</summary>
    [LoggerMessage(
        EventId = 32,
        Level = LogLevel.Warning,
        Message = "'{Tool}' on the session at {Session} was refused: its browser keeps its profile in {Folder} and not in the session's own folder, which a Windows policy named UserDataDir does.")]
    public static partial void BrowserRunsOnAnotherProfile(ILogger logger, string tool, string session, string folder);

    /// <summary>A call waits for the session's resume to finish starting its browser, which explains a slow call.</summary>
    [LoggerMessage(
        EventId = 29,
        Level = LogLevel.Information,
        Message = "'{Tool}' on the session at {Session} waits for the session's resume to finish starting its browser before it goes on.")]
    public static partial void WaitsForTheBrowserStart(ILogger logger, string tool, string session);

    /// <summary>A connection called a tool before it asked for a list, so its list came from another BrowserAI. Normal after an update.</summary>
    [LoggerMessage(
        EventId = 18,
        Level = LogLevel.Information,
        Message = "'{Tool}' arrived from client '{Client}' before any tools/list on this connection, so its tool list predates BrowserAI {Version}. Held back once, and notifications/tools/list_changed was sent with the answer.")]
    public static partial void ToolListPredatesThisServer(ILogger logger, string tool, string client, string version);

    [LoggerMessage(
        EventId = 26,
        Level = LogLevel.Information,
        Message = "'{Tool}' is not a tool this BrowserAI has; the call was refused and nothing ran.")]
    public static partial void ToolDoesNotExist(ILogger logger, string tool);

    [LoggerMessage(
        EventId = 27,
        Level = LogLevel.Warning,
        Message = "'{Tool}' arrived with arguments its schema does not have ({Arguments}); the call was refused and nothing ran.")]
    public static partial void UnrecognisedArguments(ILogger logger, string tool, string arguments);

    [LoggerMessage(
        EventId = 31,
        Level = LogLevel.Warning,
        Message = "'{Tool}' arrived with half a character, or with one name twice, which cannot be read; the call was refused and nothing ran.")]
    public static partial void CallCannotBeRead(ILogger logger, string tool);

    /// <summary>A call was refused for what it was given or left out. In the shared log it is the only trace of one that names no open session.</summary>
    [LoggerMessage(
        EventId = 33,
        Level = LogLevel.Information,
        Message = "'{Tool}' was refused and nothing ran: {Reason}")]
    public static partial void CallRefused(ILogger logger, string tool, string reason);

    [LoggerMessage(
        EventId = 30,
        Level = LogLevel.Information,
        Message = "'{Tool}' with '{Argument}' was refused in the session at {Session}, whose '{Setting}' is on; nothing was forwarded.")]
    public static partial void ArgumentRefused(ILogger logger, string tool, string argument, string setting, string session);

    [LoggerMessage(
        EventId = 34,
        Level = LogLevel.Information,
        Message = "'{Tool}' was refused in the session at {Session}, because the person has not switched it on; nothing was forwarded.")]
    public static partial void ToolSwitchedOff(ILogger logger, string tool, string session);

    // Published versions wrote these ids for other events, so nothing may take them. ProxyLogTests reads
    // the next line.
    // RETIRED-EVENT-IDS: 10, 11, 12, 19, 20, 21
}
