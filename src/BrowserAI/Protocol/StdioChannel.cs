// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Text;
using System.Threading.Channels;
using BrowserAI.Runtime;

namespace BrowserAI.Protocol;

/// <summary>The single owner of the process's raw stdin and stdout. UTF-8, LF, no BOM.</summary>
/// <remarks>
/// stdout carries the protocol, and the usual ways to write to it are wrong: <c>Console.Out</c> encodes in the console's
/// code page, a <see cref="TextWriter"/> writes CRLF, and a new <c>StreamWriter</c> with <c>Encoding.UTF8</c> starts with
/// a BOM. So <c>System.Console</c> is banned everywhere else in the process. The channel takes bytes, because a result
/// has to leave as the bytes the child produced.
/// </remarks>
internal sealed class StdioChannel : IDisposable
{
    private readonly bool _ownsStreams;

    private StdioChannel(Stream input, Stream output, bool ownsStreams)
    {
        Input = input;
        Output = output;
        _ownsStreams = ownsStreams;
    }

    /// <summary>How much of standard input one read takes: the size of the buffer of a pipe BrowserAI makes.</summary>
    private const int ReadBufferBytes = Interop.NamedPipes.OutBufferBytes;

    /// <summary>UTF-8 without a byte-order mark. It throws on invalid input, because a silently replaced character is a damaged payload that still parses.</summary>
    public static UTF8Encoding Utf8NoBom { get; } = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The raw stdin stream.</summary>
    public Stream Input { get; }

    /// <summary>The raw stdout stream, for a transport that frames its own bytes.</summary>
    public Stream Output { get; }

    /// <summary>Opens the channel over the process's real standard handles.</summary>
    /// <remarks>
    /// Each direction has a thread of its own. Claude Code and Codex both hand over pipe ends for synchronous I/O, which Windows
    /// refuses to reopen for overlapped I/O, so every read and write blocks a thread, and it must not be one of the pool's.
    /// <c>StdioPipeKindsTests</c> fails the day Windows allows it; internals/kb/windows/processes.md has the details.
    /// </remarks>
    /// <returns>The channel.</returns>
    public static StdioChannel OpenStandardStreams()
    {
        // The one place that may use System.Console. These two calls hand back the raw streams without any
        // encoding.
#pragma warning disable RS0030, CA2000 // The channel owns both pumps and disposes them, and each pump disposes its stream.
        return new StdioChannel(new InputPump(Console.OpenStandardInput()), new OutputPump(Console.OpenStandardOutput()), ownsStreams: true);
#pragma warning restore RS0030, CA2000
    }

    /// <summary>For the tests' stand-ins: wraps a stream so that its writes happen on a thread of the wrapper's own.</summary>
    /// <param name="raw">The stream, which the wrapper disposes.</param>
    /// <returns>The wrapper, which the caller disposes.</returns>
    public static Stream PumpWrites(Stream raw) => new OutputPump(raw);

    /// <summary>Opens the channel over the caller's streams, for tests.</summary>
    public static StdioChannel Over(Stream input, Stream output) => new(input, output, ownsStreams: false);

    /// <summary>Writes one frame of encoded UTF-8 and its newline. When it completes, the bytes are on the wire.</summary>
    /// <remarks>The caller has to send one frame at a time; this does not guard against two at once.</remarks>
    /// <param name="utf8Payload">The frame, without a newline.</param>
    /// <param name="cancellationToken">Ends the wait for the write's turn.</param>
    /// <returns>The write.</returns>
    public async Task WriteFrameAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken cancellationToken = default)
    {
        await Output.WriteAsync(utf8Payload, cancellationToken).ConfigureAwait(false);
        await Output.WriteAsync(Newline, cancellationToken).ConfigureAwait(false);
        await Output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Encodes and writes one frame.</summary>
    public Task WriteFrameAsync(string payload) => WriteFrameAsync(Utf8NoBom.GetBytes(payload));

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsStreams)
        {
            Input.Dispose();
            Output.Dispose();
        }
    }

    private static ReadOnlyMemory<byte> Newline { get; } = "\n"u8.ToArray();

    /// <summary>The process's standard input, read by a thread of its own into chunks that <see cref="ReadAsync(Memory{byte}, CancellationToken)"/> awaits.</summary>
    private sealed class InputPump : Stream
    {
        private readonly Stream _raw;
        private readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        private byte[] _current = [];
        private int _offset;

        /// <summary>Starts the thread that reads the handle.</summary>
        public InputPump(Stream raw)
        {
            _raw = raw;

            var reader = new Thread(Pump)
            {
                IsBackground = true,
                Name = "BrowserAI standard input",
            };

            reader.Start();
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_offset == _current.Length)
            {
                if (!await _chunks.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return 0;
                }

                if (_chunks.Reader.TryRead(out var next))
                {
                    _current = next;
                    _offset = 0;
                }
            }

            var count = Math.Min(buffer.Length, _current.Length - _offset);

            _current.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;

            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _raw.Dispose();
            }

            base.Dispose(disposing);
        }

        /// <summary>The reading thread: one read of the handle at a time, until it ends.</summary>
        private void Pump()
        {
            var buffer = new byte[ReadBufferBytes];

            try
            {
                while (true)
                {
#pragma warning disable RS0030 // The clients hand over a synchronous pipe end that Windows refuses to reopen overlapped, so the input's own thread reads it.
                    var read = _raw.Read(buffer, 0, buffer.Length);
#pragma warning restore RS0030

                    if (read is 0)
                    {
                        break;
                    }

                    _ = _chunks.Writer.TryWrite(buffer.AsSpan(0, read).ToArray());
                }

                _ = _chunks.Writer.TryComplete();
            }
#pragma warning disable CA1031 // The thread's boundary: the failure ends the input, and the reader meets it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = _chunks.Writer.TryComplete(failure);
            }
        }
    }

    /// <summary>The process's standard output: a write is kept in memory, and the flush puts it on the wire from the output's own thread.</summary>
    /// <remarks>
    /// A flush keeps the turn until its bytes are written, and a write waits for the turn. So when a client stops reading, one
    /// frame waits here at most, and every later one stays with its caller, which awaits and holds no thread.
    /// </remarks>
    /// <param name="raw">The output's stream, which the pump disposes.</param>
    private sealed class OutputPump(Stream raw) : Stream
    {
        private readonly SemaphoreSlim _turn = new(1, 1);
        private readonly Lock _gate = new();
        private readonly ArrayBufferWriter<byte> _pending = new();
        private readonly DedicatedThread _writer = new("BrowserAI standard output");

        public override bool CanRead => false;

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
            // Waits while a flush is on the wire, so that nothing piles up behind a client that stopped reading.
            await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                lock (_gate)
                {
                    _pending.Write(buffer.Span);
                }
            }
            finally
            {
                _ = _turn.Release();
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                byte[] bytes;

                lock (_gate)
                {
                    bytes = _pending.WrittenSpan.ToArray();
                    _pending.ResetWrittenCount();
                }

                if (bytes.Length is 0)
                {
                    return;
                }

                await _writer.RunAsync(() =>
                {
#pragma warning disable RS0030 // The clients hand over a synchronous pipe end that Windows refuses to reopen overlapped, so the output's own thread writes it.
                    raw.Write(bytes, 0, bytes.Length);
                    raw.Flush();
#pragma warning restore RS0030
                }).ConfigureAwait(false);
            }
            finally
            {
                _ = _turn.Release();
            }
        }

        public override void Flush() => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _writer.Dispose();
                raw.Dispose();
                _turn.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
