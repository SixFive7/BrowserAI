// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A hand-written JSON-RPC client over a child's stdio. It uses no protocol type of the
/// product or the SDK: BrowserAI replaces both of the SDK's stdio transports, so a test
/// through an <c>McpClient</c> would pass when the same mistake is made on both ends.
/// </summary>
/// <remarks>
/// <see cref="JobLauncher"/> is the product's and is used on purpose: it creates the child
/// inside a job, which <c>Process.Start</c> cannot, so a failed test leaves no browser
/// behind. Answers are matched by <c>id</c>, and the peer's stderr is part of every failure.
/// </remarks>
internal sealed class RawStdioClient : IAsyncDisposable
{
    /// <summary>UTF-8 without a byte-order mark, for all three streams: a mark would fail the product for the harness's mistake.</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly JobObject _job;
    private readonly LaunchedProcess _process;
    private readonly IReadOnlyList<string> _arguments;
    private readonly LaunchedProcess? _background;
    private readonly StringBuilder _backgroundStandardError = new();
    private readonly Task _backgroundStandardErrorPump;
    private readonly StreamWriter _toChild;
    private readonly StreamReader _fromChild;
    private readonly StringBuilder _standardError = new();
    private readonly Task _standardErrorPump;
    private readonly TimeSpan _perExchange;
    private readonly TimeSpan _perCall;
    private readonly TimeProvider _clock;
    private readonly ConcurrentQueue<JsonObject> _stillRunning = [];
    private readonly Stopwatch _sinceStart = Stopwatch.StartNew();

    private int _nextId;
    private int _disposed;

    private RawStdioClient(
        JobObject job,
        LaunchedProcess process,
        IReadOnlyList<string> arguments,
        TimeSpan perExchange,
        TimeSpan perCall,
        TimeProvider clock,
        LaunchedProcess? background,
        string? backgroundPipe,
        string? backgroundRecord,
        StringBuilder backgroundStandardError,
        Task backgroundStandardErrorPump)
    {
        _job = job;
        _process = process;
        _arguments = arguments;
        _background = background;
        BackgroundPipe = backgroundPipe;
        BackgroundRecordPath = backgroundRecord;
        _backgroundStandardError = backgroundStandardError;
        _backgroundStandardErrorPump = backgroundStandardErrorPump;
        _perExchange = perExchange;
        _perCall = perCall;
        _clock = clock;

        _toChild = new StreamWriter(process.StandardInput, Utf8NoBom) { NewLine = "\n", AutoFlush = false };
        _fromChild = new StreamReader(process.StandardOutput, Utf8NoBom);

        // Started before anything is sent, so a child that writes one line and dies is heard.
        _standardErrorPump = Task.Run(PumpStandardErrorAsync, CancellationToken.None);
    }

    public int ProcessId => _process.Id;

    /// <summary>
    /// The background the harness started beside a published relay, or <see langword="null"/>
    /// for any other start. The relay holds no session; this process does.
    /// </summary>
    public int? BackgroundProcessId => _background?.Id;

    /// <summary>That background's pipe, or <see langword="null"/>.</summary>
    public string? BackgroundPipe { get; }

    /// <summary>That background's record, or <see langword="null"/>.</summary>
    public string? BackgroundRecordPath { get; }

    /// <summary>
    /// Every answer so far that said that a call still runs, in the order they came. This client fetches the
    /// result itself, so a test that asks what a call says meanwhile reads it here.
    /// </summary>
    public IReadOnlyCollection<JsonObject> StillRunningAnswers => _stillRunning;

    /// <summary>What this client calls itself in its handshake.</summary>
    public const string DefaultClientName = "BrowserAI.RawStdioClient";

    /// <summary>The peer's exit code once it has exited, or <see langword="null"/>.</summary>
    public int? ExitCode => _process.HasExited ? _process.TryReadExitCode() : null;

    /// <summary>Waits for the peer to exit by itself, with its stdin left open.</summary>
    public Task<bool> WaitForExitAsync(TimeSpan timeout) => _process.WaitForExitAsync(timeout);

    /// <summary>Every process in this client's job: the peer and everything it started.</summary>
    public IReadOnlyList<int> JobProcessIds() => _job.ProcessIds();

    /// <summary>
    /// Why this client does not start the published binary with these arguments, or
    /// <see langword="null"/>. A start that names no mode that serves stdio is a person's start:
    /// it opens BrowserAI's page on the screen of whoever uses this machine, and the test then
    /// waits for an answer that never comes.
    /// </summary>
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

    /// <summary>
    /// Why this client does not send a request to a peer that was started with these arguments, or
    /// <see langword="null"/>. Without a data root of its own a BrowserAI uses this PC's browsers. A
    /// reinstall is refused while a session is open, but a session can close just before the call, and
    /// the call then deletes the browser and downloads it again.
    /// </summary>
    public static string? RefusalFor(IReadOnlyList<string> arguments, string method, JsonNode? parameters)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (method is not "tools/call"
            || !string.Equals((string?)parameters?["name"], SessionToolSurface.ReinstallBrowser, StringComparison.Ordinal)
            || StartArguments.ValueOf(arguments, Program.DataRootArgument) is { Length: > 0 })
        {
            return null;
        }

