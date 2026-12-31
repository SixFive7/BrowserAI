// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrowserAI.Tests.Harness;

/// <summary>What a <c>tools/call</c> to one tool does.</summary>
internal sealed record FakeToolBehaviour
{
    /// <summary>The literal JSON of the response's <c>result</c>.</summary>
    /// <remarks>
    /// A string and not a typed object: the double serialises nothing, so a difference that reaches
    /// the caller was made by the proxy.
    /// </remarks>
    public string? RawResult { get; init; }

    /// <summary>
    /// The literal JSON of the response's <c>result</c>, made from the call's own <c>arguments</c>,
    /// in place of <see cref="RawResult"/>. This is for a tool whose answer depends on the calls
    /// before it, such as <c>browser_tabs</c>.
    /// </summary>
    public Func<JsonNode?, string>? RawResultFor { get; init; }

    /// <summary>
    /// The literal members that follow the response's <c>id</c>, in place of <see cref="RawResult"/> and
    /// <see cref="ErrorCode"/>. This is for a frame that carries both <c>result</c> and <c>error</c>.
    /// </summary>
    public string? RawMembers { get; init; }

    /// <summary>The whole line, made from the request's <c>id</c> as JSON, in place of every other answer.</summary>
    public Func<string, string>? RawLineFor { get; init; }

    /// <summary>A JSON-RPC error code to answer with, in place of a result.</summary>
    public int? ErrorCode { get; init; }

    public string ErrorMessage { get; init; } = "The fake child was told to fail this call.";

    public string? RawErrorData { get; init; }

    /// <summary>
    /// How long to wait before answering. The child reads nothing in that time. A call that stays
    /// open while the child goes on reading needs <see cref="HoldUntil"/>.
    /// </summary>
    public TimeSpan Delay { get; init; }

    /// <summary>The clock that <see cref="Delay"/> is counted on, for a test that says itself when it is over.</summary>
    public TimeProvider DelayClock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Holds the call open while the child goes on reading. A test of a cancellation needs this: a
    /// child that waits inside its own dispatch never reads the <c>notifications/cancelled</c>.
    /// </summary>
    public Task? HoldUntil { get; init; }

    /// <summary>As <see cref="HoldUntil"/>, for a wait that begins with the call: it is asked for at each call.</summary>
    public Func<Task>? HoldFor { get; init; }

    /// <summary>
    /// How many <c>notifications/progress</c> to send before answering, with the caller's own
    /// <c>progressToken</c>.
    /// </summary>
    public int ProgressUpdates { get; init; }

    /// <summary>Closes stdout without answering, as a child that dies during a call does.</summary>
    public bool DieWithoutAnswering { get; init; }

    /// <summary>
    /// Breaks the connection in place of an answer: the next read at the other end throws this. After
    /// <see cref="DieWithoutAnswering"/> that read finds the end of the stream.
    /// </summary>
    public IOException? BreaksTheConnectionWith { get; init; }

    /// <summary>
    /// Writes this many bytes to the file that the call's <c>filename</c> argument names, as
    /// upstream writes an artifact.
    /// </summary>
    /// <remarks>
    /// A test then can check that the file is at the path the result names. The path alone could be
    /// made up by the proxy.
    /// </remarks>
    public int? WritesArtifactBytes { get; init; }

    /// <summary>
    /// Writes these bytes, for a test about which bytes came back. The zeros of
    /// <see cref="WritesArtifactBytes"/> would not show a proxy that returned an empty buffer of
    /// its own.
    /// </summary>
    public byte[]? WritesArtifactContent { get; init; }

    /// <summary>
    /// Keeps the artifact open with <see cref="FileShare.None"/> while it answers, as a virus
    /// scanner or a backup does: the file is there and has a length, and cannot be read. The handle
    /// is let go when the child stops.
    /// </summary>
    public bool HoldsArtifactOpen { get; init; }
}

