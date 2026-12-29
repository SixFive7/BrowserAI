// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Page;

/// <summary>The notice that BrowserAI was updated, which the home shows until the person has seen what is new.</summary>
/// <param name="facts">The version that runs, and the data root that has the notice's record.</param>
/// <param name="afterAnUpdate">Whether the background started after an update.</param>
/// <param name="patience">How long a page waits for the record.</param>
/// <param name="logger">The page's log.</param>
/// <param name="push">Sends every tab a new state.</param>
internal sealed class AfterUpdateNotice(PageFacts facts, bool afterAnUpdate, PagePatience patience, ILogger logger, Action push)
{
    private readonly Lock _gate = new();

    /// <summary>
    /// The work on the notice's record. It has a turn of its own beside the page's other records, so that a slow write
    /// after an update holds up no click.
    /// </summary>
    private readonly WritesInTurn _record = new();

    private UpdateNotice? _notice;

    /// <summary>The one read of the notice's record, with its write after an update.</summary>
    private Task? _loaded;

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

    /// <summary>The work on the notice's record that was asked for last, which a background that stops waits for.</summary>
    public Task LastWork => _record.Last;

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
        lock (_gate)
        {
            return _loaded ??= _record.Add(ReadAsync);
        }
    }

    /// <summary>
    /// The person has seen what is new: the notice goes from every tab, and the record says so. It waits no longer than
    /// <see cref="ProcessBounds.PageReadPatience"/>, and never faults.
    /// </summary>
    public Task MarkSeenAsync()
    {
        // In turn behind the read, and before this returns, so that a background that stops now waits for both.
        _ = LoadAsync();
        return patience.EndsInTimeAsync(_record.Add(SetSeenAsync));
    }

    private async Task SetSeenAsync()
    {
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
        await WriteAsync(seen).ConfigureAwait(false);
    }

    private async Task ReadAsync()
    {
        var record = await UpdateNoticeFile.ReadAsync(facts.DataRoot).ConfigureAwait(false);
        var isNew = afterAnUpdate && !string.Equals(record?.Version, facts.Version, StringComparison.Ordinal);

        // The start after an update. When the record already names this version, its notice was shown.
        if (isNew)
        {
            record = new UpdateNotice(facts.Version, Seen: false);
        }

        lock (_gate)
        {
            _notice = record;
        }

        if (isNew)
        {
            await WriteAsync(record!).ConfigureAwait(false);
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
