// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Proxy;
using BrowserAI.Sessions;
using BrowserAI.Updates;

namespace BrowserAI.Background;

/// <summary>The background's sessions as the update core sees them: each open session's countdown, and a way to close them all.</summary>
/// <param name="host">The sessions.</param>
internal sealed class BackgroundSessions(SessionHost host) : IUpdateSessions
{
    /// <inheritdoc />
    public IReadOnlyList<ListedSession> Countdowns() =>
        [.. host.Sessions.Countdowns().Select(static countdown => new ListedSession(countdown.Directory, countdown.Purpose, countdown.Visible, countdown.ClosesAt, countdown.BrowserIsOpen))];

    /// <inheritdoc />
    /// <remarks>
    /// Closes the sessions and leaves their host alone: when the hand-over to the installer fails, the
    /// background goes on serving, and a disposed host can neither serve nor close its sessions cleanly
    /// later. Each session records the update as the reason, which later refusals and resumes quote.
    /// </remarks>
    public Task CloseAllAsync(CancellationToken cancellationToken) =>
        host.Sessions.CloseEverySessionAsync(SessionCloseCause.Updating).WaitAsync(cancellationToken);
}
