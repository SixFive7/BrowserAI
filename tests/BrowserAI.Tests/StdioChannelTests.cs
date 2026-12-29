// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.IO.Pipes;
using System.Text;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests;

/// <summary>
/// The encoding of the protocol channel, checked on the bytes. A wrong code page, CRLF line ends and a byte
/// order mark all decode back to the same text, so only the bytes show them.
/// </summary>
internal sealed class StdioChannelTests
{
    /// <summary>
    /// One character for each way it can go wrong: <c>é</c> is one other byte in code page 437, the MCP SDK's own
    /// transport escapes the backtick and the angle brackets (see <see cref="DirectStdioServerTransportTests"/>),
    /// and a CRLF writer makes two bytes of the newline.
    /// </summary>
    private const string Payload = "é`<>\n";

    [Test]
    public async Task AFrameIsWrittenAsUtf8WithLfAndNoBom()
    {
        using var output = new MemoryStream();

        using (var channel = StdioChannel.Over(Stream.Null, output))
        {
            await channel.WriteFrameAsync(Payload);
        }

        byte[] expected =
        [
            0xC3, 0xA9,  // é in UTF-8; in code page 437 it is the one byte 0x82.
            0x60,        // `
            0x3C, 0x3E,  // <>
            0x0A,        // The payload's own newline, without a carriage return.
            0x0A,        // The end of the frame.
        ];

        await Assert.That(output.ToArray()).IsEquivalentTo(expected);
    }

    [Test]
    public async Task NoByteOrderMarkPrecedesTheFirstFrame()
    {
        using var output = new MemoryStream();

        using (var channel = StdioChannel.Over(Stream.Null, output))
        {
            await channel.WriteFrameAsync("{}");
        }

        // A StreamWriter over Encoding.UTF8 would write EF BB BF first, and no client can parse that frame.
        await Assert.That(output.ToArray()[0]).IsEqualTo((byte)'{');
    }

    [Test]
    public async Task NoCarriageReturnIsEverEmitted()
    {
        using var output = new MemoryStream();

        using (var channel = StdioChannel.Over(Stream.Null, output))
        {
            await channel.WriteFrameAsync("one");
            await channel.WriteFrameAsync("two");
        }

        await Assert.That(output.ToArray()).DoesNotContain((byte)'\r');
    }

    [Test]
    public async Task EachFrameIsFlushedBeforeTheCallReturns()
    {
        using var output = new MemoryStream();
        using var channel = StdioChannel.Over(Stream.Null, output);

        await channel.WriteFrameAsync("first");

        // Without a flush the frame would still be in the writer's buffer, and the caller would think it was sent.
        await Assert.That(output.Length).IsGreaterThan(0);
    }

    /// <summary>
    /// One thread writes everything for as long as the output lives. It is no pool worker, because a client that
    /// does not read would keep that worker waiting.
    /// </summary>
    [Test]
    public async Task EveryFlushIsWrittenByTheOutputsOneThreadInTheOrderTheFramesWereWritten()
    {
        var recorder = new RecordingStream();

        await using (var output = StdioChannel.PumpWrites(recorder))
        {
            for (var frame = 0; frame < 5; frame++)
            {
                await output.WriteAsync(Encoding.UTF8.GetBytes($"frame {frame.ToString(CultureInfo.InvariantCulture)}\n"));
                await output.FlushAsync();

                // The flush completes only when its bytes are written, so the frame is there now.
                await Assert.That(recorder.Text).EndsWith($"frame {frame.ToString(CultureInfo.InvariantCulture)}\n");
            }
        }

        await Assert.That(recorder.Text).IsEqualTo("frame 0\nframe 1\nframe 2\nframe 3\nframe 4\n");
        await Assert.That(recorder.Writers.Distinct().Count()).IsEqualTo(1).Because("the flushes were written by more than one thread");
        await Assert.That(recorder.Names.Distinct().Single()).IsEqualTo("BrowserAI standard output");
        await Assert.That(recorder.Pooled.Any(static pooled => pooled)).IsFalse().Because("a flush was written by a pool worker");
    }

    /// <summary>
    /// The output keeps at most one flush, so a client that stopped reading cannot make it grow. The client is a
    /// real pipe, so the write that hangs waits in Windows, as it would with a real client.
    /// </summary>
    [Test]
    public async Task AFrameWrittenWhileAStuckClientHoldsTheLastWaitsWithItsCaller()
    {
        var (parent, child) = NamedPipes.CreateChildPipe(childReads: false);

        // The written end is synchronous, as the clients' own are, so it cannot be a FileStream: the suite opens
        // each of those for asynchronous I/O.
        using var childEnd = new SafePipeHandle(child, ownsHandle: true);
        await using var client = new FileStream(parent, FileAccess.Read, bufferSize: 0, isAsync: true);
        await using var writing = new AnonymousPipeClientStream(PipeDirection.Out, childEnd);
        await using var output = StdioChannel.PumpWrites(writing);

        // Far more than a pipe buffers, so the write waits until the client reads.
        var stuck = new byte[1024 * 1024];
        Array.Fill(stuck, (byte)'a');
        stuck[^1] = (byte)'\n';
        var after = "the frame after\n"u8.ToArray();

        await output.WriteAsync(stuck);
        var first = output.FlushAsync();
        var second = output.WriteAsync(after).AsTask();

        await Assert.That(first.IsCompleted).IsFalse().Because("the client read nothing, so the flush cannot have finished");
        await Assert.That(second.IsCompleted).IsFalse().Because("the output kept a second frame behind the one a stuck client was not reading");

        // The client reads again: the stuck frame arrives whole, and then the one after it.
#pragma warning disable CA2025 // The read is awaited below, before the client is disposed: the writes it lets through are awaited first.
        var read = ReadAsync(client, stuck.Length + after.Length);
#pragma warning restore CA2025

        await first.WaitAsync(TestDefaults.InProcessHang);
        await second.WaitAsync(TestDefaults.InProcessHang);
        await output.FlushAsync().WaitAsync(TestDefaults.InProcessHang);

        var received = await read.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(received.AsSpan(0, stuck.Length).SequenceEqual(stuck)).IsTrue();
        await Assert.That(received.AsSpan(stuck.Length).SequenceEqual(after)).IsTrue();
    }

    /// <summary>Reads until <paramref name="count"/> bytes have come or the stream ends.</summary>
    private static async Task<byte[]> ReadAsync(Stream stream, int count)
    {
        var received = new byte[count];
        var offset = 0;

        while (offset < count)
        {
            var read = await stream.ReadAsync(received.AsMemory(offset));

            if (read is 0)
            {
                break;
            }

            offset += read;
        }

        return received[..offset];
    }

    /// <summary>A stand-in for a handle: it keeps what is written, and which thread wrote it.</summary>
    private sealed class RecordingStream : Stream
    {
        private readonly Lock _gate = new();
        private readonly List<byte> _bytes = [];

        public List<int> Writers { get; } = [];

        public List<string?> Names { get; } = [];

        public List<bool> Pooled { get; } = [];

        public string Text
        {
            get
            {
                lock (_gate)
                {
                    return Encoding.UTF8.GetString([.. _bytes]);
                }
            }
        }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_gate)
            {
                Writers.Add(Environment.CurrentManagedThreadId);
                Names.Add(Thread.CurrentThread.Name);
                Pooled.Add(Thread.CurrentThread.IsThreadPoolThread);
                _bytes.AddRange(buffer.AsSpan(offset, count));
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
