// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Proxy;

/// <summary>
/// The MCP server behind a relay: it answers a call to one of BrowserAI's own tools, and decides which child gets a call to
/// one of <c>@playwright/mcp</c>'s.
/// </summary>
/// <remarks>
/// <para>
/// Nothing that is forwarded goes through a contract type of the SDK. Those lose data without an error:
/// <c>ContentBlock</c> drops unknown members and throws on an unknown content type, <c>Tool</c> drops what it does not
/// know, and <c>ListToolsAsync</c> leaves tools out. Requests go out as raw <see cref="JsonRpcRequest"/>s, and an
/// answer comes back as the exact bytes the child wrote.
/// </para>
/// <para>
/// The relay answers <c>tools/list</c> itself and refuses the call of a client that never asked for one, so neither is done
/// here.
/// </para>
/// <para>
/// The options carry no <c>CallToolHandler</c> on purpose. If the filter below ever let a call through, the caller gets
/// an error, which is noticed, and not an answer with something missing.
/// </para>
/// </remarks>
internal sealed partial class BrowserProxy : IAsyncDisposable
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

    /// <summary>What a session's record and the logs call a tool whose name cannot be read.</summary>
    private const string Unreadable = "<unreadable>";

    private readonly SessionHost _host;
    private readonly SessionManager _sessions;
    private readonly ToolVerdicts _verdicts;
    private readonly UpstreamToolList _upstream;
    private readonly ILogger _logger;

    private int _disposed;

    /// <summary>What every tool takes, or <see langword="null"/> before the first call.</summary>
    private ToolSignatures? _signatures;

    /// <summary>A proxy for one connection over a host's sessions. Disposing it lets go of what the connection drove.</summary>
    /// <param name="host">The host, which goes on without it.</param>
    /// <param name="connection">The connection.</param>
    public BrowserProxy(SessionHost host, CallerConnection connection)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(connection);

        _host = host;
        Connection = connection;
        _sessions = host.Sessions;
        _verdicts = host.Verdicts;
        _upstream = host.UpstreamTools;
        _logger = host.LoggerFactory.CreateLogger<BrowserProxy>();
    }

    /// <summary>The connection this proxy answers.</summary>
    public CallerConnection Connection { get; }

    /// <summary>The options the MCP server is built from. A message filter answers every <c>tools/call</c> before any handler.</summary>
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

        await _host.EndAsync(Connection).ConfigureAwait(false);
    }

    /// <summary>A tool result carrying one text block.</summary>
    internal static JsonObject TextResult(string text, bool isError) =>
        new()
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            ["isError"] = isError,
        };

    private async Task OnIncomingAsync(McpMessageHandler next, MessageContext context, CancellationToken cancellationToken)
    {
        // For every message: a child may report progress on the very first call.
        Connection.AnsweredThrough(context.Server);

        if (context.JsonRpcMessage is JsonRpcRequest { Method: RequestMethods.ToolsCall } request)
        {
            // Every call is answered in time: with its own answer, or with `still_running` before the client
            // gives up. Nothing a call waits for below needs a limit of its own.
            await _host.SlowCalls.ServeAsync(
                Connection,
                context.Server,
                request,
                (call, work) => AnswerToolsCallAsync(call, request, work),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await next(context, cancellationToken).ConfigureAwait(false);

        // After the SDK has handled the handshake, so that this is what it accepted.
        if (context.JsonRpcMessage is JsonRpcRequest { Method: RequestMethods.Initialize }
            && context.Server.ClientInfo is { } introduced)
        {
            Connection.Introduced(introduced.Name);
        }
    }

    /// <summary>The tool a <c>tools/call</c> names; a name that is not a string is <c>&lt;none&gt;</c>.</summary>
    internal static string ToolNameOf(JsonRpcRequest request) =>
        WireJson.Text(WireJson.Member(request.Params, "name")) ?? "<none>";

    /// <summary>What every tool takes, read from the list compiled into this binary.</summary>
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
        if (_sessions.FindNamed(session) is not { } named)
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
        var about = SessionAbout(tool, arguments);

        _sessions.NoteActivity(about);

        return await RecordOnTheNamedSessionAsync(
            about,
            tool ?? Unreadable,
            WireJson.Text(WireJson.Member(arguments, SessionToolSurface.ReasonParameterOf(tool))),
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

    /// <summary>The first thing in a call that cannot be read, in one of the three objects that are looked into here.</summary>
    internal static JsonFault? WhatCannotBeRead(JsonRpcRequest call) =>
        WireJson.Fault(call.Params)
        ?? WireJson.Fault(WireJson.Member(call.Params, "arguments"))
        ?? WireJson.Fault(WireJson.Member(call.Params, "_meta"));

    private async Task AnswerToolsCallAsync(CallInHand call, JsonRpcRequest request, CancellationToken cancellationToken)
    {
        // First, because nothing below can read such a call or send it on: half a character throws wherever
        // it is touched, and a name twice throws at the first look into the object.
        if (WhatCannotBeRead(request) is { } fault)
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
            why = Text(arguments, SessionToolSurface.ReasonParameterOf(name));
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
        var about = SessionAbout(name, arguments);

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
            // Held here, and the call spells its folder another way. A resume would change nothing about that.
            if (_sessions.FindNamed(session) is { } open)
            {
                var spelled = SessionErrors.SessionSpelledAnotherWay(tool, open.Location.FullPath);

                ProxyLog.CallRefused(open.Logger, tool, spelled);
                await RefusedAsync(open, tool, why, spelled).ConfigureAwait(false);
                await RefuseAsync(call, spelled).ConfigureAwait(false);
                return;
            }

            await RefuseAnUnknownSessionAsync(call, tool, session).ConfigureAwait(false);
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
                await RefuseAnUnknownSessionAsync(call, tool, session).ConfigureAwait(false);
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
            await RecordAndRefuseAsync(live, call, tool, why, refusal).ConfigureAwait(false);
            return;
        }

        // A tool that waits for the person's switch. Read for each call, so that a click on the page counts at
        // once, in a session that is open too.
        if (verdict?.Switch is { } behind && await behind.RefusalAsync(tool, _host.OwnCode).ConfigureAwait(false) is { } off)
        {
            ProxyLog.ToolSwitchedOff(live.Logger, tool, live.Location.FullPath);
            await RecordAndRefuseAsync(live, call, tool, why, off).ConfigureAwait(false);
            return;
        }

        // The verdict file can name an argument that is unsafe while a setting of the session is on. Before the
        // wait for the browser, because a refusal needs none.
        if (verdict?.RefusalFor(arguments, live.Settings.IsOn) is { } narrowed)
        {
            var refusedHere = SessionErrors.ArgumentRefusedWhileOn(tool, narrowed.Argument, narrowed.Setting, narrowed.Refusal);

            ProxyLog.ArgumentRefused(live.Logger, tool, narrowed.Argument, narrowed.Setting, live.Location.FullPath);
            await RecordAndRefuseAsync(live, call, tool, why, refusedHere).ConfigureAwait(false);
            return;
        }

        // A name that would make Windows sign in to another computer goes no further than this.
        if (FileArguments.OnAnotherComputer(arguments) is { } naming)
        {
            ProxyLog.FileOnAnotherComputer(live.Logger, tool, naming, live.Location.FullPath);
            await RecordAndRefuseAsync(live, call, tool, why, SessionErrors.FileOnAnotherComputer(tool, naming)).ConfigureAwait(false);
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
        live.SeeWhetherTheBrowserWent();

        if (live.Closed is not null)
        {
            var closed = live.RefusalOfAClosedSession(tool, Connection);

            ProxyLog.SessionWasClosed(live.Logger, tool, live.Location.FullPath);
            await RecordAndRefuseAsync(live, call, tool, why, closed).ConfigureAwait(false);
            return;
        }

        // A browser that is not installed yet would hold the child for the whole download and then answer
        // with upstream's npx advice. The look starts the download; the call meets every other refusal first
        // and waits after them. A video can need a program that is downloaded after the browser.
        var alsoNeeds = ProvisionedBrowsers.NeededBy(live.Config.Browser, tool, WireJson.Text(WireJson.Member(arguments, "filename")));
        var (waitsFor, noBrowser) = await _sessions.Browsers.LookForTheBrowserAsync(tool, alsoNeeds, live).ConfigureAwait(false);

        if (noBrowser is not null)
        {
            await RecordAndRefuseAsync(live, call, tool, why, noBrowser).ConfigureAwait(false);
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
            await RecordAndRefuseAsync(live, call, tool, why, gone).ConfigureAwait(false);
            return;
        }

        // Nothing more goes to a Chromium that runs on another profile than its session's: the pages would
        // have other logins. See LiveSession.ProfileElsewhere.
        if (live.ProfileElsewhere() is { } folder)
        {
            var other = SessionErrors.BrowserRunsOnAnotherProfile(tool, live.Location.FullPath, folder, reached: false);

            ProxyLog.BrowserRunsOnAnotherProfile(live.Logger, tool, live.Location.FullPath, folder);
            await RecordAndRefuseAsync(live, call, tool, why, other).ConfigureAwait(false);
            return;
        }

        // Refused here, because the child does not know `why`: the call would work and the session's log would
        // miss its reason. After the refusals above, which tell the caller something more useful, and before
        // the wait for a browser, which can take minutes.
        if (string.IsNullOrWhiteSpace(why))
        {
            ProxyLog.WhyMissing(live.Logger, tool, live.Location.FullPath);
            await RecordAndRefuseAsync(live, call, tool, why, SessionErrors.WhyMissing(tool)).ConfigureAwait(false);
            return;
        }

        await ForwardAsync(live, call, request, arguments, tool, why, verdict?.Switch, alsoNeeds, waitsForItsBrowser, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The session a call is about: its <c>session</c>, or the <c>directory</c> of the three tools that take one there. <see langword="null"/> when it names none.</summary>
    /// <remarks>
    /// BrowserAI's own tools take a folder in any spelling, so theirs is resolved in the way they do it: what is kept about
    /// the call has to be found by the path of its session. A call for the browser finds a session by that path alone, and
    /// another spelling is refused. One of the wrong type is not refused here: the tool does that itself.
    /// </remarks>
    private static string? SessionAbout(string? tool, JsonNode? arguments)
    {
        var named = WireJson.Text(WireJson.Member(arguments, SessionToolSurface.SessionParameter))
            ?? (tool is SessionToolSurface.Init or SessionToolSurface.Resume or SessionToolSurface.Destroy
                ? WireJson.Text(WireJson.Member(arguments, "directory"))
                : null);

        return SessionToolSurface.IsAuthored(tool) && tool is not SessionToolSurface.PageTool
            ? CanonicalPath.Of(named, PathOrigin.Named, SessionToolSurface.SessionParameter).Canonical ?? named
            : named;
    }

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

    /// <summary>Refuses a call to a session that this caller drives: first in the session's record, then to the caller.</summary>
    private async Task RecordAndRefuseAsync(LiveSession live, CallInHand call, string tool, string? why, string refusal)
    {
        await RefusedAsync(live, tool, why, refusal).ConfigureAwait(false);
        await RefuseAsync(live, call, refusal).ConfigureAwait(false);
    }

    /// <summary>Refuses a call to a session that is not open here. In the shared log, because no session's log is open for it.</summary>
    private async Task RefuseAnUnknownSessionAsync(CallInHand call, string tool, string session)
    {
        var (refusal, canBeResumed) = await SessionManager.ExplainUnknownSessionAsync(tool, session).ConfigureAwait(false);

        ProxyLog.UnknownSession(_logger, tool, session, canBeResumed);
        await RefuseAsync(call, refusal).ConfigureAwait(false);
    }

    private static Task RefuseAsync(CallInHand call, string text) =>
        call.AnswerAsync(CallAnswer.Text(text, isError: true));

    // About a session this caller drives: with the reminder while its window is up.
    private Task RefuseAsync(LiveSession live, CallInHand call, string text) =>
        call.AnswerAsync(CallAnswer.Text(text, isError: true, WindowOf(live)));

    /// <summary>Asks whether a session's window is up when the answer goes out, which may be long after the call.</summary>
    private Func<CallerConnection, bool> WindowOf(LiveSession live) =>
        _ => _sessions.Find(live.Location.FullPath) is { WindowIsVisible: true };
}
