// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests;

/// <summary>
/// The half every transport of the product shares: a frame that has begun goes out whole,
/// with its newline, whatever becomes of the call it answers.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-28.</b> The write was handed the caller's own token, so a call cancelled
/// while its answer was on its way cut the answer off, or its newline alone, and the peer read
/// what was left and the next frame as one line it could not parse. The answer in that next
/// frame was lost with it, and nothing on either side said so.
/// </para>
/// <para>
/// <b>Both arms read the bytes and never a message</b>, and compare the ids of the lines the
/// peer got, in order: a line that is not one frame is named as that.
/// </para>
/// </remarks>
internal sealed class JsonLinesTransportTests
{
    /// <summary>
    /// How long the long answer is: far more than a pipe buffers, so its write is still under
    /// way while the peer has read one byte of it.
    /// </summary>
    private const int LongAnswer = 2 * 1024 * 1024;

    /// <summary>What a line that does not parse as one frame is called.</summary>
    private const string NotOneFrame = "not one frame";

    /// <summary>
    /// An answer whose call is cancelled while the pipe is taking it arrives whole, the next
    /// answer arrives after it on a line of its own, and the cancelled caller is let go while
    /// the peer still reads nothing.
    /// </summary>
    /// <remarks>
    /// Without the repair the pipe drops the rest of the first answer at the cancel, and the
    /// second is written straight behind what was left, so the lines read
    /// <c>not one frame | 3</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnAnswerWhoseCallIsCancelledWhileThePipeTakesItArrivesWholeAndSoDoesTheNext()
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        using var call = new CancellationTokenSource();

        var name = PublishedBackground.NewPipeName();
        using var server = NamedPipes.CreateStreamServer(name);
        using var client = NamedPipes.OpenClient(name, out var error);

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
    /// An answer whose call is cancelled between its last byte and its newline still gets the
    /// newline, so the next answer stands on a line of its own.
    /// </summary>
    /// <remarks>
    /// Without the repair the newline is asked for with the cancelled token and never written,
    /// and the lines read <c>not one frame</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A connection that keeps what is written to it, runs an action once the first write has
    /// taken every byte, and refuses a write whose token is cancelled, as a stream does. Its
    /// read waits until it is closed.
    /// </summary>
    /// <param name="afterTheFirstWrite">What runs once the first write is done.</param>
    private sealed class RecordingConnection(Func<Task> afterTheFirstWrite) : Stream
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<byte> _written = [];
        private int _writes;

        /// <summary>Every byte written, in order.</summary>
        public IReadOnlyList<byte> Written => _written;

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
