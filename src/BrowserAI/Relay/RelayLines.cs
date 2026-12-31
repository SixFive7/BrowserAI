// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.IO.Pipelines;
using BrowserAI.Protocol;

namespace BrowserAI.Relay;

/// <summary>Newline-delimited framing for the relay's two streams: one frame per line, handed on as the bytes that arrived.</summary>
/// <remarks>
/// Read with a <see cref="PipeReader"/> and never a <see cref="StreamReader"/>: a text reader decodes a
/// frame to a string, and a frame the relay passes on has to leave as the bytes it came in as. A
/// trailing carriage return is dropped, an empty line is skipped, and a last frame without a newline is
/// delivered.
/// </remarks>
internal static class RelayLines
{
    public static ReadOnlyMemory<byte> Newline { get; } = "\n"u8.ToArray();

    /// <summary>Reads frames until the stream ends, the token fires or a read fails. The stream is not disposed here.</summary>
    public static async Task ReadAsync(Stream source, Action<byte[]> deliver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(deliver);

        var reader = PipeReader.Create(source, LineCutter.ReaderOptions);
        var lines = new LineCutter();

        try
        {
            while (true)
            {
                var result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                var buffer = result.Buffer;

                while (lines.TryCut(ref buffer, out var line))
                {
                    Deliver(line, deliver);
                }

                if (result.IsCompleted)
                {
                    Deliver(buffer, deliver);
                    reader.AdvanceTo(buffer.End);
                    return;
                }

                reader.AdvanceTo(buffer.Start, buffer.End);
            }
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Writes one frame and its newline, and flushes.</summary>
    /// <param name="destination">The stream.</param>
    /// <param name="frame">The frame, without a newline.</param>
    /// <param name="cancellationToken">Ends the wait for a reader that takes nothing.</param>
    /// <param name="beforeItsEnd">
    /// Done once all of the frame but its newline has left this process and right before the newline goes, or
    /// <see langword="null"/>. Until the newline comes the reader has no frame, so what it sent before this was no answer to it.
    /// </param>
    public static async Task WriteAsync(Stream destination, ReadOnlyMemory<byte> frame, CancellationToken cancellationToken, Action? beforeItsEnd = null)
    {
        ArgumentNullException.ThrowIfNull(destination);

        await destination.WriteAsync(frame, cancellationToken).ConfigureAwait(false);

        if (beforeItsEnd is not null)
        {
            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            await StdioChannel.WriteEndAsync(destination, Newline, beforeItsEnd, cancellationToken).ConfigureAwait(false);
            return;
        }

        await destination.WriteAsync(Newline, cancellationToken).ConfigureAwait(false);
        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Deliver(ReadOnlySequence<byte> line, Action<byte[]> deliver)
    {
        if (line.Length > 0 && line.Slice(line.Length - 1).FirstSpan[0] is (byte)'\r')
        {
            line = line.Slice(0, line.Length - 1);
        }

        if (!line.IsEmpty)
        {
            deliver(line.ToArray());
        }
    }
}
