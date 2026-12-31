// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Relay;

namespace BrowserAI.Tests.Harness;

/// <summary>One frame, without its newline, and the object it parses to.</summary>
internal sealed class WireFrame(byte[] bytes)
{
    /// <summary>The frame exactly as it arrived.</summary>
    public byte[] Bytes { get; } = bytes;

    /// <summary>For a call that a relay passed on: when the relay says it had come, in milliseconds on the clock of the PC's time awake.</summary>
    public long? ArrivedAt { get; init; }

    /// <summary>For a call that a relay passed on: its place among the messages that the relay read from its client.</summary>
    public long? Number { get; init; }

    public JsonObject Json { get; } = JsonNode.Parse(bytes)?.AsObject() ?? throw new InvalidOperationException("The frame is JSON null.");

    public string Text => FrameChannel.TextOf(Bytes);

    public string? Method => Json["method"] is JsonValue method && method.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Its id when that is a string, and the id's JSON text when it is a number.</summary>
    public string? IdText => Json["id"] switch
    {
        JsonValue id when id.TryGetValue<string>(out var text) => text,
        JsonValue id => id.ToJsonString(),
        _ => null,
    };

    public JsonObject? Params => Json["params"] as JsonObject;

    public JsonObject? Result => Json["result"] as JsonObject;

    public JsonObject? Error => Json["error"] as JsonObject;

    public bool IsToolError => Result?["isError"] is JsonValue flag && flag.TryGetValue<bool>(out var set) && set;

    /// <summary>The text of a tool result's blocks, joined.</summary>
    public string ToolText => string.Concat(
        (Result?["content"] as JsonArray ?? [])
            .Select(block => block?["text"] is JsonValue text && text.TryGetValue<string>(out var value) ? value : string.Empty));

    /// <inheritdoc />
    public override string ToString() => Text;
}

/// <summary>The finder the engine looks through. It hands over a background the test offered and explains an absence as the test set it.</summary>
internal sealed class FakeBackgroundFinder : IBackgroundFinder, IDisposable
{
    /// <summary>The task name every absence carries.</summary>
    public const string TaskName = "BrowserAI sign-in relay-tests";

    private readonly Lock _gate = new();
    private readonly List<FakeBackground> _backgrounds = [];
    private readonly List<int?> _explained = [];

    private BackgroundAbsence _absence = new BackgroundAbsence.NotRunning(TaskState.Ready, TaskName, null);
    private int _looks;

    /// <summary>How many of the offered backgrounds the engine has connected to, in the order of the offers.</summary>
    private int _connected;

    private bool _failsToLook;
    private bool _failsToExplain;
    private TaskCompletionSource? _release;
    private TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource? _looksGoOn;
    private TaskCompletionSource _lookWaits = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>What <see cref="ExplainAsync"/> answers.</summary>
    public BackgroundAbsence Absence
    {
        get
        {
            lock (_gate)
            {
                return _absence;
            }
        }

        set
        {
            lock (_gate)
            {
                _absence = value;
            }
        }
    }

    /// <summary>Whether a look throws, as an unforeseen failure of the pipe call does.</summary>
    public bool FailsToLook
    {
        get
        {
            lock (_gate)
            {
                return _failsToLook;
            }
        }

        set
        {
            lock (_gate)
            {
                _failsToLook = value;
            }
        }
    }

    /// <summary>Whether <see cref="ExplainAsync"/> throws, as when the Task Scheduler cannot be read.</summary>
    public bool FailsToExplain
    {
        get
        {
            lock (_gate)
            {
                return _failsToExplain;
            }
        }

        set
        {
            lock (_gate)
            {
                _failsToExplain = value;
            }
        }
    }

