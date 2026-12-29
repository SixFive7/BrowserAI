// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>The install: the way in without a question, ending what runs, and the hand-over to <c>Update.exe</c>.</summary>
internal sealed partial class BackgroundUpdates
{
    /// <summary>Which way an install began.</summary>
    private enum InstallRoute
    {
        /// <summary>Every relay said yes.</summary>
        Agreed,

        /// <summary>Nothing held it and no relay was connected to ask.</summary>
        Unasked,

        /// <summary>The person chose <i>Install now</i>.</summary>
        Person,
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// With another program in the way nothing ends, and the answer names the program and what it has
    /// open. The same goes for a session in the program folder, and for a look that did not get to its
    /// end.
    /// </para>
    /// <para>
    /// Every relay ends first and then every session closes, so that no client can open a session while
    /// the others close.
    /// </para>
    /// <para>
    /// Once begun it runs to the end, and <paramref name="cancellationToken"/> ends only the caller's
    /// wait: an install stopped half way would leave the relays ended and the update not installed.
    /// </para>
    /// </remarks>
    public async Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);

        UpdateCandidate? candidate = null;
        IBackgroundUpdateClient? client = null;
        Attempt? superseded = null;
        string? refusal;

        lock (_gate)
        {
            refusal = WhyNotNow(version);
        }

        if (refusal is null && await LookForAProgramInTheWayAsync(version).WaitAsync(cancellationToken).ConfigureAwait(false) is { } blocking)
        {
            refusal = WhyInTheWay(blocking, version);
        }

        lock (_gate)
        {
            // Asked again, because anything may have changed while the look was made.
            refusal ??= WhyNotNow(version);

            if (refusal is null)
            {
                candidate = _held;
                client = _client;
                superseded = _attempt;
                _attempt = null;
                _phase = Phase.Installing;
            }
        }

        if (refusal is not null || candidate is null || client is null)
        {
            refusal ??= "No update is downloaded and waiting, so there is nothing to install.";
            BackgroundUpdateLog.InstallNowRefused(_logger, version, refusal);
            return refusal;
        }

        superseded?.Dispose();
        Arm(_checkTimer, Timeout.InfiniteTimeSpan);
        BackgroundUpdateLog.InstallingNow(_logger, candidate.Version);

        return await InstallAsync(candidate, client, InstallRoute.Person).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Why the person's install-now cannot start, as one sentence, or <see langword="null"/>. Under <see cref="_gate"/>.</summary>
    private string? WhyNotNow(string version)
    {
        // No tab hears this one, because the background disposes its page first. It keeps a click that raced
        // the stop from reaching a disposed client, and it is in the log.
        if (_disposed)
        {
            return "BrowserAI is shutting down, so it installs nothing now.";
        }

        // The phase is Installing only while a package is held.
        if (_phase is Phase.Installing)
        {
            return $"BrowserAI is already installing update {_held!.Version}.";
        }

        if (_held is not { } held || _client is null)
        {
            return "No update is downloaded and waiting, so there is nothing to install.";
        }

        // No word on reloading: every open tab is sent the new version by itself.
        if (!string.Equals(held.Version, version, StringComparison.OrdinalIgnoreCase))
        {
            // Nor on what the page shows: this note stays until the next Install now, so that would go false.
            return $"The update waiting is {held.Version}, not {version}, so nothing was installed.";
        }

        return _downloading is { } newer
            ? $"BrowserAI is downloading update {newer}, so try again once the download has finished."
            : null;
    }

    /// <summary>
    /// Begins an install that asks nobody, unless an app connected or is connecting since the relays were
    /// read. Its relay's arrival brings the next look.
    /// </summary>
    private bool TakesTheInstall(UpdateCandidate candidate)
    {
        if (!_relays.TryCloseToNewcomers([]))
        {
            BackgroundUpdateLog.AnAppConnects(_logger, candidate.Version);
            return false;
        }

        bool begins;
        bool installing;

        lock (_gate)
        {
            begins = !_disposed && _phase is Phase.Held && ReferenceEquals(_held, candidate);

            if (begins)
            {
                _phase = Phase.Installing;
            }

            installing = _phase is Phase.Installing;
        }

        if (!installing)
        {
            _relays.OpenToNewcomers();
        }

        return begins;
    }

    /// <summary>Ends the relays, closes the sessions when the person asked, and hands over. Answers why the package was not handed over, or <see langword="null"/>.</summary>
    private async Task<string?> InstallAsync(UpdateCandidate candidate, IBackgroundUpdateClient client, InstallRoute route)
    {
        var version = candidate.Version;

        // Before any relay is told to end: the relays that end below are the ones connected now, so one that
        // connected after them would meet the exit untold.
        _installing(true);

        try
        {
            // What the relays need is kept before they end, for the installed toast.
            if (route is InstallRoute.Person)
            {
                _ = _relays.TryCloseToNewcomers(agreed: null);
                await KeepWhatTheRelaysNeedAsync(version).ConfigureAwait(false);
                await EndRelaysAsync(version, now: true).ConfigureAwait(false);
                await CloseSessionsAsync().ConfigureAwait(false);
                await RaiseInstallingIfItWaitedAsync(version).ConfigureAwait(false);
            }
            else
            {
                await RaiseInstallingIfItWaitedAsync(version).ConfigureAwait(false);
                await KeepWhatTheRelaysNeedAsync(version).ConfigureAwait(false);
                await EndRelaysAsync(version, now: false).ConfigureAwait(false);
            }

            return await HandOverAsync(candidate, client).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_ending.IsCancellationRequested)
        {
            // No tab hears this one either, because the page has gone by then. It answers the caller.
            BackgroundUpdateLog.InstallAbandoned(_logger, version);
            return "BrowserAI stopped before the update could be handed to the installer, so nothing was installed.";
        }
    }

