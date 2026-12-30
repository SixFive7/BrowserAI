// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>The question to every relay whether it may end, from the ask to the commit or the call off.</summary>
internal sealed partial class BackgroundUpdates
{
    /// <summary>
    /// How long nobody is asked again after a relay said no, measured from its answer. It is no moment, because
    /// the PC's clock can be set back meanwhile.
    /// </summary>
    private (long Since, TimeSpan Wait)? _retry;

    /// <summary>
    /// A relay that said yes heard from its client before every relay had agreed: the update is called
    /// off for everyone. After the commit this is ignored, and the relay answers that message with the
    /// update sentence itself.
    /// </summary>
    /// <param name="relay">The relay's <see cref="RelayState.Id"/>.</param>
    public void RelayWithdrew(string relay)
    {
        ArgumentNullException.ThrowIfNull(relay);

        bool settle;

        lock (_gate)
        {
            settle = _phase is Phase.Asking
                && _attempt is { CalledOff: null } attempt
                && attempt.Asked.Contains(relay);

            if (settle)
            {
                _attempt!.CalledOff = $"relay {relay} withdrew its yes, because its client sent a message before every relay had agreed";
            }
        }

        if (settle)
        {
            ScheduleTick();
        }
    }

    /// <summary>Acts on a question that has been answered or called off.</summary>
    private void Settle()
    {
        var (attempt, agreed) = TakeSettled();

        if (attempt is null)
        {
            return;
        }

        if (agreed)
        {
            Commit(attempt);
        }
        else
        {
            CallOff(attempt);
        }
    }

    /// <summary>
    /// Takes the question once it is over, for <see cref="Settle"/> to act on outside the lock. No
    /// question comes back while none is over or the asking is still being sent.
    /// </summary>
    private (UpdateAttempt? Attempt, bool Agreed) TakeSettled()
    {
        lock (_gate)
        {
            if (_attempt is not { Settled: false, Dispatched: true } attempt)
            {
                return (null, false);
            }

            if (attempt.CalledOff is not null)
            {
                attempt.Settled = true;
                EndAttempt(attempt);
                return (attempt, false);
            }

            if (attempt.AllYes)
            {
                attempt.Settled = true;
                return (attempt, true);
            }

            return (null, false);
        }
    }

    /// <summary>Returns from a question to holding. Under <see cref="_gate"/>.</summary>
    private void EndAttempt(UpdateAttempt attempt)
    {
        _attempt = null;
        _phase = Phase.Held;
        _retry = attempt.Retry;
        _silent = attempt.Silent;
    }

    /// <summary>Tells every relay the update is off. Nothing ends.</summary>
    private void CallOff(UpdateAttempt attempt)
    {
        BackgroundUpdateLog.CalledOff(_logger, attempt.Version, attempt.CalledOff ?? "it was called off");

        // Relays that cannot be told keep the update held, and nothing ends.
        Quietly.Run(() => _relays.CallOff(attempt.Version), failure => BackgroundUpdateLog.SeamFailed(_logger, "Calling the update off", failure));

        // After the call off, so that the relays hear that it is over even if ending the asks still waiting
        // fails.
        attempt.Dispose();
    }

    /// <summary>Every relay said yes: one last look at what holds, then the commit, after which nothing calls the update off.</summary>
    private void Commit(UpdateAttempt attempt)
    {
        // Looked at twice: only once no app is taken any more can none come, begin a call and go unseen.
        var began = WhatBeganToHold(attempt)
            ?? (_relays.TryCloseToNewcomers(attempt.Asked) ? WhatBeganToHold(attempt) : "an app connected while the question was out");
        IBackgroundUpdateClient? client = null;
        var installs = false;
        var takenOver = false;

        lock (_gate)
        {
            if (!ReferenceEquals(_attempt, attempt))
            {
                // The person's install-now took the question over, and closes to new relays itself.
                takenOver = true;
                installs = _phase is Phase.Installing;
            }
            else if ((attempt.CalledOff ??= began) is null)
            {
                _attempt = null;
                _phase = Phase.Installing;
                client = _client;
                installs = true;
            }
            else
            {
                EndAttempt(attempt);
            }
        }

        if (!installs)
        {
            _relays.OpenToNewcomers();
        }

        if (takenOver)
        {
            return;
        }

        if (!installs || client is null)
        {
            CallOff(attempt);
            return;
        }

        Arm(_checkTimer, Timeout.InfiniteTimeSpan);
        BackgroundUpdateLog.InstallingAgreed(_logger, attempt.Version);
        _ = InstallAsync(attempt.Candidate, client, InstallRoute.Agreed);
        attempt.Dispose();
    }

