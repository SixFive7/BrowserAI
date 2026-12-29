// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>
/// What <see cref="CanonicalPath.Of"/> made of a path: refused, canonical, or canonical with a
/// reason why it could not be verified.
/// </summary>
internal sealed record PathVerdict
{
    /// <summary>The file system's own spelling. Set unless <see cref="Refusal"/> is.</summary>
    public string? Canonical { get; init; }

    /// <summary>Why the path was refused, or <c>null</c>.</summary>
    /// <remarks>
    /// A whole <see cref="SessionErrors"/> sentence for a path a caller named, and only a clause
    /// for a stored one.
    /// </remarks>
    public string? Refusal { get; init; }

    /// <summary>
    /// Why the spelling could not be verified, or <c>null</c>. Set only beside a
    /// <see cref="Canonical"/>.
    /// </summary>
    public string? Unestablished { get; init; }
}
