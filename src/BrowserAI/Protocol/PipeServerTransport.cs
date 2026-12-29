// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Protocol;

/// <summary>The background's transport to one relay: a client's MCP conversation over one connected pipe.</summary>
/// <remarks>
/// The relay passes its client's bytes on unchanged, and a result leaves here as the bytes the child produced. The SDK's
/// <c>StreamServerTransport</c> (2.2.0) escapes every backtick, apostrophe, angle bracket and non-ASCII character of a
/// result with no option to change that, and the escapes cost the model extra tokens on every result. Reads and writes are
/// overlapped, so an idle connection holds no thread.
/// </remarks>
internal sealed class PipeServerTransport : JsonLinesTransport
{
    private static readonly byte[] Newline = [(byte)'\n'];

    private readonly Stream _connection;

    /// <summary>Starts serving one connection.</summary>
    /// <param name="connection">The connected pipe, opened for asynchronous I/O. The transport owns it and closes it.</param>
    /// <param name="name">What the log calls this connection.</param>
    /// <param name="loggerFactory">Where the transport logs.</param>
    public PipeServerTransport(Stream connection, string name, ILoggerFactory? loggerFactory = null)
        : base(name, JsonLinesRole.CallerFacing, loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(connection);

        _connection = connection;
        StartReading(connection);
    }

    /// <inheritdoc />
    protected override async ValueTask WriteFrameAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken cancellationToken)
    {
        // The base class holds the send lock across this, so frames cannot interleave.
        await _connection.WriteAsync(utf8Payload, cancellationToken).ConfigureAwait(false);
        await _connection.WriteAsync(Newline, cancellationToken).ConfigureAwait(false);
        await _connection.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>Closing the stream closes the pipe, which the client's end reads as the end of the conversation.</remarks>
    protected override async ValueTask<bool> ShutdownPeerAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);

        return false;
    }
}
