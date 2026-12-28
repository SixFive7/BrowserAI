// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What a <c>tools/call</c> against one tool does. Every field is a way for the
/// double to misbehave on purpose.
/// </summary>
internal sealed record FakeToolBehaviour
{
    /// <summary>
    /// The literal JSON spliced in as the response's <c>result</c>, byte for
    /// byte.
    /// </summary>
    /// <remarks>
    /// A string and not a typed object, and that is the point: the double
    /// never serialises through a contract, so anything that arrives at the
    /// caller differently is attributable to the proxy and not to the
    /// double's writer.
    /// </remarks>
    public string? RawResult { get; init; }

    /// <summary>
    /// The literal JSON of the response's <c>result</c>, made from the call's own
    /// <c>arguments</c> when the call arrives, in place of <see cref="RawResult"/>.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-13 with the maintainer's 161</b>, for a tool whose answer depends on
    /// what was called before it: upstream's <c>browser_tabs</c> answers every action with
    /// the tab list as that action left it, and the resume that starts a Firefox session's
    /// browser lists, selects and closes. Still a string, so what reaches the caller is still
    /// attributable to the proxy and not to a serialiser of the double's.
    /// </remarks>
    public Func<JsonNode?, string>? RawResultFor { get; init; }

    /// <summary>A JSON-RPC error code to answer with instead of a result.</summary>
    public int? ErrorCode { get; init; }

    /// <summary>The message that accompanies <see cref="ErrorCode"/>.</summary>
    public string ErrorMessage { get; init; } = "The fake child was told to fail this call.";

    /// <summary>Literal JSON for the error's <c>data</c> member, if any.</summary>
    public string? RawErrorData { get; init; }

    /// <summary>How long to wait before answering.</summary>
    /// <remarks>
    /// This one blocks the child's read loop, which is what several ordering
    /// assertions rely on. A call that has to stay open <i>while the child keeps
    /// listening</i> -- the shape a cancellation test needs -- uses
    /// <see cref="HoldUntil"/> instead.
    /// </remarks>
    public TimeSpan Delay { get; init; }

    /// <summary>
    /// Holds the call open without blocking the read loop, so the child can
    /// still hear what arrives while it is working.
    /// </summary>
    /// <remarks>
    /// <b>Without this a cancellation test cannot exist.</b> A child parked
    /// inside its own dispatch cannot read the
    /// <c>notifications/cancelled</c> that the test is trying to prove reaches
    /// it, so the assertion would be about the double and not about the
    /// proxy.
    /// </remarks>
    public Task? HoldUntil { get; init; }

    /// <summary>
    /// How many <c>notifications/progress</c> to send before answering, echoing
    /// the caller's own <c>progressToken</c>.
    /// </summary>
    public int ProgressUpdates { get; init; }

    /// <summary>
    /// Closes stdout without answering, which is what a child that dies
    /// mid-call looks like from the outside.
    /// </summary>
    public bool DieWithoutAnswering { get; init; }

    /// <summary>
    /// Writes this many bytes to the absolute path the call's <c>filename</c>
    /// argument names, the way upstream writes an artifact.
    /// </summary>
    /// <remarks>
    /// <b>The file has to actually appear for the routing assertions to be worth
    /// anything.</b> "The result carries the absolute path" is satisfied by a
    /// proxy that invented one; "the file is at the absolute path the result
    /// carries" is not, and it is the claim §F needs.
    /// </remarks>
    public int? WritesArtifactBytes { get; init; }

    /// <summary>
    /// Writes these exact bytes instead, for an assertion about <i>which</i>
    /// bytes came back.
    /// </summary>
    /// <remarks>
    /// <see cref="WritesArtifactBytes"/> writes zeros, which is enough for "the
    /// file is there and is this big" and not enough for "the image block is the
    /// file". A run of zeros base64-encodes to a run of <c>A</c>s, so a proxy
    /// that inlined a buffer it had allocated itself and not one it read off
    /// disk would pass.
    /// </remarks>
    public byte[]? WritesArtifactContent { get; init; }