    /// <summary>Completes when an explanation waits because of <see cref="HoldExplanations"/>.</summary>
    public Task ExplanationWaiting
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Task;
            }
        }
    }

    /// <summary>How many times the engine has looked for the pipe.</summary>
    public int Looks
    {
        get
        {
            lock (_gate)
            {
                return _looks;
            }
        }
    }

    /// <summary>The last background pid the engine gave each time it asked for an explanation.</summary>
    public IReadOnlyList<int?> Explained
    {
        get
        {
            lock (_gate)
            {
                return [.. _explained];
            }
        }
    }

    /// <summary>
    /// Makes every explanation wait until <see cref="ReleaseExplanations"/> with the answer it
    /// read on entry: a slow finder whose answer is out of date when it comes.
    /// </summary>
    public void HoldExplanations()
    {
        lock (_gate)
        {
            _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Lets every waiting explanation answer, and holds no new ones.</summary>
    public void ReleaseExplanations()
    {
        TaskCompletionSource? release;

        lock (_gate)
        {
            release = _release;
            _release = null;
        }

        _ = release?.TrySetResult();
    }

    /// <summary>Completes when a look for the pipe waits because of <see cref="HoldLooks"/>.</summary>
    public Task LookWaiting
    {
        get
        {
            lock (_gate)
            {
                return _lookWaits.Task;
            }
        }
    }

    /// <summary>Makes every look for the pipe wait until <see cref="ReleaseLooks"/>, as on a PC that does not get round to it.</summary>
    public void HoldLooks()
    {
        lock (_gate)
        {
            _looksGoOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _lookWaits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Lets every waiting look go on, and holds no new ones.</summary>
    public void ReleaseLooks()
    {
        TaskCompletionSource? goOn;

        lock (_gate)
        {
            goOn = _looksGoOn;
            _looksGoOn = null;
        }

        _ = goOn?.TrySetResult();
    }

    /// <summary>Offers a background, which the engine's next look connects to.</summary>
    public FakeBackground Offer()
    {
        var hop = new PipeDuplex("background hop (relay and background)");
        var background = new FakeBackground(hop);

        lock (_gate)
        {
            _backgrounds.Add(background);
        }

        return background;
    }

    /// <inheritdoc />
    public async Task<Stream?> TryConnectAsync(CancellationToken cancellationToken)
    {
        Task? goOn;

        lock (_gate)
        {
            _looks++;

            if (_failsToLook)
            {
                throw new IOException("The suite's finder failed to open the pipe.");
            }

            goOn = _looksGoOn?.Task;

            if (goOn is not null)
            {
                _ = _lookWaits.TrySetResult();
            }
        }

        if (goOn is not null)
        {
            await goOn.WaitAsync(TestDefaults.InProcessHang, cancellationToken);
        }

        lock (_gate)
        {
            return _connected < _backgrounds.Count ? _backgrounds[_connected++].RelaysEnd() : null;
        }
    }

    /// <inheritdoc />
    public async Task<BackgroundAbsence> ExplainAsync(int? lastBackgroundPid)
    {
        BackgroundAbsence answer;
        Task? release;

        lock (_gate)
        {
            _explained.Add(lastBackgroundPid);

            if (_failsToExplain)
            {
                throw new InvalidOperationException("The suite's finder could not read the Task Scheduler.");
            }

            answer = _absence;
            release = _release?.Task;

            if (release is not null)
            {
                _ = _waiting.TrySetResult();
            }
        }

        // Awaited by the engine, as a slow finder is.
        if (release is not null)
        {
            try
            {
                await release.WaitAsync(TestDefaults.InProcessHang);
            }
            catch (TimeoutException failure)
            {
                throw new TimeoutException("Nothing released the suite's held explanation.", failure);
            }
        }

        return answer;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var background in _backgrounds)
            {
                background.Dispose();
            }

            _backgrounds.Clear();
        }
    }
}

/// <summary>The background's end of one connection, driven by the test.</summary>
internal sealed class FakeBackground(PipeDuplex hop) : IDisposable
{
    /// <summary>The pid a background answers the greeting with by default.</summary>
    public const int Pid = 777;

    /// <summary>The gate in what the relay writes to this background: closed, it is a background that has stopped reading.</summary>
    public GatedStream Gate { get; } = new(hop.ClientWrites);

    /// <summary>What the relay wrote, and where the background writes.</summary>
    public FrameChannel Channel { get; } = new(hop.ServerReads, hop.ServerWrites);

    /// <summary>The relay's end of the connection.</summary>
    public DuplexStream RelaysEnd() => new(hop.ClientReads, Gate);

    /// <summary>
    /// Reads the next frame the relay wrote. A call comes as two frames, when it reached the relay and right behind it the
    /// call, and is returned as one: <see cref="WireFrame.ArrivedAt"/> and <see cref="WireFrame.Number"/> have what the first one said.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pipe closed, a call came without its moment, or a moment without its call.</exception>
    public async Task<WireFrame> NextAsync()
    {
        var frame = await readAsync();

        if (frame.Method is "tools/call")
        {
            throw new InvalidOperationException($"The relay passed on a call and did not say when it had come: {frame.Text}");
        }

        if (frame.Method is not "browserai/arrived")
        {
            return frame;
        }

        var call = await readAsync();

        return call.Method is "tools/call"
            && frame.IdText is null
            && frame.Params is { Count: 3 } said
            && JsonNode.DeepEquals(said["requestId"], JsonNode.Parse(call.Text)!["id"])
            && said["at"] is JsonValue at
            && at.TryGetValue(out long moment)
            && said["number"] is JsonValue number
            && number.TryGetValue(out long place)
                ? new WireFrame(call.Bytes) { ArrivedAt = moment, Number = place }
                : throw new InvalidOperationException($"The relay said {frame.Text} and then {call.Text}.");

        async Task<WireFrame> readAsync()
        {
            using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

            return await Channel.ReadFrameAsync(hang.Token) is { } read
                ? new WireFrame(read)
                : throw new InvalidOperationException("The relay closed this background's pipe with no further frame.");
        }
    }

    /// <summary>Whether the next read is the end of the pipe.</summary>
    public async Task<bool> ClosedAsync()
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        return await Channel.ReadFrameAsync(hang.Token) is null;
    }

    /// <summary>Writes one frame as the background.</summary>
    public async Task SendAsync(string json)
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        await Channel.WriteFrameAsync(json, hang.Token);
    }

    /// <summary>
    /// Reads the relay's greeting and does the whole handshake: answers it and the replayed
    /// <c>initialize</c>, and reads <c>notifications/initialized</c>. Returns the greeting.
    /// </summary>
    public async Task<WireFrame> GreetAsync(int pid = Pid)
    {
        var hello = await NextAsync();
        await AnswerGreetingAsync(hello, pid);
        return hello;
    }

    /// <summary>The same for a greeting that has already been read.</summary>
    public async Task AnswerGreetingAsync(WireFrame hello, int pid = Pid)
    {
        ArgumentNullException.ThrowIfNull(hello);

        await SendAsync(Frames.HelloAnswer(hello.IdText!, pid));

        var replay = await NextAsync();
        await SendAsync(Frames.ReplayAnswer(replay.IdText!));

        var initialized = await NextAsync();

        if (initialized.Method is not "notifications/initialized")
        {
            throw new InvalidOperationException($"The relay sent {initialized.Text} where notifications/initialized was due.");
        }
    }

    /// <summary>Closes the background's end, as a background that exits does.</summary>
    public void GoAway() => Channel.CloseOutput();

    /// <inheritdoc />
    public void Dispose()
    {
        Channel.CloseOutput();
        Channel.Dispose();
        Gate.Dispose();
    }
}

