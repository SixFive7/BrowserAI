// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.App.Page;

/// <summary>
/// Waits for work that a page can do without, and gives up after a time. The browser's tab stays blank until its page
/// is drawn, and what the work waits for can be busy for minutes.
/// </summary>
internal sealed class PagePatience(TimeProvider clock)
{
    /// <summary>
    /// Waits for no longer than <see cref="ProcessBounds.PageReadPatience"/>, and says whether the work ended in time.
    /// The work goes on.
    /// </summary>
    public Task<bool> EndsInTimeAsync(Task work) => EndsWithinAsync(work, ProcessBounds.PageReadPatience);

    /// <summary>The same with a time of the caller's own.</summary>
    public async Task<bool> EndsWithinAsync(Task work, TimeSpan bound)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (!work.IsCompleted)
        {
            using var ended = new CancellationTokenSource();

            _ = await Task.WhenAny(work, Task.Delay(bound, clock, ended.Token)).ConfigureAwait(false);
            await ended.CancelAsync().ConfigureAwait(false);
        }

        return work.IsCompleted;
    }
}