    /// <summary>
    /// Keeps the artifact open with <see cref="FileShare.None"/> while it
    /// answers, which is what a scanner or a backup agent looks like from the
    /// proxy's side.
    /// </summary>
    /// <remarks>
    /// The file exists and its length is readable -- that much is metadata -- but
    /// its contents are not, which is the one arm of the inline-image path that
    /// cannot be reached by any argument the caller controls. The handle is
    /// released when the child stops.
    /// </remarks>
    public bool HoldsArtifactOpen { get; init; }
}

/// <summary>
/// A scriptable in-process stand-in for <c>@playwright/mcp</c>: canned
/// <c>tools/list</c>, programmable <c>tools/call</c> results, injectable
/// errors, delays, oversized payloads, unknown content types and mid-call
/// death.
/// </summary>
/// <remarks>
/// <para>
/// <b>It never uses the SDK, and that is the load-bearing property.</b> Every
/// response is a literal string this class writes onto the wire, so a
/// difference observed at the caller is a difference the proxy introduced --
/// not one a second serialiser happened to make. A double built on
/// <c>McpServer</c> would re-escape its own output through the same encoder the
/// product replaced, and the passthrough tests it exists to support would be
/// asserting agreement between two copies of the same bug.
/// </para>
/// <para>
/// <b>It answers <c>server/discover</c> with <c>-32601</c>.</b> Two things are
/// going on and only one of them is the code. What matters is that it
/// <i>answers at all</i>: a peer that drops the unknown method costs the client
/// its whole <see cref="TestDefaults.DiscoverProbeTimeout"/> on every connect,
/// and the 2026-08-15 spike burned 30 s per rig on exactly that with no error
/// anywhere. Which code to answer with is then a fidelity question, and
/// <c>-32601</c> is the one measured from the real child on 2026-08-16.
/// BrowserAI's own end answers <c>-32602</c> -- per-request metadata missing --
/// because the SDK implements <c>2026-07-28</c> and the child does not. A
/// double of the child that answered <c>-32602</c> would be doubling the proxy.
/// </para>
/// <para>
/// <b>It caps, it does not reject.</b> Handed a revision above
/// <see cref="TestDefaults.ChildProtocolCeiling"/> it returns the ceiling;
/// handed one below, it echoes what it was given. That is what the real child
/// was measured doing from both directions, and it is why a mis-negotiation
/// produces nothing to catch on the wire.
/// </para>
/// </remarks>
internal sealed class FakePlaywrightChild : IAsyncDisposable
{
    /// <summary>
    /// The canned <c>tools/list</c> result. <b>This is the double's payload,
    /// not a schema the product declares</b> -- the scope rule that forbids
    /// hand-written tool schemas is about what BrowserAI ships, and what
    /// BrowserAI ships comes from the child's own <c>tools/list</c>, taken at build
    /// time from the same pinned payload and checked against the live child at run
    /// time. The real surface lives in <c>upstream-snapshots/tools-list.json</c>,
    /// and a rig that needs it hands it in as the list the binary answers with.
    /// <i>Corrected 2026-10-08 (previously "comes from the child at runtime ... a
    /// test that needs it can point <see cref="ToolsListResult"/> there").</i>
    /// </summary>
    internal const string DefaultToolsList =
        """{"tools":[{"name":"browser_navigate","description":"Navigate to a URL","inputSchema":{"type":"object","properties":{"url":{"type":"string"}},"required":["url"]}},{"name":"browser_snapshot","description":"Capture an accessibility snapshot","inputSchema":{"type":"object","properties":{}}}]}""";

    private readonly FrameChannel _channel;
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<string> _methods = [];
    private readonly List<string> _tools = [];
    private readonly ConcurrentBag<Task> _held = [];

    /// <summary>
    /// Artifacts this child is still holding open, for
    /// <see cref="FakeToolBehaviour.HoldsArtifactOpen"/>. Released at teardown,
    /// so a test that used it cannot leave a locked file behind for the scratch
    /// sweep to trip over.
    /// </summary>
    private readonly ConcurrentBag<FileStream> _heldFiles = [];

    private Task _loop = Task.CompletedTask;
    private int _disposed;
    private int _browserIsOpen;

