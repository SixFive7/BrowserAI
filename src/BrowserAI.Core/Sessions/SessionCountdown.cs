// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>
/// One open session's idle countdown at one moment, for the updater and the page.
/// </summary>
/// <remarks>
/// It stands in this library because the update core reads it, and the core cannot see the sessions.
/// </remarks>
/// <param name="Directory">The session directory.</param>
/// <param name="Purpose">
/// What its record says it is for, or <c>null</c> when it says nothing.
/// </param>
/// <param name="Visible">Whether its browser has a window this run.</param>
/// <param name="ClosesAt">
/// When its countdown closes the browser if nothing restarts it; <c>null</c> only when it is set to
/// never. In the past once it has run out with no browser up. A moment and not a remaining time, so
/// that a copy read a second ago is still right.
/// </param>
/// <param name="LastActivity">
/// When a call last named it, or the person last used its window.
/// </param>
/// <param name="BrowserIsOpen">
/// Whether a browser is up. A session without one holds an update too, until its countdown runs out.
/// </param>
internal sealed record SessionCountdown(
    string Directory,
    string? Purpose,
    bool Visible,
    DateTimeOffset? ClosesAt,
    DateTimeOffset LastActivity,
    bool BrowserIsOpen)
{
    /// <summary>Whether it is closing now. Its browser counts as open and its countdown as over until the close has ended.</summary>
    public bool Closing { get; init; }
}
