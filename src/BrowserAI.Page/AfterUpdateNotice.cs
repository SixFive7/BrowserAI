// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Page;

/// <summary>The notice that BrowserAI was updated, which the home shows until the person has seen what is new.</summary>
/// <param name="facts">The version that runs, and the data root that has the notice's record.</param>
/// <param name="afterAnUpdate">Whether the background started after an update.</param>
/// <param name="patience">How long a page waits for the record.</param>
/// <param name="writes">The writes of the page's own records.</param>
/// <param name="logger">The page's log.</param>
/// <param name="push">Sends every tab a new state.</param>
internal sealed class AfterUpdateNotice(PageFacts facts, bool afterAnUpdate, PagePatience patience, WritesInTurn writes, ILogger logger, Action push)
{
    private readonly Lock _gate = new();
    private UpdateNotice? _notice;

    /// <summary>The one read of the notice's record, and its write after an update.</summary>
    private TaskCompletionSource? _loaded;

    /// <summary>The version whose notice waits to be seen, or <see langword="null"/>.</summary>
    public string? Waiting
    {
        get
        {
            lock (_gate)
            {
                return _notice is { Seen: false } waiting && string.Equals(waiting.Version, facts.Version, StringComparison.Ordinal) ? waiting.Version : null;
            }
        }
    }

    /// <summary>
    /// The read of the notice's record that has begun, with its write after an update, or a finished task before
    /// that. The write stands outside the turn of the page's other writes, so that a slow one holds up no click.
    /// </summary>
    public Task Loading => Volatile.Read(ref _loaded)?.Task ?? Task.CompletedTask;

    /// <summary>
    /// Waits for the notice's record, for no longer than <see cref="ProcessBounds.PageReadPatience"/>. A page that
    /// is drawn without it gets the notice in a new state once the record is read.
    /// </summary>
    public async Task WaitAsync()
    {
        var loading = LoadAsync();

        if (!await patience.EndsInTimeAsync(loading).ConfigureAwait(false))
        {
            _ = pushAfterAsync(loading);
        }

        async Task pushAfterAsync(Task loaded)
        {
            await loaded.ConfigureAwait(false);
            push();
        }
    }

    /// <summary>
    /// Reads the notice's record once, and after an update records the new version as one whose notice waits to be
    /// seen. Every caller awaits the same read.
    /// </summary>
    public Task LoadAsync()
    {
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        if (Interlocked.CompareExchange(ref _loaded, mine, null) is { } loading)
        {
            return loading.Task;
        }

        _ = LoadAsync(mine);
        return mine.Task;
    }

    /// <summary>The person has seen what is new: the notice goes from every tab, and the record says so. It never faults.</summary>
    public async Task MarkSeenAsync()
    {
        await LoadAsync().ConfigureAwait(false);

        UpdateNotice seen;

        lock (_gate)
        {
            if (_notice is not { Seen: false } waiting)
            {
                return;
            }

            _notice = seen = waiting with { Seen = true };
        }

        push();

        // The changelog page waits for this.
        _ = await patience.EndsInTimeAsync(writes.Add(() => WriteAsync(seen))).ConfigureAwait(false);
    }

    private async Task LoadAsync(TaskCompletionSource loaded)
    {
        // Opening a file holds the thread that asks, and the caller waits for this read only so long.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        try
        {
            var record = await UpdateNoticeFile.ReadAsync(facts.DataRoot).ConfigureAwait(false);

            // The start after an update. When the record already names this version, its notice was shown.
            if (afterAnUpdate && !string.Equals(record?.Version, facts.Version, StringComparison.Ordinal))
            {
                record = new UpdateNotice(facts.Version, Seen: false);

                lock (_gate)
                {
                    _notice = record;
                }

                await WriteAsync(record).ConfigureAwait(false);
            }

            lock (_gate)
            {
                _notice = record;
            }
        }
        finally
        {
            _ = loaded.TrySetResult();
        }
    }

    private async Task WriteAsync(UpdateNotice notice)
    {
        try
        {
            await UpdateNoticeFile.WriteAsync(facts.DataRoot, notice).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            PageServiceLog.NoticeUnwritten(logger, failure);
        }
    }
}