    /// <summary>Wires the double onto one hop's server end.</summary>
    /// <param name="link">The hop whose server end this child occupies.</param>
    public FakePlaywrightChild(PipeDuplex link)
    {
        ArgumentNullException.ThrowIfNull(link);

        _channel = new FrameChannel(link.ServerReads, link.ServerWrites);
    }

    /// <summary>What <c>tools/list</c> returns, as literal JSON.</summary>
    public string ToolsListResult { get; set; } = DefaultToolsList;

    /// <summary>
    /// When set, <c>tools/list</c> answers with a JSON-RPC error carrying this message
    /// in place of <see cref="ToolsListResult"/>: a browser server that does not answer
    /// the list BrowserAI asks for right after its handshake.
    /// </summary>
    public string? ToolsListError { get; set; }

    /// <summary>
    /// What a relative <c>filename</c> argument resolves against, which is the
    /// real child's own working directory.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Added 2026-08-26 with the passthrough, and it is fidelity and
    /// not convenience.</b> Until then BrowserAI rewrote every <c>filename</c>
    /// to an absolute path before the child saw it, so this double could write
    /// straight to the argument it was handed. Nothing rewrites one now: the
    /// caller's own string reaches the child, and upstream resolves it with
    /// <c>path.resolve(workspace, fileName)</c> where <c>workspace</c> is
    /// <c>options.cwd</c>. A double that resolved it against the test host's
    /// current directory would write outside the session and would be doubling
    /// nothing.
    /// </remarks>
    public string? WorkingDirectory { get; set; }

    /// <summary>The highest revision this child will negotiate.</summary>
    public string ProtocolCeiling { get; set; } = TestDefaults.ChildProtocolCeiling;

    /// <summary>
    /// Whether <c>server/discover</c> is answered at all. Setting it false is
    /// how a test reproduces the probe stall instead of merely describing it.
    /// </summary>
    public bool AnswersDiscover { get; set; } = true;

    /// <summary>What each named tool does when it is called.</summary>
    public ConcurrentDictionary<string, FakeToolBehaviour> Tools { get; } = new(StringComparer.Ordinal);

    /// <summary>Every method this child has been asked for, in order.</summary>
    public IReadOnlyList<string> MethodsReceived
    {
        get
        {
            lock (_methods)
            {
                return [.. _methods];
            }
        }
    }

    /// <summary>
    /// Every tool this child has been asked to call, in order, whether or not it
    /// knew what to do with it.
    /// </summary>
    /// <remarks>
    /// <b>Recorded separately from <see cref="MethodsReceived"/> because the
    /// browser-idle timer's whole observable behaviour is a <i>tool name</i>.</b>
    /// Every idle close and every caller navigation is the same JSON-RPC method,
    /// so a test counting methods cannot tell them apart.
    /// </remarks>
    public IReadOnlyList<string> ToolCallsReceived
    {
        get
        {
            lock (_tools)
            {
                return [.. _tools];
            }
        }
    }

    /// <summary>Every frame this child received, exactly as it arrived.</summary>
    public IReadOnlyList<byte[]> FramesReceived
    {
        get
        {
            lock (_channel.Received)
            {
                return [.. _channel.Received];
            }
        }
    }

    /// <summary>Every frame this child sent, exactly as it went out.</summary>
    public IReadOnlyList<byte[]> FramesSent
    {
        get
        {
            lock (_channel.Sent)
            {
                return [.. _channel.Sent];
            }
        }
    }

    /// <summary>Whether the read loop has ended.</summary>
    public bool HasStopped => _loop.IsCompleted;

    /// <summary>
    /// Whether this double has a browser up, by upstream's rule: any tool call
    /// brings one up, and an answered <c>browser_close</c> takes it down.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What the rig answers <c>SessionEnvironment.BrowserIsOpen</c> with</b>,
    /// added 2026-10-03 when that question started deciding four things: whether
    /// the idle close does anything, whether a resume applies its settings,
    /// whether a caller's close is forwarded and whether a shutdown asks the
    /// browser to close. A double has no job to count, so without this every one
    /// of those arms would read <i>no browser</i> and be unreachable in the rig.
    /// </para>
    /// <para>
    /// <b>The rule is upstream's, measured 2026-10-03</b>: it creates the browser
    /// before it dispatches any tool call, <c>browser_close</c> included -- which
    /// is why a close with no browser up starts one. The double does not copy
    /// that last part: a close with nothing up leaves nothing up here, because the
    /// product no longer forwards one.
    /// </para>
    /// </remarks>
    public bool BrowserIsOpen => Volatile.Read(ref _browserIsOpen) is 1;