    /// <summary>
    /// Hands the toasts what each connected relay's client needs once the update ends it, for the
    /// installed toast the start after the update raises. Relays that cannot be read cost that toast
    /// its line.
    /// </summary>
    private async Task KeepWhatTheRelaysNeedAsync(string version)
    {
        IReadOnlyList<RelayReconnect> needs;

        try
        {
            needs = [.. _relays.Connected().Select(relay => relay.Reconnect is RelayReconnect.Unknown ? ReconnectOf(relay.ClientName) : relay.Reconnect)];
        }
#pragma warning disable CA1031 // Relays that cannot be read cost the installed toast its line, never the update.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Reading what the relays need for the installed toast", failure);
            needs = [];
        }

        await RaiseAsync((toasts, installing) => toasts.EndingAsync(installing, needs), version, "installed").ConfigureAwait(false);
    }

    /// <summary>Raises the installing toast for an update whose ready toast this run raised, and nothing for one that installs at once.</summary>
    private async Task RaiseInstallingIfItWaitedAsync(string version)
    {
        bool waited;

        lock (_gate)
        {
            waited = _toasted.Contains(version);
        }

        if (waited)
        {
            await RaiseAsync(static (toasts, version) => toasts.InstallingAsync(version), version, "installing").ConfigureAwait(false);
        }
    }

    /// <summary>Ends every relay, waiting for them at most <see cref="ReadyToEndBound"/>.</summary>
    private async Task EndRelaysAsync(string version, bool now)
    {
        try
        {
            await _relays.EndAllAsync(version, now, _ending).WaitAsync(ReadyToEndBound, _clock, _ending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            BackgroundUpdateLog.RelaysDidNotEnd(_logger, ReadyToEndBound.TotalSeconds);
        }
#pragma warning disable CA1031 // A relay seam that fails to end the relays is a log line: Update.exe ends whatever is left under the install root.
        catch (Exception failure) when (failure is not OperationCanceledException || !_ending.IsCancellationRequested)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Ending the relays", failure);
        }
    }

    /// <summary>Closes every session, waiting at most <see cref="SessionTimes.BrowserCloseCap"/>.</summary>
    private async Task CloseSessionsAsync()
    {
        try
        {
            await _sessions.CloseAllAsync(_ending).WaitAsync(SessionTimes.BrowserCloseCap, _clock, _ending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            BackgroundUpdateLog.SessionsDidNotClose(_logger, SessionTimes.BrowserCloseCap.TotalSeconds);
        }
#pragma warning disable CA1031 // A session seam that fails to close is a log line: what is left ends when the background exits.
        catch (Exception failure) when (failure is not OperationCanceledException || !_ending.IsCancellationRequested)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Closing the sessions", failure);
        }
    }

    /// <summary>
    /// Hands the package to <c>Update.exe</c> and asks the background to exit. Answers why it was not
    /// handed over, or <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// A hand-over that throws deletes the package, so that the next check downloads it again and
    /// Velopack writes <c>Update.exe</c> anew. An <c>Update.exe</c> that was cut off half way would
    /// otherwise stop every update. The package goes while the core still counts as installing, so no
    /// download meets the deletion.
    /// </remarks>
    private async Task<string?> HandOverAsync(UpdateCandidate candidate, IBackgroundUpdateClient client)
    {
        var version = candidate.Version;
        var arguments = AfterUpdate.RestartArguments(version);

        await RecordATryAsync(version).ConfigureAwait(false);

        try
        {
            client.ApplyAndRestartAfterThisProcessExits(candidate, arguments);
        }
#pragma warning disable CA1031 // A hand-over that throws installs nothing; the failed toast and a log line say so, and the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.HandOverFailed(_logger, version, failure);
            await DropAsync(candidate, client).ConfigureAwait(false);

            lock (_gate)
            {
                _held = null;
                _phase = Phase.Idle;
                _handOverFailure = (_lastTry!.At, failure.Message);
            }

            _relays.OpenToNewcomers();
            _installing(false);

            await RaiseAsync(static (toasts, version) => toasts.FailedAsync(version), version, "failed").ConfigureAwait(false);
            ArmCheck(_clock.GetUtcNow() + CheckInterval);

            return $"The update to {version} could not be handed to the installer, so nothing was installed: {failure.Message}";
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            var restartedWith = string.Join(' ', arguments);
            BackgroundUpdateLog.HandedOver(_logger, version, Environment.ProcessId, restartedWith);
        }

        try
        {
            await _requestExit().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The package is handed over either way: Update.exe ends this process after its 60 s wait.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.ExitRequestFailed(_logger, failure);
        }

        return null;
    }

    /// <summary>Deletes a package that could not be handed over. One that cannot be deleted is a log line.</summary>
    private async Task DropAsync(UpdateCandidate candidate, IBackgroundUpdateClient client)
    {
        try
        {
            await client.DropAsync(candidate).ConfigureAwait(false);
            BackgroundUpdateLog.PackageDropped(_logger, candidate.Version);
        }
#pragma warning disable CA1031 // A package that cannot be deleted is tried as it is, once the wait has passed; a log line says why.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.PackageNotDropped(_logger, candidate.Version, failure);
        }
    }
}