        return $"{SessionToolSurface.ReinstallBrowser} would take away this PC's browser and download it again, so nothing was sent. Start the peer with {Program.DataRootArgument} and a folder of the test's own.";
    }

    /// <summary>
    /// Starts a process to speak JSON-RPC to. Dispose the client to end the process and
    /// everything it started.
    /// </summary>
    /// <param name="command">The program.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="workingDirectory">The folder it starts in.</param>
    /// <param name="environment">Its whole environment.</param>
    /// <param name="perExchange">
    /// The hang detector for one request and its answer, <see cref="TestDefaults.BrowserHang"/> by default.
    /// </param>
    /// <param name="perCall">
    /// How long a call that keeps answering that it still runs is followed, <see cref="TestDefaults.BrowserHang"/>
    /// by default. A call that waits for a download takes as long as the download does.
    /// </param>
    /// <param name="clock">What measures both, for a test of this client. The system's clock by default.</param>
    /// <exception cref="InvalidOperationException">
    /// The start is refused by <see cref="RefusalFor(string, IReadOnlyList{string})"/>, or by
    /// <see cref="AppVariables.RefuseUnlessEverythingIsMoved"/> because the environment of an
    /// AI app still names a folder of the person's. Nothing is started.
    /// </exception>
    public static async Task<RawStdioClient> StartAsync(
        string command,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        TimeSpan? perExchange = null,
        TimeSpan? perCall = null,
        TimeProvider? clock = null)
    {
        if (RefusalFor(command, arguments) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        AppVariables.RefuseUnlessEverythingIsMoved(command, environment);

        var job = JobObject.CreateKillOnClose();
        LaunchedProcess? background = null;
        var backgroundError = new StringBuilder();
        var backgroundPump = Task.CompletedTask;

        try
        {
            string? record = null;
            string? pipe = null;
            var relayArguments = arguments;

            // A published relay starts no background here, so the harness starts one in the same
            // job, on a pipe of its own.
            if (PublishedBackground.IsAPublishedRelay(command, arguments))
            {
                pipe = PublishedBackground.NewPipeName();

                (background, backgroundPump) = await PublishedBackground.StartAsync(job, workingDirectory, environment, pipe, arguments, backgroundError);
                record = PublishedBackground.RecordFor(arguments, pipe);
                relayArguments = [.. arguments, BrowserAI.Background.BackgroundPipe.PipeArgument, pipe];
            }

            var process = await JobLauncher.Start(job, command, relayArguments, workingDirectory, environment);

            return new RawStdioClient(job, process, arguments, perExchange ?? TestDefaults.BrowserHang, perCall ?? TestDefaults.BrowserHang, clock ?? TimeProvider.System, background, pipe, record, backgroundError, backgroundPump);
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
    /// It asks for the tool list too, as a real client does: BrowserAI refuses the first
    /// <c>tools/call</c> of a client that never asked for it. The answer is thrown away, because
    /// some tests speak to a peer that gives none. With <paramref name="listsTools"/> off it acts
    /// as a client whose list is older than the server.
    /// </remarks>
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

    /// <summary>Sends a request and returns its <c>result</c>. An error is thrown.</summary>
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
    /// Sends a request and returns the whole response, an error included. A tool call that
    /// answers <c>still_running</c> is followed to its own result, as that answer asks: a browser
    /// on a busy machine can take longer than a call may, and a test asks about the result.
    /// <c>SlowCallTests</c> covers the bound itself.
    /// </summary>
    /// <exception cref="InvalidOperationException">The request is refused by <see cref="RefusalFor(IReadOnlyList{string}, string, JsonNode?)"/>, and nothing is sent.</exception>
    public async Task<JsonObject> EnvelopeAsync(string method, JsonNode? parameters = null)
    {
        if (RefusalFor(_arguments, method, parameters) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        var began = _clock.GetTimestamp();
        var sent = Stopwatch.StartNew();
        var envelope = await ExchangeAsync(method, parameters).ConfigureAwait(false);

        while (method is "tools/call" && StillRunning.Under(envelope) is { } call)
        {
            _stillRunning.Enqueue(envelope);

            if (_clock.GetElapsedTime(began) > _perCall)
            {
                throw new TimeoutException(
                    await DiagnosticsAsync($"'{method}' still ran {_perCall.TotalMinutes:F0} minutes after it was sent: {envelope.ToJsonString()}").ConfigureAwait(false));
            }

            StillRunning.FollowedAgain((string?)parameters?["name"] ?? method, sent.Elapsed);
            envelope = await ExchangeAsync(method, StillRunning.Fetching(call, parameters)).ConfigureAwait(false);
        }

        return envelope;
    }

    /// <summary>Sends one request and reads until its answer.</summary>
    /// <remarks>
    /// Each has a deadline of its own. One for the whole conversation would end a long one that is healthy, and
    /// could hide Playwright's own launch timeout and what it says. A peer that has died closes its stdout,
    /// which the read sees at once.
    /// </remarks>
    private async Task<JsonObject> ExchangeAsync(string method, JsonNode? parameters)
    {
        var id = Interlocked.Increment(ref _nextId);

        using var deadline = new CancellationTokenSource(_perExchange, _clock);

        try
        {
            await SendAsync(JsonRpc.Request(id, method, parameters), deadline.Token).ConfigureAwait(false);

            return await AnswerToAsync(id, method, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            // A bare cancellation says nothing. The peer's stderr is where a browser that did not
            // come up says so.
            throw new TimeoutException(
                await DiagnosticsAsync(
                    $"'{method}' (id {id.ToString(CultureInfo.InvariantCulture)}) went unanswered for {_perExchange.TotalMinutes:F0} minutes, {_sinceStart.Elapsed.TotalSeconds:F1} s after the peer was started. "
                    + "That is a hang detector with more than a hundred times the cost of a cold browser launch in it, so a busy machine cannot reach it: the peer is alive and has stopped answering.")
                    .ConfigureAwait(false));
        }
    }

    private async Task<JsonObject> AnswerToAsync(int id, string method, CancellationToken cancellationToken)
    {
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

            // A notification or a late answer to an earlier request arrives here too.
            if (envelope["id"] is not { } received || (int?)received != id)
            {
                continue;
            }

            return envelope;
        }
    }

    /// <summary>Sends a notification, which has no reply.</summary>
    public async Task NotifyAsync(string method)
    {
        using var deadline = new CancellationTokenSource(_perExchange, _clock);

        await SendAsync(JsonRpc.Notification(method), deadline.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// What has been read of the peer's stderr so far, for a failure message while it is still
    /// alive. More can be on its way, so an assertion uses
    /// <see cref="DrainedStandardErrorAsync"/>.
    /// </summary>
    public string StandardErrorSoFar()
    {
        lock (_standardError)
        {
            return _standardError.ToString();
        }
    }

    /// <summary>
    /// Everything the peer wrote to stderr. The pipe ends when the peer and every process that
    /// inherited it have exited, so stop those first. When the wait runs out, the text says that
    /// it is incomplete.
    /// </summary>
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
    /// Everything the background beside a published relay wrote to stderr, where a session's
    /// records are. Dispose this client first, which ends the background; otherwise the text says
    /// that it is incomplete.
    /// </summary>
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

    /// <summary>Closes the peer's stdin and answers whether it exited in time.</summary>
    public async Task<bool> CloseAndWaitForExitAsync(TimeSpan timeout)
    {
        var waited = Stopwatch.StartNew();

        _toChild.Close();

        if (await _process.WaitForExitAsync(timeout).ConfigureAwait(false))
        {
            Patience.WaitedFor("the end of a relay whose client closed its line", waited.Elapsed);
            return true;
        }

        _ = Patience.RanOut("the end of a relay whose client closed its line", waited.Elapsed, timeout);
        return false;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // The job first: closing its last handle ends the peer and everything it started.
        _job.Dispose();

        var waited = Stopwatch.StartNew();

        try
        {
            // The job's close ends both pumps, so this returns at once.
            await _standardErrorPump.WaitAsync(TestDefaults.InProcessHang).ConfigureAwait(false);
            await _backgroundStandardErrorPump.WaitAsync(TestDefaults.InProcessHang).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Said and not thrown: it would take the place of the test's own failure.
            _ = Patience.RanOut("the end of the relay's and the background's standard error", waited.Elapsed, TestDefaults.InProcessHang);
        }
#pragma warning disable CA1031 // How a pump of a pipe that was closed under it ends is not the subject.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        // After the pumps, because disposing these closes the pipe under a read.
        _toChild.Dispose();
        _fromChild.Dispose();
        _process.Dispose();
        _background?.Dispose();

        // The job's close leaves a record that says the background crashed. The suite shares the
        // data root, so one for every test would pile up there.
        if (BackgroundRecordPath is not null)
        {
            try
            {
                File.Delete(BackgroundRecordPath);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // It stays, and names a process that is gone.
            }
        }
    }

    private static string Trim(string line) => line.Length <= 400 ? line : line[..400] + "...";

    /// <summary>Writes one frame, unless <see cref="DestroyGuard"/> refuses it.</summary>
    private async Task SendAsync(JsonNode message, CancellationToken cancellationToken)
    {
        var frame = message.ToJsonString();

        DestroyGuard.Check(frame);
        await _toChild.WriteLineAsync(frame.AsMemory(), cancellationToken).ConfigureAwait(false);
        await _toChild.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The exception for a failure, with the peer's stderr.</summary>
    private async Task<InvalidOperationException> FailureAsync(string message) =>
        new(await DiagnosticsAsync(message).ConfigureAwait(false));

    /// <summary>A failure message with the peer's exit code and stderr.</summary>
    private async Task<string> DiagnosticsAsync(string message)
    {
        // The peer writes the interesting lines as it dies, so wait for the end of the pipe. A
        // peer that still lives keeps it open, and there is nothing to wait for.
        if (_process.HasExited)
        {
            try
            {
                await _standardErrorPump.WaitAsync(TestDefaults.InProcessHang).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The message then carries what was read so far.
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
