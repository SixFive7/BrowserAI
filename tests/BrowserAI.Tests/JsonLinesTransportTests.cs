// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests;

/// <summary>
/// A frame that has begun goes out whole, with its newline, whatever becomes of the call it answers.
/// </summary>
/// <remarks>
/// A write that the cancelled call cuts off leaves half a frame. The peer reads that and the next frame
/// as one line it cannot parse, so the next answer is lost as well, and neither side says so. The tests
/// read the bytes and compare the ids of the lines the peer got.
/// </remarks>
internal sealed class JsonLinesTransportTests
{
    /// <summary>MCP has one message to a line, so a line with anything behind its message is refused whole.</summary>
    [Test]
    public async Task AFrameWithAnythingBehindItsMessageIsNoMessage()
    {
        const string Message = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";

        await Assert.That(isRead(Message)).IsTrue();
        await Assert.That(isRead(Message + " \t\r")).IsTrue();

        foreach (var behind in new[] { "x", "}", ",", "{}", " " + Message })
        {
            await Assert.That(isRead(Message + behind)).IsFalse().Because(behind);
        }

        static bool isRead(string frame)
        {
            try
            {
                return JsonLines.Parse(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(frame))) is JsonRpcRequest;
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Far more than a pipe buffers, so its write is still under way while the peer has read one byte of
    /// it.
    /// </summary>
    private const int LongAnswer = 2 * 1024 * 1024;

    private const string NotOneFrame = "not one frame";

    /// <summary>
    /// An answer whose call is cancelled while the pipe is taking it arrives whole, the next answer arrives
    /// on a line of its own, and the cancelled caller is let go while the peer still reads nothing.
    /// </summary>
    [Test]
    public async Task AnAnswerWhoseCallIsCancelledWhileThePipeTakesItArrivesWholeAndSoDoesTheNext()
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        using var call = new CancellationTokenSource();

        var name = PublishedBackground.NewPipeName();
        using var server = NamedPipes.CreateStreamServer(name);
        using var client = NamedPipes.OpenClient(name, out var error, out _);

        await Assert.That(error).IsEqualTo(0);
        await Assert.That(await NamedPipes.WaitForClientAsync(server, hang.Token)).IsTrue();

        await using var connection = new FileStream(server, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
        await using var peer = new FileStream(client, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
        await using var transport = new PipeServerTransport(connection, "the suite's pipe");

        var first = transport.SendMessageAsync(Answer(1, new string('x', LongAnswer)), call.Token);

        // One byte read says the frame has begun; the rest of it is in the pipe or waiting.
        var wire = new List<byte>();
        await ReadSomeAsync(peer, wire, atMost: 1, hang.Token);

        await call.CancelAsync();
        var letGo = await FailureOfAsync(first.WaitAsync(hang.Token));

        var second = transport.SendMessageAsync(Answer(2, "the next answer"), CancellationToken.None);
        var third = transport.SendMessageAsync(Answer(3, "the last one"), CancellationToken.None);

        while (!EndsWithTheAnswer(wire, 3))
        {
            await ReadSomeAsync(peer, wire, atMost: 64 * 1024, hang.Token);
        }

        await second.WaitAsync(hang.Token);
        await third.WaitAsync(hang.Token);

        await Assert.That(IdsOf(wire)).IsEqualTo("1 | 2 | 3");
        await Assert.That(letGo).IsAssignableTo<OperationCanceledException>().Because("the peer had read one byte when the call was cancelled, so nothing but the cancel can have let its caller go");
    }

    /// <summary>
    /// An answer whose call is cancelled between its last byte and its newline still gets the newline, so
    /// the next answer stands on a line of its own.
    /// </summary>
    [Test]
    public async Task AnAnswerWhoseCallIsCancelledBeforeItsNewlineStillEndsItsLine()
    {
        using var call = new CancellationTokenSource();
        await using var connection = new RecordingConnection(afterTheFirstWrite: call.CancelAsync);
        await using var transport = new PipeServerTransport(connection, "the suite's stream");

        // Whether the caller is answered or let go is the order of two things that happen at
        // once, and either is right; what the peer reads is not.
        _ = await FailureOfAsync(transport.SendMessageAsync(Answer(1, "an answer"), call.Token).WaitAsync(TestDefaults.InProcessHang));
        await transport.SendMessageAsync(Answer(2, "the next answer"), CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(call.IsCancellationRequested).IsTrue();
        await Assert.That(IdsOf(connection.Written)).IsEqualTo("1 | 2");
    }

    /// <summary>
    /// An answer whose call ended while its bytes were copied is not kept. Nobody takes it out again, and it can be as
    /// large as a picture of a whole page.
    /// </summary>
    [Test]
    public async Task AnAnswerWhoseCallEndedWhileItWasCopiedIsNotKept()
    {
        await using var connection = new RecordingConnection(afterTheFirstWrite: static () => Task.CompletedTask);
        await using var transport = new PipeServerTransport(connection, "the suite's stream");

        var waits = new RequestId("waits");
        var ended = new RequestId("ended");
        var answer = new VerbatimPayload("{}"u8.ToArray(), IsError: false);

        transport.Watch(waits);
        transport.Watch(ended);
        transport.Forget(ended);

        transport.Keep(waits, answer);
        transport.Keep(ended, answer);

        await Assert.That(transport.TryTakePayload(waits, out _)).IsTrue();
        await Assert.That(transport.TryTakePayload(ended, out _)).IsFalse();
    }

    /// <summary>
    /// The memory that a large answer took is not kept for the ones after it. A connection lives as long as its
    /// conversation, and most answers are small.
    /// </summary>
    [Test]
    public async Task ASmallAnswerAfterALargeOneDoesNotUseTheMemoryOfTheLargeOne()
    {
        await using var connection = new RecordingConnection(afterTheFirstWrite: static () => Task.CompletedTask);
        await using var transport = new PipeServerTransport(connection, "the suite's stream");

        await transport.SendMessageAsync(Answer(1, new string('x', LongAnswer)), CancellationToken.None);
        await transport.SendMessageAsync(Answer(2, "a small one"), CancellationToken.None);

        await Assert.That(IdsOf(connection.Written)).IsEqualTo("1 | 2");

        // Each answer is two writes: its bytes, and the newline.
        await Assert.That(connection.Lent.Count).IsEqualTo(4);
        await Assert.That(connection.Lent[0]).IsGreaterThan(LongAnswer);
        await Assert.That(connection.Lent[2]).IsLessThan(LongAnswer / 2);
    }

    private static JsonRpcResponse Answer(int id, string text) =>
        new() { Id = new RequestId(id), Result = new JsonObject { ["text"] = text } };

    private static bool EndsWithTheAnswer(List<byte> wire, int id)
    {
        if (wire is [.., (byte)'\n'])
        {
            var start = wire.LastIndexOf((byte)'\n', wire.Count - 2) + 1;

            // A line glued behind a cut one still ends with the answer that was written last.
            return Encoding.UTF8.GetString([.. wire[Math.Max(start, wire.Count - 256)..]]).Contains($"\"id\":{id}", StringComparison.Ordinal);
        }

        return false;
    }

    private static async Task ReadSomeAsync(Stream peer, List<byte> wire, int atMost, CancellationToken cancellationToken)
    {
        var buffer = new byte[atMost];
        var read = await peer.ReadAsync(buffer, cancellationToken);

        if (read is 0)
        {
            throw new InvalidOperationException($"The transport's end closed after {wire.Count} byte(s).");
        }

        wire.AddRange(buffer.AsSpan(0, read));
    }

    private static async Task<Exception?> FailureOfAsync(Task sending)
    {
        try
        {
            await sending;
            return null;
        }
        catch (Exception failure) when (failure is OperationCanceledException or IOException)
        {
            return failure;
        }
    }

    private static string IdsOf(IEnumerable<byte> wire) =>
        string.Join(" | ", Encoding.UTF8.GetString([.. wire]).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(IdOf));

    private static string IdOf(string line)
    {
        try
        {
            return JsonNode.Parse(line)?["id"]?.ToJsonString() ?? "no id";
        }
        catch (JsonException)
        {
            return NotOneFrame;
        }
    }

    /// <summary>
    /// A connection that keeps what is written to it, runs an action once the first write has taken every
    /// byte, and refuses a write whose token is cancelled, as a stream does. Its read waits until it is
    /// closed.
    /// </summary>
    private sealed class RecordingConnection(Func<Task> afterTheFirstWrite) : Stream
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<byte> _written = [];
        private int _writes;

        public IReadOnlyList<byte> Written => _written;

        /// <summary>For each write, how large the array is that its bytes lie in.</summary>
        public List<int> Lent { get; } = [];

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _written.AddRange(buffer.Span);
            Lent.Add(MemoryMarshal.TryGetArray(buffer, out var segment) ? segment.Array!.Length : -1);

            if (Interlocked.Increment(ref _writes) is 1)
            {
                await afterTheFirstWrite();
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("The transport writes asynchronously.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _closed.Task.WaitAsync(cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("The transport reads asynchronously.");

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _ = _closed.TrySetResult();
            base.Dispose(disposing);
        }
    }
}
