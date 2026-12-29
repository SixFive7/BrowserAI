// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.IO.Pipelines;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// One hop: two <see cref="Pipe"/>s in the place of a process's stdin and stdout, with both
/// ends in the test's hands. A proxy test needs two hops, one on each side of BrowserAI.
/// </summary>
/// <remarks>
/// The buffer thresholds are far above the default 64 KiB, because the tests send an
/// oversized payload. A frame larger than the pause threshold blocks the writer until the
/// reader drains, which is a deadlock when one task holds both sides.
/// </remarks>
internal sealed class PipeDuplex
{
    private const long PauseWriterThreshold = 64L * 1024 * 1024;
    private const long ResumeWriterThreshold = 32L * 1024 * 1024;

    private readonly Pipe _clientToServer = NewPipe();
    private readonly Pipe _serverToClient = NewPipe();

    public PipeDuplex(string name)
    {
        Name = name;
        ClientWrites = _clientToServer.Writer.AsStream();
        ServerReads = _clientToServer.Reader.AsStream();
        ServerWrites = _serverToClient.Writer.AsStream();
        ClientReads = _serverToClient.Reader.AsStream();
    }

    /// <summary>What this hop connects, for a failure message.</summary>
    public string Name { get; }

    public Stream ClientWrites { get; }

    public Stream ServerReads { get; }

    public Stream ServerWrites { get; }

    public Stream ClientReads { get; }

    /// <summary>
    /// Completes both writers. With only one completed, the read loop on the other side stays
    /// parked on a read that nothing will end.
    /// </summary>
    public async Task CompleteWritersAsync()
    {
        await _clientToServer.Writer.CompleteAsync();
        await _serverToClient.Writer.CompleteAsync();
    }

    /// <summary>
    /// Ends what the server writes with a failure. The client's next read throws it, where
    /// <see cref="CompleteWritersAsync"/> gives it the end of the stream.
    /// </summary>
    public async Task BreakWhatTheClientReadsAsync(IOException failure) => await _serverToClient.Writer.CompleteAsync(failure);

    /// <summary>Describes what is still open on this hop, or <see langword="null"/>.</summary>
    public string? WhatIsStillLive()
    {
        var faults = new List<string>();

        check(_clientToServer.Reader, "client→server");
        check(_serverToClient.Reader, "server→client");

        return faults.Count is 0 ? null : $"{Name}: {string.Join("; ", faults)}";

        void check(PipeReader reader, string direction)
        {
            try
            {
                if (!reader.TryRead(out var result))
                {
                    // Nothing buffered and the writer is still open: the peer can still deliver.
                    faults.Add($"{direction} is still open for writing");
                    return;
                }

                if (!result.IsCompleted)
                {
                    faults.Add($"{direction} is still open for writing, with {result.Buffer.Length} unread bytes");
                }

                reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
            }
            catch (InvalidOperationException)
            {
                // The reader has been completed, so this direction is closed.
            }
            catch (IOException)
            {
                // The writer was ended with a failure, so this direction is closed too.
            }
        }
    }

    private static Pipe NewPipe() => new(new PipeOptions(
        pauseWriterThreshold: PauseWriterThreshold,
        resumeWriterThreshold: ResumeWriterThreshold,
        useSynchronizationContext: false));
}