/// <summary>
/// A scripted stand-in for <c>@playwright/mcp</c> in this process: a fixed <c>tools/list</c>, and
/// <c>tools/call</c> results, errors, delays and deaths as a test sets them.
/// </summary>
/// <remarks>
/// <para>
/// It never uses the SDK. Every response is a literal string that this class writes, so a
/// difference at the caller was made by the proxy. A double on <c>McpServer</c> would escape its
/// output through the same kind of encoder as the product, and could hide the product's mistake.
/// </para>
/// <para>
/// It answers <c>server/discover</c> with <c>-32601</c>, as the real child does. It has to answer
/// something: a child that says nothing costs the client its whole
/// <see cref="TestDefaults.DiscoverProbeTimeout"/> at every connect.
/// </para>
/// <para>
/// Asked for a protocol revision above <see cref="TestDefaults.ChildProtocolCeiling"/> it answers
/// with the ceiling, and otherwise with the revision it was asked for. It never refuses one, as the
/// real child does not.
/// </para>
/// </remarks>
internal sealed class FakePlaywrightChild : IAsyncDisposable
{
    /// <summary>
    /// The default <c>tools/list</c> result, which is this double's own. The real list is
    /// <c>upstream/snapshots/tools-list.json</c>, and a rig that needs it sets it as
    /// <see cref="ToolsListResult"/> and as the list the binary answers with.
    /// </summary>
    internal const string DefaultToolsList =
        """{"tools":[{"name":"browser_navigate","description":"Navigate to a URL","inputSchema":{"type":"object","properties":{"url":{"type":"string"}},"required":["url"]}},{"name":"browser_snapshot","description":"Capture an accessibility snapshot","inputSchema":{"type":"object","properties":{}}}]}""";

    private readonly PipeDuplex _link;
    private readonly FrameChannel _channel;
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<string> _methods = [];
    private readonly List<string> _tools = [];
    private readonly ConcurrentBag<Task> _held = [];

    /// <summary>
    /// Artifacts that are still held open for <see cref="FakeToolBehaviour.HoldsArtifactOpen"/>.
    /// The disposal lets go of them, so that the scratch folder can be removed.
    /// </summary>
    private readonly ConcurrentBag<FileStream> _heldFiles = [];

    private Task _loop = Task.CompletedTask;
    private int _disposed;
    private int _browserIsOpen;

    public FakePlaywrightChild(PipeDuplex link)
    {
        ArgumentNullException.ThrowIfNull(link);

        _link = link;
        _channel = new FrameChannel(link.ServerReads, link.ServerWrites);
    }

    /// <summary>What <c>tools/list</c> returns, as literal JSON.</summary>
    public string ToolsListResult { get; set; } = DefaultToolsList;

    /// <summary>
    /// When set, <c>tools/list</c> answers with a JSON-RPC error with this message, in place of
    /// <see cref="ToolsListResult"/>.
    /// </summary>
    public string? ToolsListError { get; set; }

    /// <summary>Holds the answer to <c>tools/list</c> back while the child goes on reading, as a browser server that hangs after its handshake.</summary>
    public Task? HoldToolsListUntil { get; set; }

    /// <summary>
    /// What a relative <c>filename</c> resolves against: the real child's working directory.
    /// </summary>
    /// <remarks>
    /// BrowserAI passes the caller's own string on, and upstream resolves it against its working
    /// directory. Without this the double would write into the test host's current directory.
    /// </remarks>
    public string? WorkingDirectory { get; set; }

    /// <summary>The highest protocol revision this child negotiates.</summary>
    public string ProtocolCeiling { get; set; } = TestDefaults.ChildProtocolCeiling;

    /// <summary>
    /// Whether <c>server/discover</c> is answered at all. When it is not, a test gets the stall of
    /// the client's probe.
    /// </summary>
    public bool AnswersDiscover { get; set; } = true;

    public ConcurrentDictionary<string, FakeToolBehaviour> Tools { get; } = new(StringComparer.Ordinal);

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
    /// Every tool this child was asked to call, in order, whether or not a test programmed it. An
    /// idle close and a caller's navigation are the same JSON-RPC method, so
    /// <see cref="MethodsReceived"/> cannot tell them apart.
    /// </summary>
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

    /// <summary>Every frame this child received, byte for byte.</summary>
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

    /// <summary>Every frame this child sent, byte for byte.</summary>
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
    /// Whether this double has a browser up. Any tool call starts one, as upstream's does, and an
    /// answered <c>browser_close</c> ends it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rig answers <c>SessionEnvironment.BrowserIsOpen</c> with this, because a double has no
    /// job whose processes can be counted.
    /// </para>
    /// <para>
    /// One difference from upstream: there a <c>browser_close</c> with no browser up starts one
    /// first. The product does not forward such a close, so the double does not copy that.
    /// </para>
    /// </remarks>
    public bool BrowserIsOpen => Volatile.Read(ref _browserIsOpen) is 1;

