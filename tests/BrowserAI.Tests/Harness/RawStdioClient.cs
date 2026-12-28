// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A hand-written JSON-RPC client over raw stdio: newline-delimited frames onto
/// a child's stdin, correlation by <c>id</c>, and no protocol type from the
/// product or the SDK anywhere between an assertion and the bytes.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is mandatory and not a nicety, and the reason is structural.</b>
/// BrowserAI replaces <i>both</i> of the SDK's stdio transports. With both ends
/// replaced, a test that drives BrowserAI through an <c>McpClient</c> is testing
/// the code under test using the code under test: a symmetric bug -- the same
/// escaping assumption made on the way out and on the way in, the same framing
/// mistake made twice -- passes green, and every layer above it inherits the
/// blind spot. The oracle has to share no code with the product.
/// </para>
/// <para>
/// <b>What "shares no code" means here, precisely.</b> No <c>ModelContextProtocol</c>
/// type and no <c>BrowserAI.Protocol</c> type is on the path: the frames are
/// built with <see cref="JsonNode"/> and read with <see cref="JsonDocument"/>,
/// which is the framework. <see cref="JobLauncher"/> <i>is</i> product code and
/// is used deliberately, because it is process creation and not protocol: a
/// test that leaks a browser is a defect, <c>Process.Start</c> cannot put a
/// child in a job at creation, and the alternative is a safety net with a
/// measured hole in it.
/// </para>
/// <para>
/// The five properties this exists to carry, each answering a failure that has
/// happened somewhere: newline-delimited frames written straight onto the
/// child's stdin; correlation by <c>id</c> with notifications skipped, because
/// the naive "the next line is the answer" version works locally and hangs under
/// load; stderr drained and attached to <b>every</b> failure message, because a
/// failure whose child stderr is missing has to be reproduced by hand before it
/// can be read; <c>UTF8Encoding(encoderShouldEmitUTF8Identifier: false)</c> on
/// all three streams, since a harness that emits a BOM fails the product for the
/// harness's defect; and an explicit working directory, since an unset one
/// passes <see langword="null"/> to <c>CreateProcess</c> and the child silently
/// inherits the test host's.
/// </para>
/// </remarks>
internal sealed class RawStdioClient : IAsyncDisposable
{
    /// <summary>
    /// UTF-8 with no byte-order mark, on all three streams. Declared once here
    /// and not at each stream, so the three cannot drift apart.
    /// </summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly JobObject _job;
    private readonly LaunchedProcess _process;
    private readonly LaunchedProcess? _background;
    private readonly StringBuilder _backgroundStandardError = new();
    private readonly Task _backgroundStandardErrorPump;
    private readonly StreamWriter _toChild;
    private readonly StreamReader _fromChild;
    private readonly StringBuilder _standardError = new();
    private readonly Task _standardErrorPump;
    private readonly TimeSpan _perExchange;
    private readonly Stopwatch _sinceStart = Stopwatch.StartNew();

    private int _nextId;
    private int _disposed;

    private RawStdioClient(
        JobObject job,
        LaunchedProcess process,
        TimeSpan perExchange,
        LaunchedProcess? background,
        string? backgroundPipe,
        string? backgroundRecord,
        StringBuilder backgroundStandardError,
        Task backgroundStandardErrorPump)
    {
        _job = job;
        _process = process;
        _background = background;
        BackgroundPipe = backgroundPipe;
        BackgroundRecordPath = backgroundRecord;
        _backgroundStandardError = backgroundStandardError;
        _backgroundStandardErrorPump = backgroundStandardErrorPump;
        _perExchange = perExchange;

        _toChild = new StreamWriter(process.StandardInput, Utf8NoBom) { NewLine = "\n", AutoFlush = false };
        _fromChild = new StreamReader(process.StandardOutput, Utf8NoBom);

        // Started before anything is sent, so a child that writes a fatal line
        // and dies has still been heard.
        _standardErrorPump = Task.Run(PumpStandardErrorAsync, CancellationToken.None);
    }

