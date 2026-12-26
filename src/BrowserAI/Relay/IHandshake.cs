// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Relay;

/// <summary>
/// What answers the client's frames that need no background: <c>initialize</c>,
/// <c>notifications/initialized</c>, <c>ping</c>, <c>server/discover</c>, and every request
/// other than <c>tools/list</c>, <c>tools/call</c> and <c>subscriptions/listen</c>.
/// </summary>
/// <remarks>
/// <b>Never <c>tools/list</c>, never <c>tools/call</c> and never
/// <c>subscriptions/listen</c>.</b> The engine answers the first from the list built into
/// the binary, passes the second to the background and keeps the third open itself; an
/// implementation handed any of them refuses it with an exception, so a routing mistake is
/// loud. <see cref="RefuseAsync"/> is the one exception.
/// </remarks>
internal interface IHandshake
{
    /// <summary>Answers one client frame at MCP revision <c>2025-11-25</c>, or one that comes before any revision is chosen.</summary>
    /// <param name="frame">The frame exactly as the client sent it, without its newline.</param>
    /// <param name="cancellationToken">Ends the wait when the relay ends.</param>
    /// <returns>The answer's frame, without a newline; or <see langword="null"/> for a notification, which is not answered.</returns>
    Task<byte[]?> AnswerAsync(byte[] frame, CancellationToken cancellationToken);

    /// <summary>Answers one client request at MCP revision <c>2026-07-28</c>, which carries its own metadata.</summary>
    /// <param name="frame">The frame exactly as the client sent it, without its newline.</param>
    /// <param name="cancellationToken">Ends the wait when the relay ends.</param>
    /// <returns>The answer's frame, without a newline; or <see langword="null"/> for a notification, which is not answered.</returns>
    Task<byte[]?> AnswerModernAsync(byte[] frame, CancellationToken cancellationToken);

    /// <summary>
    /// Refuses one client request, of any method, that names a revision with no handshake
    /// and is not what BrowserAI's revision of that kind requires.
    /// </summary>
    /// <param name="frame">The frame exactly as the client sent it, without its newline.</param>
    /// <param name="cancellationToken">Ends the wait when the relay ends.</param>
    /// <returns>The refusal's frame, without a newline.</returns>
    Task<byte[]> RefuseAsync(byte[] frame, CancellationToken cancellationToken);
}
