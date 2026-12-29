// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics.CodeAnalysis;
using BrowserAI.Hosting;

namespace BrowserAI.Updates;

/// <summary>When the update source is asked, and the download of what it offers.</summary>
internal sealed partial class BackgroundUpdates
{
    /// <summary>When the last check began, as this run recorded it or found it recorded.</summary>
    private DateTimeOffset? _lastCheck;

    /// <summary>
    /// Whether this build checks at all, said once in the log when it does not: not installed, an
    /// update source that was refused, or a pre-release build whose source is a URL and no folder.
    /// </summary>
    private bool MayCheck([NotNullWhen(true)] out UpdateSource? source)
    {
        source = _source.Source;

        if (!_install.IsInstalled)
        {
            BackgroundUpdateLog.NotInstalled(_logger);
            return false;
        }

        if (source is null)
        {
            BackgroundUpdateLog.SourceRefused(_logger, _source.Refusal ?? "the background was given no reading of its arguments");
            return false;
        }

        if (BuildVersion.HasPreReleaseSuffix(_install.Version) && !source.IsFolder)
        {
            BackgroundUpdateLog.PreReleaseNeverChecksAUrl(_logger, _install.Version, source.Feed.ManifestUrl);
            return false;
        }

        return true;
    }

    /// <summary>When the first check of this run is due, said in the log with the reason.</summary>
    private async Task<DateTimeOffset> FirstCheckDueAsync()
    {
        var reading = await _stamp.ReadAsync().ConfigureAwait(false);
        var now = _clock.GetUtcNow();

        if (reading.Unreadable is { } why)
        {
            BackgroundUpdateLog.FirstCheckUnreadable(_logger, _stamp.Where, why);
            return now;
        }

        if (reading.At is not { } last)
        {
            BackgroundUpdateLog.FirstCheckNoRecord(_logger, _stamp.Where);
            return now;
        }

        if (last > now)
        {
            BackgroundUpdateLog.FirstCheckRecordAhead(_logger, _stamp.Where, last);
            return now;
        }

        // An earlier run's check is the last check until this run makes one.
        lock (_gate)
        {
            _lastCheck ??= last;
        }

        var due = last + CheckInterval;

        if (due <= now)
        {
            BackgroundUpdateLog.FirstCheckRecordOld(_logger, last, CheckInterval.TotalMinutes);
            return now;
        }

        BackgroundUpdateLog.FirstCheckLater(_logger, last, due);
        return due;
    }

    /// <summary>Arms the check timer for a moment, or not at all once the update installs.</summary>
    private void ArmCheck(DateTimeOffset due)
    {
        lock (_gate)
        {
            if (_disposed || _phase is Phase.Installing)
            {
                return;
            }

            // Never longer than the interval, because the clock may have been set back since the moment was
            // worked out.
            var wait = due - _clock.GetUtcNow();
            Arm(_checkTimer, wait <= TimeSpan.Zero ? TimeSpan.Zero : wait < CheckInterval ? wait : CheckInterval);
        }
    }

    /// <summary>The check timer's callback.</summary>
    private void OnCheckDue() => _ = RunPassAsync();

