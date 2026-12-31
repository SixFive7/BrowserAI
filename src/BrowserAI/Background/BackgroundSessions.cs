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
    public IReadOnlyList<SessionCountdown> Countdowns() => host.Sessions.Countdowns();

    /// <inheritdoc />
    public int RunningCalls => host.SlowCalls.Running;

    /// <inheritdoc />
    /// <remarks>
    /// Closes the sessions and leaves their host alone: when the hand-over to the installer fails, the
    /// background goes on serving, and a disposed host can neither serve nor close its sessions cleanly
    /// later. Each session records the update as the reason, which later refusals and resumes quote. A call that is
    /// opening a session goes on without its client, so none is published from then on, and this waits for it too.
    /// </remarks>
    public async Task CloseAllAsync(CancellationToken cancellationToken)
    {
        try
        {
            await host.Sessions.CloseEverySessionAsync(SessionCloseCause.Updating, opensNoOther: true).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Those that an earlier install or a sign-out took, also when one of the others could not be closed.
            await Task.WhenAll(host.Sessions.WaitForEveryCloseAsync(), host.Sessions.WaitForEveryOpeningAsync()).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void OpenAgain() => host.Sessions.OpenAgain();
}
