// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Newline-delimited UTF-8 frames over a pair of streams, with the bytes of every frame kept.
/// </summary>
/// <remarks>
/// <para>
/// The in-process doubles use this and no product type. A framing mistake that the product makes
/// both when it writes and when it reads would otherwise pass.
/// </para>
/// <para>
/// The read is buffered, because reading single bytes through <c>PipeReader.AsStream()</c> is
/// quadratic, and a frame of a megabyte then looks like a hang.
/// </para>
/// </remarks>
/// <param name="input">Where frames are read from.</param>
/// <param name="output">Where frames are written to.</param>
internal sealed class FrameChannel(Stream input, Stream output) : IDisposable
{
    /// <summary>Without a byte-order mark, which the product would rightly refuse.</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private byte[] _buffer = new byte[16 * 1024];
    private int _start;
    private int _end;

    /// <summary>Every frame written, in order, byte for byte.</summary>
    public List<byte[]> Sent { get; } = [];

    /// <summary>Every frame read, in order, without its newline.</summary>
    public List<byte[]> Received { get; } = [];

    /// <summary>Writes one frame, which must hold no newline, and flushes it.</summary>
    /// <exception cref="InvalidOperationException">It is refused by <see cref="DestroyGuard"/>, and nothing is written.</exception>
    public async Task WriteFrameAsync(string json, CancellationToken cancellationToken)
    {
        DestroyGuard.Check(json);
        await WriteFrameAsync(Utf8NoBom.GetBytes(json), cancellationToken);
    }

    private async Task WriteFrameAsync(byte[] payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        await _writeLock.WaitAsync(cancellationToken);

        try
        {
            lock (Sent)
            {
                Sent.Add(payload);
            }

            await output.WriteAsync(payload, cancellationToken);
            await output.WriteAsync("\n"u8.ToArray(), cancellationToken);
            await output.FlushAsync(cancellationToken);
        }
        finally
        {
            _ = _writeLock.Release();
        }
    }

    /// <summary>
    /// Reads one frame without its newline, or <see langword="null"/> at the end of the stream.
    /// </summary>
    public async Task<byte[]?> ReadFrameAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);

            if (newline >= 0)
            {
                var length = newline - _start;

                // CRLF is accepted too, as the product's own read loop does.
                if (length > 0 && _buffer[_start + length - 1] is (byte)'\r')
                {
                    length--;
                }

                var frame = _buffer[_start..(_start + length)];
                _start = newline + 1;
                Record(frame);
                return frame;
            }

            Compact();

            var read = await input.ReadAsync(_buffer.AsMemory(_end), cancellationToken);

            if (read is 0)
            {
                if (_end == _start)
                {
                    return null;
                }

                // A last frame without a newline is kept, as the product's read loop does: a peer
                // that closes in the middle of a write would otherwise lose it.
                var tail = _buffer[_start.._end];
                _start = _end;
                Record(tail);
                return tail;
            }

            _end += read;
        }
    }

    /// <summary>
    /// Closes the write end, so that the peer sees the end of the stream. Without this it cannot
    /// tell a dead peer from a slow one.
    /// </summary>
    public void CloseOutput()
    {
        try
        {
            output.Dispose();
        }
#pragma warning disable CA1031 // A peer that already closed its end has closed this one for us.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// A frame's text, for a message. Use the bytes themselves for an assertion about bytes.
    /// </summary>
    public static string TextOf(byte[] frame) => Utf8NoBom.GetString(frame);

    /// <inheritdoc />
    public void Dispose() => _writeLock.Dispose();

    private void Record(byte[] frame)
    {
        lock (Received)
        {
            Received.Add(frame);
        }
    }

    private void Compact()
    {
        if (_start > 0)
        {
            Array.Copy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }

        if (_end == _buffer.Length)
        {
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }
    }
}