    /// <summary>
    /// Whether a tool call brings a browser up. True, as upstream's does; false
    /// for the arm about a child with only <c>node</c> in it.
    /// </summary>
    public bool CallsOpenABrowser { get; set; } = true;

    /// <summary>
    /// Takes the browser down with no call, the way a person closing a headed
    /// session's window does.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-03 for Q366 b</b>: a headed session whose client went is kept
    /// until its window closes, and the session host notices that by asking whether
    /// a browser is up. No tool call says the window closed, so the double needs a
    /// way to stop being up that is not one.
    /// <para>
    /// <b>And it tells the session's watch, since 2026-10-04 (8 b)</b>, with the exit
    /// code a real browser leaves: 0 for a window a person closed, which is the
    /// default, and the code an arm passes for a crash or a kill.
    /// </para>
    /// <para>
    /// <b>And it may leave the watch untold, since 2026-10-12 (the maintainer's 94)</b>:
    /// a real browser's end can reach BrowserAI in the browser server's answer to a call
    /// before the wait on the process fires, and <paramref name="tellTheWatch"/> set to
    /// <see langword="false"/> is that order. <see cref="TellTheWatch"/> tells it later.
    /// </para>
    /// </remarks>
    /// <param name="exitCode">The code the browser ends with, or <see langword="null"/> when the watch cannot read one.</param>
    /// <param name="tellTheWatch">Whether the session's watch hears it now.</param>
    public void CloseTheWindow(int? exitCode = 0, bool tellTheWatch = true)
    {
        lock (_watches)
        {
            _endedWith = exitCode;
        }

        Volatile.Write(ref _browserIsOpen, 0);

        if (tellTheWatch)
        {
            TellTheWatch();
        }
    }

    /// <summary>
    /// Tells the session's watch that the browser ended, with the code
    /// <see cref="CloseTheWindow"/> ended it with.
    /// </summary>
    public void TellTheWatch()
    {
        Action<int?>[] watching;
        int? exitCode;

        lock (_watches)
        {
            watching = [.. _watches];
            _watches.Clear();
            exitCode = _endedWith;
        }

        foreach (var ended in watching)
        {
            ended(exitCode);
        }
    }

    /// <summary>The code the browser last ended with; guarded by <see cref="_watches"/>.</summary>
    private int? _endedWith;

    /// <summary>
    /// The double's half of the session's watch on its browser: called with the exit
    /// code once <see cref="CloseTheWindow"/> takes the browser down.
    /// </summary>
    /// <param name="ended">The session's callback.</param>
    /// <returns>A handle that stops the watch.</returns>
    public IDisposable? WatchTheBrowser(Action<int?> ended)
    {
        ArgumentNullException.ThrowIfNull(ended);

        if (!BrowserIsOpen)
        {
            return null;
        }

        lock (_watches)
        {
            _watches.Add(ended);
        }

        return new Unwatch(this, ended);
    }

    private readonly List<Action<int?>> _watches = [];

    /// <summary>The next pid a double's browser is given.</summary>
    private static int _nextBrowserProcessId = 1_900_000_000;

    /// <summary>
    /// The pid the double's browser answers to, for the visible-input check: a number
    /// no real process has, so the rig's desktop can put this browser's window in front
    /// and nothing else's. Added 2026-10-08 with F4. An arm about what the browser's own windows
    /// say puts the pid of a stand-in here (2026-12-28).
    /// </summary>
    public int BrowserProcessId { get; set; } = Interlocked.Increment(ref _nextBrowserProcessId);

    private sealed class Unwatch(FakePlaywrightChild child, Action<int?> ended) : IDisposable, BrowserAI.Sessions.IWatchedBrowser
    {
        /// <inheritdoc />
        public int ProcessId => child.BrowserProcessId;

