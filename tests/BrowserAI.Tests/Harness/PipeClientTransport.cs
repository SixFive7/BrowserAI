// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Protocol;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The product's client leg without the process: its framing and serialisation
/// (<c>JsonLinesTransport</c>) over in-memory pipes. It proves nothing about
/// <see cref="ChildProcessSession"/>: not its job, its exit code or its stderr drain.
/// </summary>
internal sealed class PipeClientTransport(PipeDuplex link, ILoggerFactory? loggerFactory = null, long longestAnswer = JsonLinesTransport.LongestAnswer) : IClientTransport
{
    /// <inheritdoc />
    public string Name => "fake child (pipes)";

    /// <inheritdoc />
    public Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult<ITransport>(new PipeChildSession(link, loggerFactory, longestAnswer));
    }
}

/// <summary>The live half of <see cref="PipeClientTransport"/>.</summary>
internal sealed class PipeChildSession : JsonLinesTransport
{
    private static readonly ReadOnlyMemory<byte> Terminator = "\n"u8.ToArray();

    private readonly Stream _toChild;

    public PipeChildSession(PipeDuplex link, ILoggerFactory? loggerFactory, long longestAnswer)
        : base("fake child (pipes)", JsonLinesRole.ChildFacing, loggerFactory, longestAnswer)
    {
        ArgumentNullException.ThrowIfNull(link);

        _toChild = link.ClientWrites;
        StartReading(link.ClientReads);
    }

    /// <inheritdoc />
    protected override async ValueTask WriteFrameAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken cancellationToken)
    {
        await _toChild.WriteAsync(utf8Payload, cancellationToken);
        await _toChild.WriteAsync(Terminator, cancellationToken);
        await _toChild.FlushAsync(cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// <see langword="true"/>, because the double on the other end closes its own write end at
    /// end of file, so the read loop ends.
    /// </remarks>
    protected override async ValueTask<bool> ShutdownPeerAsync()
    {
        // Closing this end is the only signal the peer gets that the conversation is over.
        await _toChild.DisposeAsync();

        return true;
    }
}
