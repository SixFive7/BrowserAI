// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>Whether a connection may drive a session.</summary>
internal enum SessionClaim
{
    /// <summary>
    /// The session is attached to this connection. Or this connection's client has gone and nobody
    /// drives the session: then the call goes on and the session stays nobody's.
    /// </summary>
    Attached,

    /// <summary>Its client had gone, and this connection has taken it over.</summary>
    TakenOver,

    /// <summary>Another connection that is still open drives it.</summary>
    HeldElsewhere,

    /// <summary>It is being let go. To a caller it is a session nobody holds.</summary>
    Releasing,
}