    /// <summary>The pid of the process this client started.</summary>
    public int ProcessId => _process.Id;

    /// <summary>
    /// The background the harness started beside a published relay, in the same job,
    /// or <see langword="null"/> for any other start.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-08 with the one resident background (S a)</b>: a published
    /// relay holds no session, so an arm that reads what a session's process did reads
    /// it here, and an arm that ends "the server" to see what dies with it ends this.
    /// </remarks>
    public int? BackgroundProcessId => _background?.Id;

    /// <summary>
    /// The pipe of the background the harness started beside a published relay, or
    /// <see langword="null"/> for any other start.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-09</b> for the arms that stop that background the way the
    /// uninstall hook does, through its pipe and never by its pid.
    /// </remarks>
    public string? BackgroundPipe { get; }

    /// <summary>The record of the background the harness started, or <see langword="null"/>.</summary>
    public string? BackgroundRecordPath { get; }

    /// <summary>What this client calls itself in its handshake unless told otherwise.</summary>
    public const string DefaultClientName = "BrowserAI.RawStdioClient";

    /// <summary>The peer's exit code once it has exited, or <see langword="null"/>.</summary>
    public int? ExitCode => _process.HasExited ? _process.TryReadExitCode() : null;

    /// <summary>
    /// Waits for the peer to exit on its own, with its stdin left open -- for the
    /// arms where something other than end-of-file ends it.
    /// </summary>
    /// <param name="timeout">A hang detector, never a budget.</param>
    /// <returns><see langword="true"/> if it exited within the timeout.</returns>
    public Task<bool> WaitForExitAsync(TimeSpan timeout) => _process.WaitForExitAsync(timeout);

    /// <summary>
    /// Every process the kernel currently reports in this client's job: the
    /// child, and everything it started, however deep.
    /// </summary>
    /// <remarks>
    /// The job is the suite's, created here, so this is also the containment net
    /// that makes a failed assertion unable to leave a browser running.
    /// </remarks>
    public IReadOnlyList<int> JobProcessIds() => _job.ProcessIds();

    /// <summary>
    /// Why this client refuses to start the published binary with these arguments,
    /// or <see langword="null"/> when it starts it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>A start of the one executable with no mode argument is a person's
    /// start</b>, and a person's start opens BrowserAI's page with the shell, in
    /// whatever browser the person at this machine uses. On 2026-10-08 at 15:47:57Z
    /// exactly that happened: the gate on <c>f68ae4cf</c> ran
    /// <c>ProtocolSplitTests</c>' new-opening arm, whose call site still passed the
    /// empty argument list the two-file build's server took, and the start became a
    /// coordinator over the default data root and put the page on his screen. The
    /// arm then waited its whole 30-minute exchange bound for an answer a person's
    /// start never writes.
    /// </para>
    /// <para>
    /// <b>So this client, which only ever speaks MCP over stdio, refuses every start
    /// of the published binary that names no mode serving stdio</b>
    /// (<see cref="Program.ServesStdio"/>), before anything is started. The rule is
    /// keyed to the published path alone: every other executable this client starts
    /// is a probe or a stand-in and has no person's start.
    /// </para>
    /// </remarks>
    /// <param name="command">The executable's path.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>The sentence, or <see langword="null"/>.</returns>
    public static string? RefusalFor(string command, IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(arguments);

        if (!string.Equals(Path.GetFullPath(command), Path.GetFullPath(PublishedSlice.Executable), StringComparison.OrdinalIgnoreCase)
            || Program.ServesStdio(arguments))
        {
            return null;
        }

        return $"RawStdioClient speaks MCP over stdio, and the published BrowserAI.exe serves stdio only under {Program.McpArgument} or {Program.SweepArgument}. "
            + $"Started with [{string.Join(' ', arguments)}] it is a person's start, which opens BrowserAI's page with the shell on the screen of whoever is at this machine, so nothing was started. "
            + "Pass PublishedSlice.Mcp.";
    }

