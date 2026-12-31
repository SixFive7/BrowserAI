// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Globalization;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Relay;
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
    /// What the relay writes to its client, through the same output. One character for each way it can go wrong:
    /// <c>é</c> is one other byte in code page 437, the MCP SDK's own transport escapes the backtick and the angle
    /// brackets (see <see cref="PipeServerTransportTests"/>), and a CRLF writer makes two bytes of the newline. A
    /// <c>StreamWriter</c> over <c>Encoding.UTF8</c> would write a byte order mark first.
    /// </summary>
    [Test]
    public async Task AFrameIsWrittenAsUtf8WithLfAndNoBom()
    {
        await using var recorder = new RecordingStream();
        await using var output = StdioChannel.PumpWrites(recorder);

        await RelayLines.WriteAsync(output, Encoding.UTF8.GetBytes("é`<>\n"), CancellationToken.None);

        byte[] expected =
        [
            0xC3, 0xA9,  // é in UTF-8; in code page 437 it is the one byte 0x82.
            0x60,        // `
            0x3C, 0x3E,  // <>
            0x0A,        // The payload's own newline, without a carriage return.
            0x0A,        // The end of the frame.
        ];

        // Nothing reaches the recorder without a flush, so the frame was flushed before the call returned.
        await Assert.That(Convert.ToHexString(recorder.Bytes)).IsEqualTo(Convert.ToHexString(expected));
    }

    /// <summary>
    /// One thread writes everything for as long as the output lives. It is no pool worker, because a client that
    /// does not read would keep that worker waiting.
    /// </summary>
    [Test]
    public async Task EveryFlushIsWrittenByTheOutputsOneThreadInTheOrderTheFramesWereWritten()
    {
        await using var recorder = new RecordingStream();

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
    /// What a frame's writer asks for before the frame's end is done by the output's own thread, after the rest of the
    /// frame has gone and as the last thing before the newline. Done by the caller, it could be long over when a busy PC
    /// lets that thread write the newline.
    /// </summary>
    [Test]
    public async Task WhatIsAskedForBeforeAFramesEndIsDoneByTheThreadThatWritesTheEnd()
    {
        await using var recorder = new RecordingStream();
        await using var output = StdioChannel.PumpWrites(recorder);

        (int Thread, string Written)? done = null;

        await RelayLines.WriteAsync(output, "a warning"u8.ToArray(), CancellationToken.None, () => done = (Environment.CurrentManagedThreadId, recorder.Text))
            .WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(done).IsNotNull();
        await Assert.That(done!.Value.Written).IsEqualTo("a warning");
        await Assert.That(done.Value.Thread).IsEqualTo(recorder.Writers[^1]);
        await Assert.That(recorder.Text).IsEqualTo("a warning\n");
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

    /// <summary>
    /// The memory that a large answer took is let go once the client has it. The output lives as long as the
    /// conversation. Its buffer is read through reflection, because nothing on the wire shows what is kept.
    /// </summary>
    [Test]
    public async Task ALargeFrameLeavesNoLargeBufferBehind()
    {
        const int Large = 2 * 1024 * 1024;

        await using var recorder = new RecordingStream();
        await using var output = StdioChannel.PumpWrites(recorder);

        await output.WriteAsync(new byte[Large]);
        await Assert.That(kept()).IsGreaterThanOrEqualTo(Large);

        await output.FlushAsync();
        await Assert.That(recorder.Bytes.Length).IsEqualTo(Large);
        await Assert.That(kept()).IsLessThan(Large / 2);

        int kept() => ((ArrayBufferWriter<byte>)output.GetType().GetField("_pending", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(output)!).Capacity;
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

        public byte[] Bytes
        {
            get
            {
                lock (_gate)
                {
                    return [.. _bytes];
                }
            }
        }

        public string Text => Encoding.UTF8.GetString(Bytes);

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
