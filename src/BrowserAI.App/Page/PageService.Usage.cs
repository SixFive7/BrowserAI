// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.App.Page;

/// <summary>The processor and memory figures.</summary>
internal sealed partial class PageService
{
    private PageUsage? _usage;

    private readonly UsageWatch _usageWatch;

    /// <summary>Whether a reading is running, so that a slow one is not overtaken by the next.</summary>
    private int _reading;

    internal required IPageUsage Usage { get; init; }

    /// <summary>How often the figures are read while a tab shows them.</summary>
    internal static TimeSpan UsageInterval { get; } = ProcessBounds.PageUsageInterval;

    /// <summary>How far back the CPU and memory charts reach.</summary>
    internal static TimeSpan UsageWindow { get; } = ProcessBounds.PageUsageWindow;

    /// <summary>Whether a page shows the CPU and memory figures.</summary>
    private static bool ShowsUsage(PageKind kind) => kind is PageKind.Status or PageKind.Sessions;

    private PageUsage? LastUsage()
    {
        lock (_gate)
        {
            return _usage;
        }
    }

    /// <summary>
    /// One reading of what BrowserAI's processes use now, sent to every tab that shows it. A reading that is
    /// still running when the next is due is not overtaken. After one that fails, the figures stay as they
    /// were. It never faults.
    /// </summary>
    private async Task ReadUsageAsync()
    {
        if (Interlocked.Exchange(ref _reading, 1) is not 0)
        {
            return;
        }

        try
        {
            PageEvent figures;

            try
            {
                var reading = await Usage.ReadAsync().ConfigureAwait(false);
                PageUsage usage;

                lock (_gate)
                {
                    usage = _usage = PageUsage.Next(_usage, reading, _clock.GetUtcNow(), UsageWindow);
                }

                figures = new PageEvent(PageEvents.Usage, UsageContent.EventData(usage, UsageWindow));
            }
            catch (ObjectDisposedException)
            {
                // The background is going, and its reader with it.
                return;
            }
#pragma warning disable CA1031 // A reading that failed is a line in the log, and the figures stay at the last one.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                PageServiceLog.UsageUnread(_logger, failure);
                return;
            }

            Tabs?.Broadcast(stream => ShowsUsage(stream.Page) ? figures : null);
        }
        finally
        {
            Volatile.Write(ref _reading, 0);
        }
    }
}
