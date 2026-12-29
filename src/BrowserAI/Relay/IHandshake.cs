// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Relay;

/// <summary>
/// Answers the client's frames that need no background: <c>initialize</c>,
/// <c>notifications/initialized</c>, <c>ping</c>, <c>server/discover</c>, and every request other
/// than <c>tools/list</c>, <c>tools/call</c> and <c>subscriptions/listen</c>.
/// </summary>
/// <remarks>
/// The engine serves those three itself. An implementation that is handed one throws, so that a
/// routing mistake shows; only <see cref="RefuseAsync"/> takes any method.
/// </remarks>
internal interface IHandshake
{
    /// <summary>
    /// Answers a client frame at the MCP revision its <c>initialize</c> asked for, or one that comes before any revision is
    /// chosen.
    /// </summary>
    /// <param name="frame">The frame as the client sent it, without its newline.</param>
    /// <param name="cancellationToken">Ends the wait when the relay ends.</param>
    /// <returns>The answer's frame, without a newline; or <see langword="null"/> for a notification.</returns>
    Task<byte[]?> AnswerAsync(byte[] frame, CancellationToken cancellationToken);

    /// <summary>Answers a client request at MCP revision <c>2026-07-28</c>, which carries its own metadata.</summary>
    /// <param name="frame">The frame as the client sent it, without its newline.</param>
    /// <param name="cancellationToken">Ends the wait when the relay ends.</param>
    /// <returns>The answer's frame, without a newline; or <see langword="null"/> for a notification.</returns>
    Task<byte[]?> AnswerModernAsync(byte[] frame, CancellationToken cancellationToken);

    /// <summary>
    /// Refuses a client request, of any method, that names a revision without a handshake and is not
    /// what BrowserAI's revision of that kind requires.
    /// </summary>
    /// <param name="frame">The frame as the client sent it, without its newline.</param>
    /// <param name="cancellationToken">Ends the wait when the relay ends.</param>
    /// <returns>The refusal's frame, without a newline.</returns>
    Task<byte[]> RefuseAsync(byte[] frame, CancellationToken cancellationToken);
}
