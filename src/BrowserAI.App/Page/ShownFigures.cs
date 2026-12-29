// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>
/// The processor and memory figures that the page shows. They are read when a page is drawn, and at an interval for as
/// long as an open tab shows them.
/// </summary>
internal sealed class ShownFigures : IDisposable
{
    private readonly Lock _gate = new();
    private readonly IPageUsage _source;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Action<PageEvent> _send;
    private readonly UsageWatch _watch;

    private PageUsage? _usage;

    /// <summary>Whether a reading is running, so that a slow one is not overtaken by the next.</summary>
    private int _reading;

    /// <param name="source">What BrowserAI's processes use.</param>
    /// <param name="clock">The page's clock.</param>
    /// <param name="logger">The page's log.</param>
    /// <param name="send">Sends the figures to every tab that shows them.</param>
    public ShownFigures(IPageUsage source, TimeProvider clock, ILogger logger, Action<PageEvent> send)
    {
        _source = source;
        _clock = clock;
        _logger = logger;
        _send = send;
        _watch = new UsageWatch(clock, PageService.UsageInterval, () => _ = ReadAsync());
    }

    public PageUsage? Last
    {
        get
        {
            lock (_gate)
            {
                return _usage;
            }
        }
    }

    /// <summary>Whether a page shows the CPU and memory figures.</summary>
    public static bool AreOn(PageKind kind) => kind is PageKind.Status or PageKind.Sessions;

    /// <summary>A tab that shows the figures connected.</summary>
    public void TabArrived() => _watch.TabArrived();

    /// <summary>A tab that shows the figures left.</summary>
    public void TabLeft() => _watch.TabLeft();

    /// <summary>
    /// One reading of what BrowserAI's processes use now, sent to every tab that shows it. A reading that is
    /// still running when the next is due is not overtaken. After one that fails, the figures stay as they
    /// were. It never faults.
    /// </summary>
    public async Task ReadAsync()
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
                var reading = await _source.ReadAsync().ConfigureAwait(false);
                PageUsage usage;

                lock (_gate)
                {
                    usage = _usage = PageUsage.Next(_usage, reading, _clock.GetUtcNow(), PageService.UsageWindow);
                }

                figures = new PageEvent(PageEvents.Usage, UsageContent.EventData(usage, PageService.UsageWindow));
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

            _send(figures);
        }
        finally
        {
            Volatile.Write(ref _reading, 0);
        }
    }

    public void Dispose() => _watch.Dispose();
}
