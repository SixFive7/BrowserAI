// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>The last try to install an update, and how long its version waits when it installed nothing.</summary>
internal sealed partial class BackgroundUpdates
{
    /// <summary>The last try to install an update, of this run or of one before it, as far as it is known.</summary>
    private UpdateTry? _lastTry;

    /// <summary>When a hand-over of this run last threw, and what it said, for the page.</summary>
    private (DateTimeOffset At, string Why)? _handOverFailure;

    /// <summary>
    /// Until when the held version is not installed unasked, because its last try installed nothing, or
    /// <see langword="null"/>. Under <see cref="_gate"/>.
    /// </summary>
    private DateTimeOffset? WaitAfterTheLastTry(DateTimeOffset now) =>
        _held is { } held && _lastTry is { } last && last.IsOf(held.Version) ? last.WaitsUntil(now) : null;

    /// <summary>
    /// The last try of the held version, or, with nothing held, the last hand-over of this run that
    /// failed: what the page says of it. Under <see cref="_gate"/>.
    /// </summary>
    /// <remarks>
    /// That a try is still recorded says that it failed: the start after one that installed removes the
    /// record. A try later than now is a clock that was set back, and says nothing.
    /// </remarks>
    private FailedUpdateTry? LastFailure(DateTimeOffset now)
    {
        if (_phase is Phase.Installing || _lastTry is not { } last || last.At > now)
        {
            return null;
        }

        var why = _handOverFailure is { } failure && failure.At == last.At ? failure.Why : null;

        return (_held is { } held ? last.IsOf(held.Version) : why is not null)
            ? new FailedUpdateTry(last.Version, last.At, why, UpdateToasts.VelopackLogFor(_install.PackId!))
            : null;
    }

    /// <summary>
    /// Reads the last try an earlier run recorded, and removes the record when it is about the version
    /// that runs now: that one installed.
    /// </summary>
    /// <remarks>
    /// A record that cannot be read makes nothing wait, so it can never keep an update away for good. It
    /// costs one try too soon.
    /// </remarks>
    private async Task ReadTheLastTryAsync()
    {
        var reading = await _tries.ReadAsync().ConfigureAwait(false);

        if (reading.Unreadable is { } why)
        {
            BackgroundUpdateLog.LastTryUnreadable(_logger, _tries.Where, why);
            return;
        }

        if (reading.Last is not { } last)
        {
            return;
        }

        if (AfterUpdate.Judge(last.Version, _install.Version) is not AfterUpdateOutcome.Installed)
        {
            lock (_gate)
            {
                _lastTry = last;
            }

            return;
        }

        try
        {
            await _tries.ForgetAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A record that stays is about the version that runs now, which nothing holds; it is a log line.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.LastTryNotRemoved(_logger, _tries.Where, failure.Message);
        }
    }

    /// <summary>Counts a try of a version now, in memory.</summary>
    private UpdateTry CountATry(string version)
    {
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            _lastTry = UpdateTry.After(_lastTry, version, now);
            return _lastTry;
        }
    }

    /// <summary>
    /// Records a try before the package is handed over, because the hand-over ends this process. A
    /// record that cannot be written stops nothing.
    /// </summary>
    private async Task RecordATryAsync(string version)
    {
        var made = CountATry(version);

        try
        {
            await _tries.WriteAsync(made).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The relays have ended by now, so whatever keeps the record from being written must not keep the update from its hand-over.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.LastTryUnwritable(_logger, _tries.Where, failure.Message);
        }
    }

    /// <summary>Whether the last try that is known makes a version wait now.</summary>
    private bool WaitsAlready(string version)
    {
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            return _lastTry is { } last && last.IsOf(version) && last.WaitsUntil(now) is not null;
        }
    }
}