        /// <inheritdoc />
        public bool HasEnded(out int? exitCode)
        {
            lock (child._watches)
            {
                exitCode = child.BrowserIsOpen ? null : child._endedWith;
            }

            return !child.BrowserIsOpen;
        }

        public void Dispose()
        {
            lock (child._watches)
            {
                _ = child._watches.Remove(ended);
            }
        }
    }

    /// <summary>Starts serving.</summary>
    public void Start() => _loop = Task.Run(RunAsync, CancellationToken.None);

    /// <summary>Pushes a frame the caller did not ask for.</summary>
    /// <param name="frame">The literal JSON to send.</param>
    /// <returns>A task that completes once the frame is on the wire.</returns>
    public Task SendRawAsync(string frame) => _channel.WriteFrameAsync(frame, _stopping.Token);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        await _stopping.CancelAsync();
        _channel.CloseOutput();

        try
        {
            // Held calls first: each is a task this object started, and a task
            // nobody waits for is a task whose exception nobody sees.
            await Task.WhenAll(_held).WaitAsync(TestDefaults.InProcessHang);
        }
#pragma warning disable CA1031 // A held call ending because the child stopped is the ordinary path.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        try
        {
            await _loop.WaitAsync(TestDefaults.InProcessHang);
        }
#pragma warning disable CA1031 // The loop's stream closing under a read in flight is how it normally ends.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        foreach (var file in _heldFiles)
        {
            file.Dispose();
        }

        _channel.Dispose();
        _stopping.Dispose();
    }

    private static string IdOf(JsonNode? request) =>
        request?["id"]?.ToJsonString() ?? "null";

    private static string? ToolNameOf(JsonNode? request) =>
        request?["params"]?["name"]?.GetValue<string>();

    private static string Error(string id, int code, string message, string? rawData)
    {
        // A raw interpolated literal allows one fewer consecutive literal
        // closing brace than it has leading '$' characters, and these frames end
        // in two. Hence three and not two, and {{{ }}} for every hole.
        var data = rawData is null ? "" : $$$""","data":{{{rawData}}}""";

        return $$$"""{"jsonrpc":"2.0","id":{{{id}}},"error":{"code":{{{code.ToString(CultureInfo.InvariantCulture)}}},"message":{{{JsonSerializer.Serialize(message)}}}{{{data}}}}}""";
    }

    private static string Result(string id, string rawResult) =>
        $$"""{"jsonrpc":"2.0","id":{{id}},"result":{{rawResult}}}""";

    private async Task RunAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            byte[]? frame;

            try
            {
                frame = await _channel.ReadFrameAsync(_stopping.Token);
            }
#pragma warning disable CA1031 // Cancellation and a closed pipe are both ordinary ends to this loop.
            catch (Exception)