    /// <summary>
    /// What the question to the double's job ends in, as when Windows will not list its processes, or
    /// <see langword="null"/> for a job that answers.
    /// </summary>
    public Exception? JobQueryFailure { get; set; }

    /// <summary>What the job says of the browser. The session's watch on the browser does not go through it.</summary>
    public bool JobHoldsABrowser() => JobQueryFailure is { } failure ? throw failure : BrowserIsOpen;

    /// <summary>
    /// Whether a tool call starts a browser. A test sets it to <see langword="false"/> for a child
    /// that has only <c>node</c> in it.
    /// </summary>
    public bool CallsOpenABrowser { get; set; } = true;

    /// <summary>Brings the browser up on its own, for a start that takes longer than the call that asked for it takes to arrive.</summary>
    public void BringTheBrowserUp() => Volatile.Write(ref _browserIsOpen, 1);

    /// <summary>
    /// Ends the browser without a call, as a person does who closes the window of a visible
    /// session.
    /// </summary>
    /// <remarks>
    /// A real browser's end can reach BrowserAI through the browser server's answer to a call
    /// before the wait on the process fires. <paramref name="tellTheWatch"/> set to
    /// <see langword="false"/> gives that order, and <see cref="TellTheWatch"/> then tells the
    /// watch later.
    /// </remarks>
    /// <param name="exitCode">
    /// The code the browser ends with: 0 for a window that a person closed, another for a crash or
    /// a kill, and <see langword="null"/> when the watch cannot read one.
    /// </param>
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
    /// Tells the session's watch that the browser ended, with the code <see cref="CloseTheWindow"/>
    /// gave.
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

    private int? _endedWith;

    /// <summary>
    /// The double's half of the session's watch on its browser: <paramref name="ended"/> is called
    /// with the exit code when the browser ends. Disposing the result stops the watch.
    /// </summary>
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

        WhileTheWatchStarts?.Invoke();

