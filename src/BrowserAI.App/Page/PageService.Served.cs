// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>One listener with its tabs.</summary>
internal sealed partial class PageService
{
    /// <summary>One listener and its tabs, started together and stopped together.</summary>
    private sealed class Served : IAsyncDisposable
    {
        private Served(PageTabs tabs, PageListener listener)
        {
            Tabs = tabs;
            Listener = listener;
        }

        public PageListener Listener { get; }

        public PageTabs Tabs { get; }

        public ITimer? HoldsWatch { get; set; }

        public static async Task<Served> StartAsync(IPageRoutes routes, TimeProvider clock, TimeSpan linger, Action wake, ILogger logger, PageListenerRecall recall)
        {
            var tabs = new PageTabs(clock, linger, wake, recall.Tab);

            try
            {
                return new Served(tabs, await PageListener.StartAsync(routes, clock, logger, recall.Port ?? 0, recall.Name).ConfigureAwait(false));
            }
            catch
            {
                tabs.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            HoldsWatch?.Dispose();
            await Listener.DisposeAsync().ConfigureAwait(false);
            Tabs.Dispose();
        }
    }
}