#pragma warning restore CA1031
            {
                return;
            }

            if (frame is null)
            {
                return;
            }

            if (!await DispatchAsync(frame))
            {
                return;
            }
        }
    }

    /// <summary>Answers one frame. Returns false once the child has stopped.</summary>
    private async Task<bool> DispatchAsync(byte[] frame)
    {
        JsonNode? request;

        try
        {
            request = JsonNode.Parse(FrameChannel.TextOf(frame));
        }
        catch (JsonException)
        {
            // A double that dies on a malformed frame turns a product defect
            // into a harness hang, which is the harder failure to read.
            return true;
        }

        var method = request?["method"]?.GetValue<string>();

        if (method is null)
        {
            return true;
        }

        lock (_methods)
        {
            _methods.Add(method);
        }

        // A notification has no id and gets no answer, which includes
        // notifications/initialized and notifications/cancelled. Both are
        // recorded above, which is what step 9's cancellation relay asserts on.
        if (request?["id"] is null)
        {
            return true;
        }

        var id = IdOf(request);

        switch (method)
        {
            case "initialize":
                await _channel.WriteFrameAsync(Result(id, Initialize(request)), _stopping.Token);
                return true;

            case "server/discover":
                if (!AnswersDiscover)
                {
                    return true;
                }

                await _channel.WriteFrameAsync(Error(id, -32601, "Method not found", rawData: null), _stopping.Token);
                return true;

            case "ping":
                await _channel.WriteFrameAsync(Result(id, "{}"), _stopping.Token);
                return true;

            case "tools/list":
                await _channel.WriteFrameAsync(
                    ToolsListError is { } failure ? Error(id, -32603, failure, rawData: null) : Result(id, ToolsListResult),
                    _stopping.Token);
                return true;

            case "tools/call":
                return await CallToolAsync(id, request);

            default:
                await _channel.WriteFrameAsync(Error(id, -32601, $"Method not found: {method}", rawData: null), _stopping.Token);
                return true;
        }
    }

    private static string? ProgressTokenOf(JsonNode? request) =>
        request?["params"]?["_meta"]?["progressToken"]?.ToJsonString();

    private async Task<bool> CallToolAsync(string id, JsonNode? request)
    {
        var toolName = ToolNameOf(request);

        lock (_tools)
        {
            _tools.Add(toolName ?? "<none>");
        }

        if (CallsOpenABrowser && !string.Equals(toolName, ClosingTool, StringComparison.Ordinal))
        {
            Volatile.Write(ref _browserIsOpen, 1);
        }

        if (toolName is null || !Tools.TryGetValue(toolName, out var behaviour))
        {
            await _channel.WriteFrameAsync(
                Error(id, -32602, $"Unknown tool: {toolName ?? "<none>"}. The fake child answers only tools a test programmed.", rawData: null),
                _stopping.Token);

            return true;
        }

        if (behaviour.HoldUntil is { } held)
        {
            // Off the read loop deliberately: the child stays able to hear
            // whatever arrives while the call is open.
            _held.Add(Task.Run(async () =>
            {
                try
                {
                    await held.WaitAsync(_stopping.Token);
                    _ = await AnswerAsync(id, request, behaviour);
                }
#pragma warning disable CA1031 // A held call that is never released ends with the child, which is the ordinary path here.
                catch (Exception)
#pragma warning restore CA1031
                {
                }
            }));

            return true;
        }

        if (behaviour.Delay > TimeSpan.Zero)
        {
            await Task.Delay(behaviour.Delay, _stopping.Token);
        }

        return await AnswerAsync(id, request, behaviour);
    }

    private async Task<bool> AnswerAsync(string id, JsonNode? request, FakeToolBehaviour behaviour)
    {
        if (behaviour.DieWithoutAnswering)
        {
            // Not an error frame and not a close-then-answer: stdout simply
            // ends mid-call, which is what a killed node child looks like from
            // the parent's side.
            _channel.CloseOutput();
            return false;
        }

        // Echoing the caller's own token instead of inventing one: a relay that
        // rewrote it would still look right in a test that only counted
        // notifications.
        if (behaviour.ProgressUpdates > 0 && ProgressTokenOf(request) is { } token)
        {
            for (var step = 1; step <= behaviour.ProgressUpdates; step++)
            {
                await _channel.WriteFrameAsync(
                    $$$"""{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":{{{token}}},"progress":{{{step.ToString(CultureInfo.InvariantCulture)}}},"total":{{{behaviour.ProgressUpdates.ToString(CultureInfo.InvariantCulture)}}}}}""",
                    _stopping.Token);
            }
        }

        var artifactContent = behaviour.WritesArtifactContent
            ?? (behaviour.WritesArtifactBytes is { } size ? new byte[size] : null);

        if (artifactContent is not null
            && request?["params"]?["arguments"]?["filename"]?.GetValue<string>() is { } named)
        {
            // ⚠️ Resolved against this child's own working directory, which is
            // what upstream's `workspaceFile` does and what BrowserAI no longer
            // does for it. Written before the answer, which is the order
            // upstream writes in.
            var artifact = WorkingDirectory is { Length: > 0 } workspace
                ? Path.GetFullPath(Path.Combine(workspace, named))
                : named;

            _ = Directory.CreateDirectory(Path.GetDirectoryName(artifact)!);

            await File.WriteAllBytesAsync(artifact, artifactContent, _stopping.Token);

            if (behaviour.HoldsArtifactOpen)
            {
                // Opened AFTER the write and before the answer, so the router
                // meets a file that exists, has a length, and cannot be read.
                _heldFiles.Add(new FileStream(artifact, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous));
            }
        }

        var frame = behaviour.ErrorCode is { } code
            ? Error(id, code, behaviour.ErrorMessage, behaviour.RawErrorData)
            : Result(id, behaviour.RawResultFor?.Invoke(request?["params"]?["arguments"]) ?? behaviour.RawResult ?? """{"content":[{"type":"text","text":"ok"}]}""");

        // A close takes the browser down before it answers, as upstream's does, and
        // the browser exits cleanly.
        if (string.Equals(ToolNameOf(request), ClosingTool, StringComparison.Ordinal))
        {
            lock (_watches)
            {
                _endedWith = 0;
            }

            Volatile.Write(ref _browserIsOpen, 0);
        }

        await _channel.WriteFrameAsync(frame, _stopping.Token);
        return true;
    }

    /// <summary>Upstream's own close, spelled as upstream spells it.</summary>
    private const string ClosingTool = "browser_close";

    /// <summary>
    /// The capability set this double advertises, which is the real child's,
    /// byte for byte.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Corrected 2026-09-21 (previously <c>{"tools":{}}</c>), and
    /// <c>listChanged</c> is back for a reason the 2026-08-18 note did not
    /// anticipate.</b> <c>@playwright/mcp</c> <b>0.0.82</b> really does advertise
    /// <c>{"tools":{"listChanged":true}}</c>, because its tool list genuinely
    /// changes now: the child appends the current page's own WebMCP tools to
    /// <c>tools/list</c> and notifies when that set moves. This is the double
    /// tracking the thing it doubles, which is the rule below applied and
    /// not relaxed -- the snapshot is the source and
    /// <c>UpstreamSnapshotTests.TheDoubleAdvertisesWhatTheRealChildDoes</c> is
    /// what moved first.
    /// </para>
    /// <para>
    /// ⚠️ <b>BrowserAI does NOT forward it, and that is correct and not an
    /// omission.</b> BrowserAI answers <c>tools/list</c> from the run's own
    /// child, which never navigates and so has no page to collect from, so
    /// BrowserAI's own list does not change and it advertises
    /// <c>{"tools":{}}</c> to its caller. Measured end to end 2026-09-21: 78
    /// tools before a page registered two WebMCP tools and 78 after. See
    /// <c>internals/kb/playwright/tools-and-artifacts.md</c>, <i>A page can add tools to
    /// the child's tools/list</i>.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-18 (previously
    /// <c>{"tools":{"listChanged":true},"logging":{}}</c>).</b> The double was
    /// more capable than the thing it doubles: the committed
    /// <c>upstream-snapshots/tools-list.json</c> recorded
    /// <c>@playwright/mcp</c> 0.0.79 advertising exactly <c>{"tools":{}}</c> -- no
    /// <c>listChanged</c>, no <c>logging</c>. A test passing against capability
    /// behaviour that cannot occur in production is worse than no test: it reads
    /// as coverage of a branch nothing will ever take, and a proxy that one day
    /// branches on <c>listChanged</c> would have been green here and wrong on
    /// the wire. <b>That day is here and the double moved with it</b>, which is
    /// the same rule producing the opposite value.
    /// </para>
    /// </remarks>
    private const string RealChildCapabilities = """{"tools":{"listChanged":true}}""";

    private string Initialize(JsonNode? request)
    {
        var requested = request?["params"]?["protocolVersion"]?.GetValue<string>() ?? ProtocolCeiling;

        // Caps or echoes, never rejects. The revisions are ISO dates, so an
        // ordinal comparison is a chronological one.
        var negotiated = string.CompareOrdinal(requested, ProtocolCeiling) > 0 ? ProtocolCeiling : requested;

        return $$$"""{"protocolVersion":{{{JsonSerializer.Serialize(negotiated)}}},"capabilities":{{{RealChildCapabilities}}},"serverInfo":{"name":"fake-playwright-mcp","version":"0.0.0-fake"}}""";
    }

    /// <summary>What this double advertises on <c>initialize</c>, for the test that pins it.</summary>
    internal static string AdvertisedCapabilities => RealChildCapabilities;
}
