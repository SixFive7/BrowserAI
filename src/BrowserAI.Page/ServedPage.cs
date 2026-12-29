// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Page;

/// <summary>One listener and its tabs, started together and stopped together.</summary>
internal sealed class ServedPage : IAsyncDisposable
{
    private ServedPage(PageTabs tabs, PageListener listener)
    {
        Tabs = tabs;
        Listener = listener;
    }

    public PageListener Listener { get; }

    public PageTabs Tabs { get; }

    /// <summary>The timer of the watch, which runs for as long as the listener is up.</summary>
    public ITimer? HoldsWatch { get; set; }

    public static async Task<ServedPage> StartAsync(IPageRoutes routes, TimeProvider clock, ILogger logger, PageListenerRecall recall)
    {
        PageListener? listener = null;

        try
        {
            listener = await PageListener.StartAsync(routes, clock, logger, recall.Port ?? 0, recall.Name).ConfigureAwait(false);

            var served = new ServedPage(new PageTabs(recall.Tab), listener);
            listener = null;
            return served;
        }
        finally
        {
            if (listener is not null)
            {
                await listener.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        HoldsWatch?.Dispose();
        await Listener.DisposeAsync().ConfigureAwait(false);
    }
}
