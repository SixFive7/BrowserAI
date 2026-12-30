// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Page;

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

    /// <summary>When <see cref="_usage"/> was read, by the clock's own count, which goes on when the time of day is set.</summary>
    private long _readAt;

    /// <summary>
    /// Whether <see cref="_usage"/> is from before a time in which nothing was read. The next reading compares with it,
    /// and no page shows it.
    /// </summary>
    private bool _outdated;

    /// <summary>The reading that runs, so that a slow one is not overtaken by the next, or <see langword="null"/>.</summary>
    private TaskCompletionSource? _running;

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

    /// <summary>The figures to show, or <see langword="null"/> while there are none of now.</summary>
    public PageUsage? Last
    {
        get
        {
            lock (_gate)
            {
                return _outdated ? null : _usage;
            }
        }
    }

    /// <summary>Whether a page shows the CPU and memory figures.</summary>
    public static bool AreOn(PageKind kind) => kind is PageKind.Status or PageKind.Sessions;

    /// <summary>Has the figures read at the interval for a tab that shows them, for as long as something is sent to it.</summary>
    public void ReadFor(TabStream tab)
    {
        ArgumentNullException.ThrowIfNull(tab);

        _watch.TabArrived();

        _ = tab.Over.ContinueWith(
            static (_, watch) => ((UsageWatch)watch!).TabLeft(),
            _watch,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Reads the figures for a page that is drawn or connects, unless the last ones are of now. While no tab shows them
    /// nothing is read, so the last ones can be hours old: from here on they are not shown any more.
    /// </summary>
    public Task ReadForAPageAsync()
    {
        var kept = _watch.Runs;

        lock (_gate)
        {
            if (_usage is not null && _clock.GetElapsedTime(_readAt) < PageService.UsageInterval)
            {
                return Task.CompletedTask;
            }

            _outdated |= !kept;
        }

        return ReadAsync();
    }

    /// <summary>
    /// One reading of what BrowserAI's processes use now, sent to every tab that shows it. Who asks while one runs
    /// waits for that one. After one that fails, the figures stay as they were. It never faults.
    /// </summary>
    public Task ReadAsync()
    {
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        if (Interlocked.CompareExchange(ref _running, mine, null) is { } running)
        {
            return running.Task;
        }

        return ReadAsync(mine);
    }

    private async Task ReadAsync(TaskCompletionSource mine)
    {
        try
        {
            PageEvent figures;

            try
            {
                var reading = await _source.ReadAsync().ConfigureAwait(false);
                PageUsage usage;

                lock (_gate)
                {
                    var count = _clock.GetTimestamp();
                    var now = _clock.GetUtcNow();

                    usage = _usage = PageUsage.Next(_usage?.MovedTo(now - _clock.GetElapsedTime(_readAt, count)), reading, now, PageService.UsageWindow);
                    _readAt = count;
                    _outdated = false;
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
            Volatile.Write(ref _running, null);
            mine.SetResult();
        }
    }

    public void Dispose() => _watch.Dispose();
}
