// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Coordination;

/// <summary>
/// Wakes the background's main loop when something it watches changed, such as a page's tab
/// arriving or leaving.
/// </summary>
internal sealed class CoordinatorInbox : IDisposable
{
    private readonly SemaphoreSlim _arrived = new(0, 1);

    /// <summary>
    /// Completes once the background has been woken after the last wait that saw it. Two wakes before a
    /// wait count as one.
    /// </summary>
    public Task ArrivedAsync(CancellationToken cancellationToken) => _arrived.WaitAsync(cancellationToken);

    /// <summary>Wakes the waiting loop. Does nothing while a wake is pending or after disposal.</summary>
    public void Wake()
    {
        try
        {
            _ = _arrived.Release();
        }
        catch (SemaphoreFullException)
        {
            // A wake is pending already, and the loop's next look sees both.
        }
        catch (ObjectDisposedException)
        {
            // The background has gone: nothing waits.
        }
    }

    /// <inheritdoc />
    public void Dispose() => _arrived.Dispose();
}