        return new Unwatch(this, ended);
    }

    /// <summary>What happens after the watch on the browser has begun and before the session has it in hand.</summary>
    public Action? WhileTheWatchStarts { get; set; }

    /// <summary>Whether a session watches the double's browser.</summary>
    public bool IsWatched
    {
        get
        {
            lock (_watches)
            {
                return _watches.Count is not 0;
            }
        }
    }

    private readonly List<Action<int?>> _watches = [];

    private static int _nextBrowserProcessId = 1_900_000_000;

    /// <summary>
    /// The pid of the double's browser, a number no real process has. A test about what a browser's own
    /// windows say puts the pid of a stand-in process here.
    /// </summary>
    public int BrowserProcessId { get; set; } = Interlocked.Increment(ref _nextBrowserProcessId);

    /// <summary>
    /// The pid that owns the windows of the double's browser, with which the rig's desktop puts this
    /// browser's window in front and no other. It is another one than <see cref="BrowserProcessId"/>, as in
    /// a Firefox.
    /// </summary>
    public int WindowProcessId { get; } = Interlocked.Increment(ref _nextBrowserProcessId);

    private sealed class Unwatch(FakePlaywrightChild child, Action<int?> ended) : IDisposable, BrowserAI.Sessions.IWatchedBrowser
    {
        /// <inheritdoc />
        public int ProcessId => child.BrowserProcessId;

        /// <inheritdoc />
        public bool HasAWindowOf(int processId) => processId == child.WindowProcessId;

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

    public void Start() => _loop = Task.Run(RunAsync, CancellationToken.None);

    /// <summary>Sends a frame that the caller did not ask for.</summary>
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
            // The held calls first: each is a task of this object, and has to be awaited.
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
        // Three '$' because these frames end in two closing braces: a raw literal takes one fewer
        // literal brace in a row than it has '$' signs.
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

    /// <summary>
    /// Answers one frame. It returns <see langword="false"/> once the child has stopped.
    /// </summary>
    private async Task<bool> DispatchAsync(byte[] frame)
    {
        JsonNode? request;

        try
        {
            request = JsonNode.Parse(FrameChannel.TextOf(frame));
        }
        catch (JsonException)
        {
            // A double that dies on a malformed frame would turn a mistake of the product into a
            // hang of the test.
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

        // A notification has no id and gets no answer. It is recorded above, which is what a test
        // of a cancellation reads.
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
                if (HoldToolsListUntil is { } release)
                {
                    HoldOpen(release, () => AnswerToolsListAsync(id));
                    return true;
                }

                await AnswerToolsListAsync(id);
                return true;

            case "tools/call":
                return await CallToolAsync(id, request);

            default:
                await _channel.WriteFrameAsync(Error(id, -32601, $"Method not found: {method}", rawData: null), _stopping.Token);
                return true;
        }
    }

    private Task AnswerToolsListAsync(string id) =>
        _channel.WriteFrameAsync(
            ToolsListError is { } failure ? Error(id, -32603, failure, rawData: null) : Result(id, ToolsListResult),
            _stopping.Token);

    /// <summary>Answers later, outside the read loop, so that the child still reads what arrives while the call is open.</summary>
    private void HoldOpen(Task until, Func<Task> answer) =>
        _held.Add(Task.Run(async () =>
        {
            try
            {
                await until.WaitAsync(_stopping.Token);
                await answer();
            }
#pragma warning disable CA1031 // A held call that is never released ends with the child, which is the ordinary path here.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }));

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

        if ((behaviour.HoldFor?.Invoke() ?? behaviour.HoldUntil) is { } held)
        {
            HoldOpen(held, () => AnswerAsync(id, request, behaviour));
            return true;
        }

        if (behaviour.Delay > TimeSpan.Zero)
        {
            await Task.Delay(behaviour.Delay, behaviour.DelayClock, _stopping.Token);
        }

        return await AnswerAsync(id, request, behaviour);
    }

    private async Task<bool> AnswerAsync(string id, JsonNode? request, FakeToolBehaviour behaviour)
    {
        if (behaviour.DieWithoutAnswering)
        {
            // No error frame: stdout ends during the call, as it does when a node child is killed.
            _channel.CloseOutput();
            return false;
        }

        if (behaviour.BreaksTheConnectionWith is { } failure)
        {
            await _link.BreakWhatTheClientReadsAsync(failure);
            return false;
        }

        // With the caller's own token, so that a test can see a relay that changes it.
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
            // Resolved against this child's own working directory and written before the answer,
            // both as upstream does.
            var artifact = WorkingDirectory is { Length: > 0 } workspace
                ? Path.GetFullPath(Path.Combine(workspace, named))
                : named;

            _ = Directory.CreateDirectory(Path.GetDirectoryName(artifact)!);

            await File.WriteAllBytesAsync(artifact, artifactContent, _stopping.Token);

            if (behaviour.HoldsArtifactOpen)
            {
                // Opened after the write and before the answer, so that BrowserAI finds a file that
                // is there, has a length and cannot be read.
                _heldFiles.Add(new FileStream(artifact, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous));
            }
        }

        var frame = behaviour.RawLineFor is { } line ? line(id)
            : behaviour.RawMembers is { } members ? $$"""{"jsonrpc":"2.0","id":{{id}},{{members}}}"""
            : behaviour.ErrorCode is { } code ? Error(id, code, behaviour.ErrorMessage, behaviour.RawErrorData)
            : Result(id, behaviour.RawResultFor?.Invoke(request?["params"]?["arguments"]) ?? behaviour.RawResult ?? """{"content":[{"type":"text","text":"ok"}]}""");

        // The browser is down before a close is answered, as upstream does it, and it ends cleanly.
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

    private const string ClosingTool = "browser_close";

    /// <summary>
    /// The capabilities this double advertises: those of the real child, byte for byte, which
    /// <c>UpstreamSnapshotTests.TheDoubleAdvertisesWhatTheRealChildDoes</c> checks.
    /// </summary>
    /// <remarks>
    /// A double that could do more than the real child would test a path that never happens. The
    /// real child says <c>listChanged</c> because a page can add its own WebMCP tools to the
    /// child's list. BrowserAI does not pass that on, because it answers <c>tools/list</c> from the
    /// list in its binary.
    /// </remarks>
    private const string RealChildCapabilities = """{"tools":{"listChanged":true}}""";

    private string Initialize(JsonNode? request)
    {
        var requested = request?["params"]?["protocolVersion"]?.GetValue<string>() ?? ProtocolCeiling;

        // The revisions are ISO dates, so the ordinal order is the order in time.
        var negotiated = string.CompareOrdinal(requested, ProtocolCeiling) > 0 ? ProtocolCeiling : requested;

        return $$$"""{"protocolVersion":{{{JsonSerializer.Serialize(negotiated)}}},"capabilities":{{{RealChildCapabilities}}},"serverInfo":{"name":"fake-playwright-mcp","version":"0.0.0-fake"}}""";
    }

    internal static string AdvertisedCapabilities => RealChildCapabilities;
}
