// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.App.Page;

/// <summary>
/// The writes of the page's own records, each after the one before it. Nobody waits for a slow write, so without this
/// order two writes could share one temporary file, and the older could end last.
/// </summary>
internal sealed class WritesInTurn
{
    private readonly Lock _gate = new();
    private Task _last = Task.CompletedTask;

    /// <summary>The write that was asked for last.</summary>
    public Task Last
    {
        get
        {
            lock (_gate)
            {
                return _last;
            }
        }
    }

    /// <summary>Writes after the write before this one, also when that one failed.</summary>
    public Task Add(Func<Task> write)
    {
        lock (_gate)
        {
            return _last = afterAsync(_last, write);
        }

        // Yields first, so that nothing of a write runs under the lock.
        static async Task afterAsync(Task before, Func<Task> write)
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);
            await write().ConfigureAwait(false);
        }
    }
}
