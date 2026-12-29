// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Updates;

namespace BrowserAI.App.Page;

/// <summary>The notice after an update, and the update page's install button.</summary>
internal sealed partial class PageService
{
    private bool _installingNow;

    private UpdateNotice? _notice;

    /// <summary>The one read of the notice's record, and its write after an update.</summary>
    private TaskCompletionSource? _noticeLoaded;

    /// <summary>
    /// Reads the after-update notice's record, and after an update records the new version as one whose notice
    /// waits to be seen. The background calls it as it starts, so that this is written also when no page is
    /// opened before the next start. It waits no longer than <see cref="ProcessBounds.PageReadPatience"/>, because
    /// the background answers nobody before this returns.
    /// </summary>
    public Task PrepareAsync() => InPatienceAsync(EnsureNoticeAsync());

    /// <summary>
    /// Waits for the notice's record, for no longer than <see cref="ProcessBounds.PageReadPatience"/>. A page that
    /// is drawn without it gets the notice in a new state once the record is read.
    /// </summary>
    private async Task WaitForTheNoticeAsync()
    {
        var loading = EnsureNoticeAsync();

        if (!await InPatienceAsync(loading).ConfigureAwait(false))
        {
            _ = pushAfterAsync(loading);
        }

        async Task pushAfterAsync(Task loaded)
        {
            await loaded.ConfigureAwait(false);
            Push();
        }
    }

    /// <summary>Reads the notice's record once; every caller awaits the same read.</summary>
    private Task EnsureNoticeAsync()
    {
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        if (Interlocked.CompareExchange(ref _noticeLoaded, mine, null) is { } loading)
        {
            return loading.Task;
        }

        _ = LoadNoticeAsync(mine);
        return mine.Task;
    }

    private async Task LoadNoticeAsync(TaskCompletionSource loaded)
    {
        // Opening a file holds the thread that asks, and the caller waits for this read only so long.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        try
        {
            var record = await UpdateNoticeFile.ReadAsync(_facts.DataRoot).ConfigureAwait(false);

            // The start after an update. When the record already names this version, its notice was shown.
            if (_firstOccasion is Occasion.AfterUpdate && !string.Equals(record?.Version, _facts.Version, StringComparison.Ordinal))
            {
                record = new UpdateNotice(_facts.Version, Seen: false);

                lock (_gate)
                {
                    _notice = record;
                }

                await WriteNoticeAsync(record).ConfigureAwait(false);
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

    /// <summary>The person has seen what is new: the notice goes from every tab, and the record says so. It never faults.</summary>
    private async Task MarkNoticeSeenAsync()
    {
        await EnsureNoticeAsync().ConfigureAwait(false);

        UpdateNotice seen;

        lock (_gate)
        {
            if (_notice is not { Seen: false } waiting)
            {
                return;
            }

            _notice = seen = waiting with { Seen = true };
        }

        Push();

        // The changelog page waits for this.
        _ = await InPatienceAsync(WriteBehind(() => WriteNoticeAsync(seen))).ConfigureAwait(false);
    }

    private async Task WriteNoticeAsync(UpdateNotice notice)
    {
        try
        {
            await UpdateNoticeFile.WriteAsync(_facts.DataRoot, notice).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            PageServiceLog.NoticeUnwritten(_logger, failure);
        }
    }

    /// <summary>The update page's install button, for the version that the page showed.</summary>
    private bool StartInstallNow(string? version)
    {
        if (version is not { Length: > 0 })
        {
            return false;
        }

        lock (_gate)
        {
            if (_installingNow)
            {
                return true;
            }

            _installingNow = true;

            _notes[PageKind.Update] = new PageNote($"Installing BrowserAI {version}: first a look whether another program is in its way, then every browser closes and every conversation is disconnected.");
        }

        Push();
        _ = Task.Run(() => InstallNowAsync(Holds, version), CancellationToken.None);
        return true;
    }

    private async Task InstallNowAsync(IUpdateHolds holds, string version)
    {
        PageNote? refused;

        try
        {
            // Closing every session takes at most a minute for each, and the hand-over comes after that.
            using var bounded = new CancellationTokenSource(UpdateBudgets.CrashTripwire, _clock);

            refused = await holds.InstallNowAsync(version, bounded.Token).ConfigureAwait(false) is { } why
                ? new PageNote(why)
                : null;
        }
#pragma warning disable CA1031 // An install that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            refused = new PageNote($"BrowserAI {version} was not installed.", failure.Message);
        }

        // Nothing is said about an install that started: the background's own stop tells every tab that,
        // and how to get the page back.
        lock (_gate)
        {
            _installingNow = false;
            _notes[PageKind.Update] = refused;
        }

        Push();
    }
}