/// <summary>
/// The record of the tool list a relay's client was last answered, in memory. Two rigs that
/// stand for one client's relays, one after the other, can share it. The product's file is
/// <see cref="ToolListRecordFile"/>, which <c>ToolListRecordTests</c> covers.
/// </summary>
internal sealed class FakeToolListRecord : IToolListRecord
{
    private readonly Lock _gate = new();
    private ListedToolList? _listed;
    private int _reads;
    private int _writes;
    private bool _failsToRead;
    private bool _failsToWrite;

    public ListedToolList? Listed
    {
        get
        {
            lock (_gate)
            {
                return _listed;
            }
        }

        set
        {
            lock (_gate)
            {
                _listed = value;
            }
        }
    }

    public int Reads
    {
        get
        {
            lock (_gate)
            {
                return _reads;
            }
        }
    }

    /// <summary>How many times the engine wrote it, failed writes included.</summary>
    public int Writes
    {
        get
        {
            lock (_gate)
            {
                return _writes;
            }
        }
    }

    /// <summary>Whether a read fails, in a way no file system names.</summary>
    public bool FailsToRead
    {
        get
        {
            lock (_gate)
            {
                return _failsToRead;
            }
        }

        set
        {
            lock (_gate)
            {
                _failsToRead = value;
            }
        }
    }