    /// <summary>Starts a process and prepares to speak JSON-RPC to it.</summary>
    /// <param name="command">The executable's absolute path.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="workingDirectory">Its working directory. Explicit, never inherited.</param>
    /// <param name="environment">Its complete environment block.</param>
    /// <param name="perExchange">
    /// The hang detector for <b>one</b> exchange. Defaults to
    /// <see cref="TestDefaults.BrowserHang"/>.
    /// </param>
    /// <returns>The client. Dispose it to close the job and stop everything in it.</returns>
    /// <exception cref="InvalidOperationException">
    /// The command is the published <c>BrowserAI.exe</c> and the arguments name no
    /// mode that serves stdio (<see cref="RefusalFor"/>), or it is an AI app whose environment
    /// leaves a folder of the person's where it is
    /// (<see cref="HarnessVariables.RefuseUnlessEverythingIsMoved"/>). Nothing is started.
    /// </exception>
    public static async Task<RawStdioClient> StartAsync(
        string command,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        TimeSpan? perExchange = null)
    {
        if (RefusalFor(command, arguments) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        HarnessVariables.RefuseUnlessEverythingIsMoved(command, environment);

        var job = JobObject.CreateKillOnClose();
        LaunchedProcess? background = null;
        var backgroundError = new StringBuilder();
        var backgroundPump = Task.CompletedTask;

        try
        {
            string? record = null;
            string? pipe = null;
            var relayArguments = arguments;

            // A published relay holds no session and starts nothing: the background
            // does, and the harness starts one for it, in the same job, on a pipe of
            // its own (D11 a).
            if (PublishedBackground.IsAPublishedRelay(command, arguments))
            {
                pipe = PublishedBackground.NewPipeName();

                (background, backgroundPump) = await PublishedBackground.StartAsync(job, workingDirectory, environment, pipe, arguments, backgroundError);
                record = PublishedBackground.RecordFor(environment, arguments, pipe);
                relayArguments = [.. arguments, BrowserAI.Coordination.BackgroundPipe.PipeArgument, pipe];
            }

            var process = await JobLauncher.Start(job, command, relayArguments, workingDirectory, environment);

            return new RawStdioClient(job, process, perExchange ?? TestDefaults.BrowserHang, background, pipe, record, backgroundError, backgroundPump);
        }
        catch
        {
            job.Dispose();
            background?.Dispose();
            throw;
        }
    }

    /// <summary>Performs the <c>initialize</c> handshake and returns its result.</summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>IT ASKS FOR THE TOOL LIST, BECAUSE EVERY REAL CLIENT DOES, and since
    /// Q261 that is the difference between an ordinary connection and one whose
    /// list came from a server that has gone.</b> BrowserAI refuses the first
    /// <c>tools/call</c> that precedes any <c>tools/list</c>, once -- so without
    /// this every arm that drives a published server would meet that refusal on
    /// its own first call and be testing Q261 instead of itself. Measured:
    /// <b>22</b> arms went red on the first gate run after the refusal landed, all
    /// of them here and none of them in the in-process layer, which had already
    /// been given the same line.
    /// </para>
    /// <para>
    /// <b>The answer is deliberately not required to succeed.</b> The question the
    /// flag asks is whether the client ASKED, and some arms here point a client at
    /// a peer that is about to die or that answers nothing useful -- so the list
    /// goes out through <see cref="EnvelopeAsync"/> and whatever comes back is
    /// discarded. A handshake that failed because a peer would not list would be a
    /// rig defect wearing a product's name.
    /// </para>
    /// </remarks>
    /// <param name="protocolVersion">The revision to offer.</param>
    /// <param name="listsTools">
    /// Whether to ask for the tool list, which is what a real client does.
    /// <see langword="false"/> reproduces a connection whose list predates the
    /// server, for the arms that are about exactly that.
    /// </param>
    /// <param name="clientInfo">
    /// What to call itself, for the arms about what a server records of its
    /// client. Defaults to this client's own name and version, which are
    /// deliberately not any real client's, and no title.
    /// </param>
    /// <returns>The <c>result</c> object of the <c>initialize</c> response.</returns>
    public async Task<JsonObject> InitializeAsync(string protocolVersion, bool listsTools = true, JsonObject? clientInfo = null)
    {
        var response = await RoundTripAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = clientInfo ?? new JsonObject { ["name"] = DefaultClientName, ["version"] = "1" },
        }).ConfigureAwait(false);

