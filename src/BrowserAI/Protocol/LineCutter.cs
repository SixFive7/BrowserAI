// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.IO.Pipelines;

namespace BrowserAI.Protocol;

/// <summary>Cuts what a <see cref="System.IO.Pipelines.PipeReader"/> hands out into lines, and looks at each byte once.</summary>
/// <remarks>
/// A long line arrives in many reads, and each read hands out the whole line so far. A search that began at the start every
/// time would cost time that grows with the square of the line's length. One of these belongs to one reader, whose
/// <c>AdvanceTo</c> consumes exactly the lines that were cut.
/// </remarks>
internal sealed class LineCutter
{
    /// <summary>How much a reader asks for in one read.</summary>
    /// <remarks>
    /// A buffer is a chain of pieces of this size, and every read walks along the chain to where the search goes on. With the
    /// 4 KiB that a reader takes by itself a line of 50 MiB took more than a second, and with this a twentieth of that.
    /// </remarks>
    private const int ReadSize = 16 * 1024;

    /// <summary>What the reader of a pipe is made with. The pipe is left open, because its owner closes it.</summary>
    public static StreamPipeReaderOptions ReaderOptions { get; } = new(bufferSize: ReadSize, leaveOpen: true);

    /// <summary>How much of the buffer's start holds no line feed.</summary>
    private long _searched;

    /// <summary>Takes the next whole line off the buffer.</summary>
    /// <param name="buffer">Everything read and not cut yet. Moved past the line.</param>
    /// <param name="line">The line, without its line feed.</param>
    /// <returns>Whether there was a whole line.</returns>
    public bool TryCut(ref ReadOnlySequence<byte> buffer, out ReadOnlySequence<byte> line)
    {
        if (buffer.Slice(_searched).PositionOf((byte)'\n') is not { } newline)
        {
            _searched = buffer.Length;
            line = default;
            return false;
        }

        _searched = 0;
        line = buffer.Slice(0, newline);
        buffer = buffer.Slice(buffer.GetPosition(1, newline));
        return true;
    }

    /// <summary>Drops the start of a line whose end has not come, so that a line does not fill the memory. Call it once <see cref="TryCut"/> found no line.</summary>
    /// <param name="buffer">Everything read and not cut yet. Moved past what is dropped.</param>
    /// <param name="keep">How many of the last bytes stay.</param>
    /// <returns>How many bytes were dropped.</returns>
    public long Drop(ref ReadOnlySequence<byte> buffer, int keep)
    {
        var dropped = Math.Max(0, buffer.Length - keep);

        buffer = buffer.Slice(dropped);
        _searched = buffer.Length;
        return dropped;
    }
}