    /// <summary>What a read returns in place of the record, for one that takes as long as a test wants.</summary>
    public Task<ListedToolList?>? HeldRead { get; init; }

    /// <summary>What a write waits for, for one that takes as long as a test wants.</summary>
    public Task HeldWrite { get; init; } = Task.CompletedTask;

    /// <summary>Whether a write fails, as on a full disk.</summary>
    public bool FailsToWrite
    {
        get
        {
            lock (_gate)
            {
                return _failsToWrite;
            }
        }

        set
        {
            lock (_gate)
            {
                _failsToWrite = value;
            }
        }
    }

    /// <inheritdoc />
    public Task<ListedToolList?> ReadAsync()
    {
        lock (_gate)
        {
            _reads++;

            if (HeldRead is { } held)
            {
                return held;
            }

            return _failsToRead
                ? Task.FromException<ListedToolList?>(new InvalidOperationException("The suite's record could not be read."))
                : Task.FromResult(_listed);
        }
    }

    /// <inheritdoc />
    public Task WriteAsync(ListedToolList listed)
    {
        lock (_gate)
        {
            _writes++;

            if (_failsToWrite)
            {
                return Task.FromException(new IOException("There is not enough space on the disk."));
            }

            _listed = listed;
            return HeldWrite;
        }
    }
}

/// <summary>
/// One end of a hop as one stream, as a named pipe is. Disposing it ends a read in progress, as
/// closing a pipe handle does, and closes both streams.
/// </summary>
internal sealed class DuplexStream : Stream
{
    private readonly Stream _reads;
    private readonly Stream _writes;
    private readonly CancellationTokenSource _closing = new();
    private readonly CancellationToken _closed;
    private int _disposed;