    /// <summary>A relay that nobody asked, or else what began to hold while the question was out, as one clause for the log, or <see langword="null"/>.</summary>
    private string? WhatBeganToHold(UpdateAttempt attempt)
    {
        if (!TryRead(out var sessions, out var relays, out var calls))
        {
            return "the sessions or the relays could not be read";
        }

        return attempt.NewcomerAmong(relays) ?? BeganToHold(Holding.Of(_clock.GetUtcNow(), sessions, relays, calls));
    }

    /// <summary>While the question is out, a holder or a relay that was not asked calls it off. Answers whether this call did. Under <see cref="_gate"/>.</summary>
    private bool CallOffForNewcomers(Holding holding, IReadOnlyList<RelayState> relays)
    {
        if (_attempt is not { CalledOff: null } attempt)
        {
            return false;
        }

        attempt.CalledOff = BeganToHold(holding) ?? attempt.NewcomerAmong(relays);

        return attempt.CalledOff is not null;
    }

    private static string? BeganToHold(Holding holding) =>
        holding.Any ? $"{holding.Summary} began to hold while the question was out" : null;

    /// <summary>Asks every relay at once, under one deadline.</summary>
    private void Ask(UpdateAttempt attempt, IReadOnlyList<RelayState> relays)
    {
        BackgroundUpdateLog.Asking(_logger, attempt.Version, relays.Count);
        attempt.StartDeadline(_clock, state => OnAskDeadline((UpdateAttempt)state!), ReadyToEndBound);

        foreach (var relay in relays)
        {
            _ = AskOneAsync(attempt, relay.Id);
        }

        // Only now may the question settle. A call off sent from here reaches each relay after its question,
        // so none is left holding its client's messages for a question that was already over.
        lock (_gate)
        {
            attempt.Dispatched = true;
        }

        ScheduleTick();
    }

    /// <summary>Asks one relay and records its answer. Never faults.</summary>
    private async Task AskOneAsync(UpdateAttempt attempt, string relay)
    {
        RelayReadiness? answer;

        try
        {
            answer = await _relays.AskReadyToEndAsync(relay, attempt.Version, attempt.Token).WaitAsync(attempt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (attempt.Token.IsCancellationRequested)
        {
            return;
        }
#pragma warning disable CA1031 // A relay that fails to answer has not answered: the update is called off for it, as for silence.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Asking a relay whether it may end", failure);
            answer = null;
        }

        Answered(attempt, relay, answer);
    }

    /// <summary>Records one relay's answer. <see langword="null"/> is an ask that failed.</summary>
    private void Answered(UpdateAttempt attempt, string relay, RelayReadiness? answer)
    {
        var now = _clock.GetUtcNow();
        bool settle;

        lock (_gate)
        {
            if (!ReferenceEquals(_attempt, attempt) || !attempt.Open)
            {
                return;
            }

            attempt.Record(relay, answer, now, _clock.GetTimestamp());
            settle = !attempt.Open;
        }

        if (settle)
        {
            ScheduleTick();
        }
    }

    /// <summary>
    /// The question's deadline: whoever has not answered by now has not answered. An exception out of a timer's
    /// callback ends the process, so one here is a log line.
    /// </summary>
    private void OnAskDeadline(UpdateAttempt attempt) => Quietly.Run(
        () =>
        {
            bool settle;

            lock (_gate)
            {
                settle = ReferenceEquals(_attempt, attempt) && attempt.Open;

                if (settle)
                {
                    attempt.GiveUpOnTheSilent(ReadyToEndBound);
                }
            }

            if (settle)
            {
                ScheduleTick();
            }
        },
        failure => BackgroundUpdateLog.TickFailed(_logger, failure));
}