    /// <summary>One check, and the download it may lead to. Never two at once, and none once the update installs. Never faults.</summary>
    private async Task RunPassAsync()
    {
        IBackgroundUpdateClient? client;

        lock (_gate)
        {
            if (_disposed || _passRunning || _phase is Phase.Installing || _client is null)
            {
                return;
            }

            _passRunning = true;
            client = _client;
        }

        var started = _clock.GetUtcNow();

        try
        {
            await RecordCheckAsync(started).ConfigureAwait(false);
            await PassAsync(client).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_ending.IsCancellationRequested)
        {
            // The background is going down, and the pass was abandoned on purpose.
        }
#pragma warning disable CA1031 // The pass is a callback of the core's clock: a failure is a log line and the next check, never a crash of the background.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.PassFailed(_logger, CheckInterval.TotalMinutes, failure);
        }
        finally
        {
            lock (_gate)
            {
                _passRunning = false;
                _downloading = null;
                _silent = false;
            }

            ArmCheck(started + CheckInterval);
            ScheduleTick();
        }
    }

    /// <summary>
    /// Records that a check starts now, before it asks anything, so that a check the process dies in
    /// counts too and a restart does not check again at once. A record that cannot be written is a
    /// warning.
    /// </summary>
    private async Task RecordCheckAsync(DateTimeOffset at)
    {
        // Kept for the page whether or not the record below can be written.
        lock (_gate)
        {
            _lastCheck = at;
        }

        try
        {
            await _stamp.WriteAsync(at).ConfigureAwait(false);
        }
        catch (IOException failure)
        {
            BackgroundUpdateLog.StampUnwritable(_logger, _stamp.Where, CheckInterval.TotalMinutes, failure.Message);
        }
        catch (UnauthorizedAccessException failure)
        {
            BackgroundUpdateLog.StampUnwritable(_logger, _stamp.Where, CheckInterval.TotalMinutes, failure.Message);
        }
    }

    /// <summary>Asks the source, and downloads what it offers when the core may hold it.</summary>
    private async Task PassAsync(IBackgroundUpdateClient client)
    {
        BackgroundUpdateLog.Checking(_logger, client.ManifestUrl);

        UpdateCandidate? candidate;

        try
        {
            // Bounded by waiting and not by the token: Velopack's own check takes none. An abandoned check
            // writes nothing but the staging id.
            candidate = await client.CheckAsync(_ending).WaitAsync(UpdateBudgets.CheckBudget, _clock, _ending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            BackgroundUpdateLog.CheckTimedOut(_logger, UpdateBudgets.CheckBudget.TotalMinutes);
            return;
        }

        if (candidate is null)
        {
            BackgroundUpdateLog.NothingAvailable(_logger, client.ManifestUrl);
            return;
        }

        BackgroundUpdateLog.Found(_logger, candidate.Version, candidate.PackId ?? "none", candidate.DeltaCount, candidate.FullPackageSize);

        if (!Admit(candidate))
        {
            return;
        }

        bool busy;

        lock (_gate)
        {
            if (_held is { } held && string.Equals(held.Version, candidate.Version, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            busy = _phase is Phase.Asking or Phase.Installing;

            if (!busy)
            {
                _downloading = candidate.Version;
            }
        }

        if (busy)
        {
            BackgroundUpdateLog.FoundWhileBusy(_logger, candidate.Version);
            return;
        }

        var downloaded = false;

        try
        {
            downloaded = await DownloadAsync(client, candidate).ConfigureAwait(false);
        }
        finally
        {
            // Still marked as downloading until what is on disk is held, because the package held before may be
            // gone from it: the end of the pass takes the mark away.
            if (downloaded)
            {
                // The install is changed already: Velopack 1.2.161 rewrites Update.exe at the end of a download
                // and deletes every other package, the installed version's own included.
                BackgroundUpdateLog.Staged(_logger, candidate.Version);
                Hold(candidate);
            }
            else
            {
                HoldWhatIsOnDisk(client, atStart: false);
            }
        }
    }

    /// <summary>Downloads a candidate within the absolute and the stall bound. Answers whether the package is on disk.</summary>
    private async Task<bool> DownloadAsync(IBackgroundUpdateClient client, UpdateCandidate candidate)
    {
        using var deadlines = new DownloadDeadlines(_clock, UpdateBudgets.AbsoluteBudget, UpdateBudgets.StallBudget, _ending);
        var reported = -1;

        void onProgress(int percent)
        {
            // Without this reset the stall bound is a second absolute one.
            deadlines.Progressed();

            var decile = percent / 10;

            if (decile > reported)
            {
                reported = decile;
                BackgroundUpdateLog.DownloadProgress(_logger, candidate.Version, percent);
            }
        }

        try
        {
            await client.DownloadAsync(candidate, onProgress, deadlines.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (deadlines.Expired is { } why && !_ending.IsCancellationRequested)
        {
            BackgroundUpdateLog.DownloadAbandoned(_logger, candidate.Version, why);
            return false;
        }
    }

    /// <summary>Whether a candidate may be downloaded, held or applied: only the installed pack. A refusal is a log line.</summary>
    private bool Admit(UpdateCandidate candidate)
    {
        if (candidate.PackId is null
            || _install.PackId is null
            || !string.Equals(candidate.PackId, _install.PackId, StringComparison.OrdinalIgnoreCase))
        {
            BackgroundUpdateLog.ForeignPackage(_logger, candidate.Version, candidate.PackId ?? "none", _install.PackId ?? "none");
            return false;
        }

        return true;
    }

    /// <summary>Two bounds on one download, on the core's clock.</summary>
    private sealed class DownloadDeadlines : IDisposable
    {
        private readonly CancellationTokenSource _source;
        private readonly ITimer _absolute;
        private readonly ITimer _stall;
        private readonly TimeSpan _stallAfter;
        private string? _expired;

        /// <summary>Arms both bounds.</summary>
        /// <param name="clock">The core's clock.</param>
        /// <param name="absolute">The whole download, however fast it goes.</param>
        /// <param name="stall">How long it may make no progress.</param>
        /// <param name="ending">Cancelled when the background goes down.</param>
        public DownloadDeadlines(TimeProvider clock, TimeSpan absolute, TimeSpan stall, CancellationToken ending)
        {
            _source = CancellationTokenSource.CreateLinkedTokenSource(ending);
            Token = _source.Token;
            _stallAfter = stall;
            _absolute = clock.CreateTimer(static state => ((DownloadDeadlines)state!).Expire("its absolute budget ran out"), this, absolute, Timeout.InfiniteTimeSpan);
            _stall = clock.CreateTimer(static state => ((DownloadDeadlines)state!).Expire("it made no progress for the length of its stall budget"), this, stall, Timeout.InfiniteTimeSpan);
        }

        /// <summary>What the download is handed.</summary>
        public CancellationToken Token { get; }

        /// <summary>Which bound ran out, or <see langword="null"/>.</summary>
        public string? Expired => Volatile.Read(ref _expired);

        /// <summary>The download moved: the stall bound starts again.</summary>
        public void Progressed() => Arm(_stall, _stallAfter);

        /// <inheritdoc />
        public void Dispose()
        {
            _absolute.Dispose();
            _stall.Dispose();
            _source.Dispose();
        }

        /// <summary>One bound ran out: the download is cancelled once.</summary>
        private void Expire(string why)
        {
            if (Interlocked.CompareExchange(ref _expired, why, null) is not null)
            {
                return;
            }

            try
            {
                _source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The download had finished and the bounds were disposed under it.
            }
        }
    }
}
