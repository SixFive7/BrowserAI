// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Page;

namespace BrowserAI.Tests.Harness;

/// <summary>A memory of the page's listener that lasts as long as the test.</summary>
internal sealed class PageListenerMemoryInProcess : IPageListenerMemory
{
    private readonly Lock _gate = new();
    private PageListenerRecall _recall = new(null, 0);

    /// <inheritdoc />
    public Task<PageListenerRecall> ReadAsync()
    {
        lock (_gate)
        {
            return Task.FromResult(_recall);
        }
    }

    /// <inheritdoc />
    public Task WriteAsync(int port, int tab, string name)
    {
        lock (_gate)
        {
            _recall = new PageListenerRecall(port, tab, name);
        }

        return Task.CompletedTask;
    }
}