        await NotifyAsync("notifications/initialized").ConfigureAwait(false);

        if (listsTools)
        {
            _ = await EnvelopeAsync("tools/list", new JsonObject()).ConfigureAwait(false);
        }

        return response;
    }

    /// <summary>Sends a request and returns its <c>result</c>.</summary>
    /// <param name="method">The JSON-RPC method.</param>
    /// <param name="parameters">Its parameters, or <see langword="null"/> for none.</param>
    /// <returns>The response's <c>result</c> object.</returns>
    /// <exception cref="InvalidOperationException">The peer answered with an error or closed its stdout.</exception>
    public async Task<JsonObject> RoundTripAsync(string method, JsonNode? parameters = null)
    {
        var envelope = await EnvelopeAsync(method, parameters).ConfigureAwait(false);

        if (envelope["error"] is { } error)
        {
            throw await FailureAsync($"'{method}' returned a JSON-RPC error: {error.ToJsonString()}").ConfigureAwait(false);
        }

        return envelope["result"]?.AsObject()
            ?? throw await FailureAsync($"'{method}' returned neither a result nor an error.").ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a request and returns the whole response envelope, so a test can
    /// assert on a JSON-RPC <c>error</c> without it being thrown.
    /// </summary>
    /// <remarks>
    /// <b>A tool call that answers <c>still_running</c> is followed to its own result</b>, the way
    /// that answer asks a client to, since 2026-12-28: a real browser on a busy machine can take
    /// longer than the 45 seconds a call is answered in, and an arm asks about the result. The
    /// first full run after that bound arrived was red on it, at a refusal that had to look at
    /// every session of a machine whose memory was nearly full. What the bound itself does is
    /// <c>SlowCallTests</c>' subject, which does not use this client.
    /// </remarks>
    /// <param name="method">The JSON-RPC method.</param>
    /// <param name="parameters">Its parameters, or <see langword="null"/> for none.</param>
    /// <returns>The response envelope.</returns>
    public async Task<JsonObject> EnvelopeAsync(string method, JsonNode? parameters = null)
    {
        var id = Interlocked.Increment(ref _nextId);

        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };

        if (parameters is not null)
        {
            request["params"] = parameters;
        }

        // ⚠️ ONE DEADLINE PER EXCHANGE, armed here and not in the
        // constructor.
        //
        // Corrected 2026-08-18 (previously a single CancellationTokenSource armed
        // in the constructor with a three-minute whole-conversation budget, and
        // documented as deliberate). It was the same defect RawPipeClient was
        // corrected for a day earlier: a budget covering everything since Start()
        // cannot distinguish "this peer has stopped answering" from "this
        // conversation has a lot of exchanges in it", and it fires on the latter
        // while naming the former. Worse, it was numerically equal to -- and
        // therefore always won against -- Playwright's own three-minute launch
        // timeout, so upstream's diagnosis was replaced by ours in exactly the
        // case upstream had something to say. Measured 2026-08-17: a Firefox
        // launch reported at 3m00s with the peer still running and its stderr
        // empty.
        //
        // Per exchange is the STRONGER hang detector, not the weaker one. A peer
        // that has genuinely stopped sends nothing, so the deadline still fires;
        // a peer that has DIED closes its stdout, and the read below returns null
        // immediately with the exit code and the stderr attached, which is the
        // event-driven half and needs no clock at all.
        using var deadline = new CancellationTokenSource(_perExchange);

        try
        {
            var envelope = await ExchangeAsync(method, request, id, deadline.Token).ConfigureAwait(false);

            while (method is "tools/call" && StillRunningUnder(envelope) is { } call)
            {
                var next = Interlocked.Increment(ref _nextId);

                envelope = await ExchangeAsync(
                    method,
                    new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = next,
                        ["method"] = method,
                        ["params"] = new JsonObject
                        {
                            ["name"] = SessionToolSurface.WaitForResult,
                            ["arguments"] = new JsonObject { [SessionToolSurface.CallParameter] = call },
                        },
                    },
                    next,
                    deadline.Token).ConfigureAwait(false);
            }

            return envelope;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            // ⚠️ Rethrown with the peer's stderr attached, because the raw
            // cancellation carries nothing at all -- no method, no elapsed time
            // and, worst, none of the child's stderr, which is the one place a
            // browser that failed to come up says so. Every other failure on this
            // path already went through FailureAsync; this one was the hole.
            throw new TimeoutException(
                await DiagnosticsAsync(
                    $"'{method}' (id {id.ToString(CultureInfo.InvariantCulture)}) went unanswered for {_perExchange.TotalMinutes:F0} minutes, {_sinceStart.Elapsed.TotalSeconds:F1} s after the peer was started. "
                    + "That is a hang detector with more than a hundred times the cost of a cold browser launch in it, so a busy machine cannot reach it: the peer is alive and has stopped answering.")
                    .ConfigureAwait(false));
        }
    }

    /// <summary>The value a <c>still_running</c> answer's result is fetched under.</summary>
    /// <param name="envelope">The answer to a tool call.</param>
    /// <returns>The value, or <see langword="null"/> for any other answer.</returns>
    private static string? StillRunningUnder(JsonObject envelope)
    {
        if (envelope["result"]?["content"] is not JsonArray { Count: 1 } content
            || (string?)content[0]?["text"] is not { } text
            || !text.StartsWith($$"""{"status":"{{StillRunningText.Status}}",""", StringComparison.Ordinal))
        {
            return null;
        }

        return (string?)JsonNode.Parse(text)?[SessionToolSurface.CallParameter];
    }

    private async Task<JsonObject> ExchangeAsync(string method, JsonObject request, int id, CancellationToken cancellationToken)
    {
        await SendAsync(request, cancellationToken).ConfigureAwait(false);

        while (true)
        {
            var line = await _fromChild.ReadLineAsync(cancellationToken).ConfigureAwait(false)
                ?? throw await FailureAsync($"The peer closed its stdout before answering '{method}' (id {id.ToString(CultureInfo.InvariantCulture)}).").ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            JsonObject envelope;

            try
            {
                envelope = JsonNode.Parse(line)?.AsObject()
                    ?? throw new JsonException("the frame parsed as JSON null");
            }
            catch (JsonException ex)
            {
                throw await FailureAsync($"The peer sent a frame that is not a JSON object: {ex.Message}. Frame: {Trim(line)}").ConfigureAwait(false);
            }

            // Correlation, not "the next line". A notification, a log message or
            // an answer to an earlier request all arrive on this stream, and a
            // client that assumes otherwise passes on a quiet machine.
            if (envelope["id"] is not { } received || (int?)received != id)
            {
                continue;
            }

            return envelope;
        }
    }

    /// <summary>Sends a notification, which has no reply.</summary>
    /// <param name="method">The JSON-RPC method.</param>
    /// <returns>A task that completes once the frame is on the wire.</returns>
    public async Task NotifyAsync(string method)
    {
        using var deadline = new CancellationTokenSource(_perExchange);

        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method }, deadline.Token).ConfigureAwait(false);
    }

    /// <summary>Everything the peer has written to stderr so far.</summary>
    /// <remarks>
    /// ⚠️ <b>"So far" is literal, and an assertion must not use this.</b> The
    /// pump is a thread-pool work item; at <c>SuiteParallelism.Unbounded</c> on a
    /// small machine it can be descheduled for seconds, so this returns a
    /// snapshot of a stream that is still arriving. Use
    /// <see cref="DrainedStandardErrorAsync"/> for anything that will be asserted
    /// on. This one is for a failure message written while the peer is still
    /// alive, where waiting for end-of-file would wait for ever.
    /// </remarks>
    /// <returns>The captured stderr.</returns>
    public string StandardErrorSoFar()
    {
        lock (_standardError)
        {
            return _standardError.ToString();
        }
    }

    /// <summary>
    /// Everything the peer wrote to stderr, once the pipe has reached
    /// end-of-file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-08-18, and it is a CI-only failure that no local run
    /// could produce.</b> <c>SliceRun</c> asserted on
    /// <see cref="StandardErrorSoFar"/> and
    /// <c>ProtocolSplitTests.TheChildNegotiatesItsCeilingAndTheProductRecordsWhichVersionThatWas</c>
    /// went red on the runner with the record it wanted missing -- along with
    /// <i>every</i> record after a certain point, session-lock acquisitions
    /// included, which is what proves it was a truncated read and not an
    /// absent log line. The product had written it; the pump had not been
    /// scheduled to read it. On a developer's machine the pool has cores to spare
    /// and the snapshot is always complete, so the assertion looked sound for as
    /// long as it only ever ran there.
    /// </para>
    /// <para>
    /// <b>Bounded, and it says so when the bound is reached.</b> End-of-file
    /// arrives when the last holder of the write end exits -- the peer, and any
    /// grandchild that inherited it -- so a caller must have stopped those first.
    /// If it has not, the capture is returned anyway with a line saying it is
    /// incomplete, because a silently short capture is exactly the defect this
    /// method exists to remove and reproducing it inside the fix would be absurd.
    /// </para>
    /// </remarks>
    /// <returns>The captured stderr, complete unless the returned text says otherwise.</returns>
    public async Task<string> DrainedStandardErrorAsync()
    {
        var complete = true;

        try
        {
            await _standardErrorPump.WaitAsync(TestDefaults.InProcessHang).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            complete = false;
        }

        var captured = StandardErrorSoFar();

        return complete
            ? captured
            : captured
                + Environment.NewLine
                + $"<INCOMPLETE CAPTURE: the stderr pipe had not reached end-of-file after {TestDefaults.InProcessHang.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)}s, so something is still holding its write end and records may be missing from the text above.>";
    }

    /// <summary>
    /// Everything the background the harness started beside a published relay wrote
    /// to stderr, once that pipe has reached end-of-file.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-09</b>: a session's records are the background's since S a,
    /// and the relay's stderr carries none of them. <b>End-of-file needs the background
    /// gone</b>, so a caller disposes this client first, which closes the job; until
    /// then the capture is returned with a line saying it is incomplete, as
    /// <see cref="DrainedStandardErrorAsync"/> does.
    /// </remarks>
    /// <returns>The captured stderr, complete unless the returned text says otherwise.</returns>
    public async Task<string> DrainedBackgroundStandardErrorAsync()
    {
        var complete = true;

        try
        {
            await _backgroundStandardErrorPump.WaitAsync(TestDefaults.InProcessHang).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            complete = false;
        }

        string captured;

        lock (_backgroundStandardError)
        {
            captured = _backgroundStandardError.ToString();
        }

        return complete
            ? captured
            : captured
                + Environment.NewLine
                + $"<INCOMPLETE CAPTURE: the background's stderr had not reached end-of-file after {TestDefaults.InProcessHang.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)}s.>";
    }

    /// <summary>
    /// Closes the peer's stdin and waits for it to exit on its own.
    /// </summary>
    /// <param name="timeout">How long to wait.</param>
    /// <returns><see langword="true"/> if it exited within the timeout.</returns>
    public async Task<bool> CloseAndWaitForExitAsync(TimeSpan timeout)
    {
        _toChild.Close();
        return await _process.WaitForExitAsync(timeout).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // The job first. Closing its last handle is what stops the peer and
        // everything it started, without a tree walk and without a name match,
        // and it happens even if an assertion threw halfway through a test.
        _job.Dispose();

        try
        {
            // The job closed above kills the peer, which closes the pipe, which
            // ends the pump -- so this normally returns at once. The bound is a
            // hang detector on a teardown path and nothing asserts on it. The
            // background's pump likewise, since the same job ends it.
            await _standardErrorPump.WaitAsync(TestDefaults.InProcessHang).ConfigureAwait(false);
            await _backgroundStandardErrorPump.WaitAsync(TestDefaults.InProcessHang).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A stderr reader that will not finish must not turn a teardown into a hang.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        // After the pump, which reads through its own reader over the same
        // stream: disposing these first would close the pipe under it.
        _toChild.Dispose();
        _fromChild.Dispose();
        _process.Dispose();
        _background?.Dispose();

        // The background's record, which the job's close left saying it crashed: the
        // suite's backgrounds share the data root with whatever else uses it, and a
        // record per arm would pile up there.
        if (BackgroundRecordPath is not null)
        {
            try
            {
                File.Delete(BackgroundRecordPath);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Left for the next run: a stale record names a pid that is gone.
            }
        }
    }

    private static string Trim(string line) => line.Length <= 400 ? line : line[..400] + "...";

    private async Task SendAsync(JsonNode message, CancellationToken cancellationToken)
    {
        await _toChild.WriteLineAsync(message.ToJsonString().AsMemory(), cancellationToken).ConfigureAwait(false);
        await _toChild.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the exception for any failure, with the peer's stderr attached.
    /// </summary>
    private async Task<InvalidOperationException> FailureAsync(string message) =>
        new(await DiagnosticsAsync(message).ConfigureAwait(false));

    /// <summary>
    /// A failure message with the peer's exit code and stderr attached.
    /// </summary>
    /// <remarks>
    /// <b>Separated from <see cref="FailureAsync"/> so a timeout can carry the
    /// same evidence under a different exception type.</b> A deadline expiring is
    /// a <see cref="TimeoutException"/> and not an
    /// <see cref="InvalidOperationException"/>, and before this split it carried
    /// no evidence at all because it never reached this code.
    /// </remarks>
    /// <param name="message">What went wrong.</param>
    /// <returns>The message, with the peer's own account of itself.</returns>
    private async Task<string> DiagnosticsAsync(string message)
    {
        // ⚠️ The event, not a settle. The interesting stderr is written as the
        // peer dies, which is the same instant a read returns null -- so the
        // thing to wait for is "the pump has seen EOF", which is precisely "every
        // line the peer wrote has been captured".
        //
        // Corrected 2026-08-18 (previously `await Task.Delay(250)`). A quarter of
        // a second is a guess at how long a pipe takes to drain, and on a starved
        // machine it is the wrong guess in the direction that loses evidence.
        // Conditional on the peer having exited because a peer that is still
        // alive is holding stderr open, and there is then nothing to wait for.
        if (_process.HasExited)
        {
            try
            {
                await _standardErrorPump.WaitAsync(TestDefaults.InProcessHang).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Reported below as whatever was captured so far. A diagnostic
                // that cannot itself complete must not replace the failure.
            }
        }

        var exitCode = _process.HasExited
            ? _process.TryReadExitCode()?.ToString(CultureInfo.InvariantCulture) ?? "<unreadable>"
            : "<still running>";

        return $"{message}{Environment.NewLine}--- peer exit code: {exitCode} ---{Environment.NewLine}--- peer stderr ---{Environment.NewLine}{StandardErrorSoFar()}";
    }

    private async Task PumpStandardErrorAsync()
    {
        try
        {
            using var reader = new StreamReader(_process.StandardError, Utf8NoBom);

            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                lock (_standardError)
                {
                    _ = _standardError.AppendLine(line);
                }
            }
        }
#pragma warning disable CA1031 // The pipe closing under a read in flight is how this loop normally ends.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