    public DuplexStream(Stream reads, Stream writes)
    {
        _reads = reads;
        _writes = writes;
        _closed = _closing.Token;
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanWrite => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>The background's end of a hop to its client.</summary>
    public static DuplexStream ServerEndOf(PipeDuplex hop) => new(hop.ServerReads, hop.ServerWrites);

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) is not 0)
        {
            return 0;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed);

        try
        {
            return await _reads.ReadAsync(buffer, linked.Token);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            // Closed under the read: the end of the stream, as with a closed handle.
            return 0;
        }
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("A pipe is read asynchronously.");

    /// <inheritdoc />
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        _writes.WriteAsync(buffer, cancellationToken);

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _writes.WriteAsync(buffer, offset, count, cancellationToken);

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("A pipe is written asynchronously.");

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) => _writes.FlushAsync(cancellationToken);

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException("A pipe is flushed asynchronously.");

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) is 0)
        {
            _closing.Cancel();
            _writes.Dispose();
            _reads.Dispose();
            _closing.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>
/// A stream whose writes wait at a gate, so that a test can hold the relay's loop inside one
/// write and queue frames behind it.
/// </summary>
internal sealed class GatedStream(Stream inner) : Stream
{
    private readonly Lock _gate = new();
    private TaskCompletionSource? _closed;
    private TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _broken;

    /// <inheritdoc />
    public override bool CanRead => false;

    /// <inheritdoc />
    public override bool CanWrite => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Completes when a write waits at the closed gate.</summary>
    public Task Waiting
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Task;
            }
        }
    }

    /// <summary>What a write waits for once its bytes have gone on, or <see langword="null"/>. The reader has them by then.</summary>
    public Func<ReadOnlyMemory<byte>, Task>? AfterAWrite { get; set; }

    /// <summary>Closes the gate: a write waits until <see cref="Open"/>.</summary>
    public void Hold()
    {
        lock (_gate)
        {
            _closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Makes every write fail, as one into a pipe whose reader has gone does.</summary>
    public void Break()
    {
        lock (_gate)
        {
            _broken = true;
        }
    }

    public void Open()
    {
        TaskCompletionSource? closed;

        lock (_gate)
        {
            closed = _closed;
            _closed = null;
        }

        _ = closed?.TrySetResult();
    }

    /// <inheritdoc />
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Task? wait = null;

        lock (_gate)
        {
            if (_broken)
            {
                throw new IOException("The pipe is being closed.");
            }

            if (_closed is { } closed)
            {
                wait = closed.Task;
                _ = _waiting.TrySetResult();
            }
        }

        if (wait is not null)
        {
            await wait.WaitAsync(cancellationToken);
        }

        await inner.WriteAsync(buffer, cancellationToken);
        await inner.FlushAsync(cancellationToken);

        if (AfterAWrite is { } after)
        {
            await after(buffer);
        }
    }

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("The relay writes asynchronously.");

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException("The relay flushes asynchronously.");

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>The frames a background answers the relay with.</summary>
internal static class Frames
{
    public static string Result(string id, JsonNode result) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();

    /// <summary>An empty result, as a probe is answered.</summary>
    public static string Empty(string id) => Result(id, new JsonObject());

    /// <summary>A background's acceptance of the relay's greeting.</summary>
    public static string HelloAnswer(string id, int pid) =>
        Result(id, new JsonObject { ["build"] = RelayRig.Facts.Build, ["pid"] = pid });

    /// <summary>A background's answer to the client's replayed <c>initialize</c>.</summary>
    public static string ReplayAnswer(string id) => Result(id, new JsonObject
    {
        ["protocolVersion"] = TestDefaults.CallerProtocolVersion,
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["serverInfo"] = new JsonObject { ["name"] = "BrowserAI", ["version"] = RelayRig.Facts.Build },
    });

    /// <summary>A background's refusal of the relay's greeting.</summary>
    public static string Refusal(string id, string sentence, string refusal) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject
        {
            ["code"] = -32000,
            ["message"] = sentence,
            ["data"] = new JsonObject { ["refusal"] = refusal },
        },
    }.ToJsonString();

    /// <summary>The background's question to the relay whether it may end.</summary>
    public static string ReadyToEnd(string id) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "browserai/ready-to-end" }.ToJsonString();
}

/// <summary>JSON compared by meaning.</summary>
internal static class Json
{
    public static bool Same(JsonNode? left, JsonNode? right) => JsonNode.DeepEquals(left, right);

    /// <summary>A string member, or <see langword="null"/>.</summary>
    public static string? Text(JsonNode? node, string name) =>
        node is JsonObject owner && owner[name] is JsonValue value && value.GetValueKind() is JsonValueKind.String
            ? value.GetValue<string>()
            : null;

    /// <summary>What a reader makes of its text: what it read, <c>(none)</c> for nothing, or the name of what it threw.</summary>
    /// <remarks>For the odd values another program can write, where nothing and an exception are two answers.</remarks>
    public static async Task<string> ReadingAsync(Func<Task<string?>> read)
    {
        try
        {
            return await read() ?? "(none)";
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException)
        {
            return failure.GetType().Name;
        }
    }

    /// <inheritdoc cref="ReadingAsync(Func{Task{string}})"/>
    public static Task<string> ReadingAsync(Func<string?> read) => ReadingAsync(() => Task.FromResult(read()));
}
