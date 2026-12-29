// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>What a call that names a session found open at its folder.</summary>
internal sealed record ClaimedSession
{
    /// <summary>The session, claimed for the call's connection, or <c>null</c> when none is open here.</summary>
    /// <remarks>The call goes on with this object. Looked up once more, the folder can give another one.</remarks>
    public LiveSession? Live { get; init; }

    /// <summary>Whether its own client had gone, and the call's connection has taken it over.</summary>
    public bool TakenOver { get; init; }

    /// <summary>
    /// The <see cref="SessionRecord.Origin"/> of the session that was open when the call first
    /// looked, or <c>null</c> when none was.
    /// </summary>
    public string? Origin { get; init; }

    /// <summary>Why the call cannot go on, or <c>null</c>.</summary>
    public string? Refusal { get; init; }
}
