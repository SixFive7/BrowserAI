// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Page;

/// <summary>One listener and its tabs, started together and stopped together.</summary>
internal sealed class ServedPage : IAsyncDisposable
{
    public required PageListener Listener { get; init; }

    public required PageTabs Tabs { get; init; }

    /// <summary>The timer of the watch, which runs for as long as the listener is up.</summary>
    public ITimer? HoldsWatch { get; set; }

    public static async Task<ServedPage> StartAsync(IPageRoutes routes, TimeProvider clock, ILogger logger, PageListenerRecall recall, TimeSpan? stopBound) => new()
    {
        Tabs = new PageTabs(recall.Tab),
        Listener = await PageListener.StartAsync(routes, clock, logger, recall.Port ?? 0, recall.Name, stopBound).ConfigureAwait(false),
    };

    public async ValueTask DisposeAsync()
    {
        HoldsWatch?.Dispose();
        await Listener.DisposeAsync().ConfigureAwait(false);
    }
}
