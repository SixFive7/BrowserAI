// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Protocol;

/// <summary>The caller's end of the proxy, over the process's own stdin and stdout.</summary>
/// <remarks>
/// It takes the place of the SDK's <c>StreamServerTransport</c> (2.2.0), which escapes every backtick, apostrophe,
/// angle bracket and non-ASCII character of a result with no option to change that. A result has to leave as the
/// bytes the child produced, and the escapes cost the model extra tokens on every result.
/// </remarks>
internal sealed class DirectStdioServerTransport : JsonLinesTransport
{
    private readonly StdioChannel _channel;

    /// <summary>Starts serving over the given channel.</summary>
    /// <param name="channel">The process's protocol channel. The transport owns it and closes it on disposal.</param>
    /// <param name="loggerFactory">Where the transport logs.</param>
    public DirectStdioServerTransport(StdioChannel channel, ILoggerFactory? loggerFactory = null)
        : base("BrowserAI (stdio)", JsonLinesRole.CallerFacing, loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(channel);

        _channel = channel;
        StartReading(channel.Input);
    }

    /// <inheritdoc />
    protected override async ValueTask WriteFrameAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The base class holds the send lock across this, so frames cannot interleave.
        await _channel.WriteFrameAsync(utf8Payload, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Always <see langword="false"/>: the other end of standard input belongs to whoever started this process, and
    /// neither closing the stream here nor a cancellation ends a read that already waits on it (.NET 10).
    /// </remarks>
    protected override ValueTask<bool> ShutdownPeerAsync()
    {
        // Nothing may write to stdout after the session.
        _channel.Dispose();

        return ValueTask.FromResult(false);
    }
}
