// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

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
    private (Attempt? Attempt, bool Agreed) TakeSettled()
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
    private void EndAttempt(Attempt attempt)
    {
        _attempt = null;
        _phase = Phase.Held;
        _retry = attempt.Retry;
        _silent = attempt.Silent;
    }

    /// <summary>Tells every relay the update is off. Nothing ends.</summary>
    private void CallOff(Attempt attempt)
    {
        BackgroundUpdateLog.CalledOff(_logger, attempt.Version, attempt.CalledOff ?? "it was called off");

        try
        {
            _relays.CallOff(attempt.Version);
        }
#pragma warning disable CA1031 // A relay seam that fails to call off is a log line; the update stays held and nothing ends.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Calling the update off", failure);
        }

        // After the call off, so that the relays hear that it is over even if ending the asks still waiting
        // fails.
        attempt.Dispose();
    }

    /// <summary>Every relay said yes: one last look at what holds, then the commit, after which nothing calls the update off.</summary>
    private void Commit(Attempt attempt)
    {
        var began = WhatBeganToHold(attempt)
            ?? (_relays.TryCloseToNewcomers(attempt.Asked) ? null : "an app connected while the question was out");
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

    /// <summary>What began to hold while the question was out, as one clause for the log, or <see langword="null"/>.</summary>
    private string? WhatBeganToHold(Attempt attempt)
    {
        if (!TryRead(out var sessions, out var relays))
        {
            return "the sessions or the relays could not be read";
        }

        foreach (var relay in relays)
        {
            if (!attempt.Asked.Contains(relay.Id))
            {
                return $"relay {relay.Id} connected while the question was out";
            }
        }

        var holding = Holding.Of(_clock.GetUtcNow(), sessions, relays);

        return holding.Any ? $"{holding.Summary} began to hold while the question was out" : null;
    }

    /// <summary>While the question is out, a holder or a relay that was not asked calls it off. Answers whether this call did. Under <see cref="_gate"/>.</summary>
    private bool CallOffForNewcomers(Holding holding, IReadOnlyList<RelayState> relays)
    {
        if (_attempt is not { CalledOff: null } attempt)
        {
            return false;
        }

        if (holding.Any)
        {
            attempt.CalledOff = $"{holding.Summary} began to hold while the question was out";
            return true;
        }

        foreach (var relay in relays)
        {
            if (!attempt.Asked.Contains(relay.Id))
            {
                attempt.CalledOff = $"relay {relay.Id} connected while the question was out";
                return true;
            }
        }

        return false;
    }

    /// <summary>Asks every relay at once, under one deadline.</summary>
    private void Ask(Attempt attempt, IReadOnlyList<RelayState> relays)
    {
        BackgroundUpdateLog.Asking(_logger, attempt.Version, relays.Count);
        attempt.StartDeadline(_clock, state => OnAskDeadline((Attempt)state!), ReadyToEndBound);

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
    private async Task AskOneAsync(Attempt attempt, string relay)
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
    private void Answered(Attempt attempt, string relay, RelayReadiness? answer)
    {
        var now = _clock.GetUtcNow();
        bool settle;

        lock (_gate)
        {
            if (!ReferenceEquals(_attempt, attempt) || attempt.CalledOff is not null || attempt.AllYes)
            {
                return;
            }

            if (answer is null)
            {
                attempt.CalledOff = $"asking relay {relay} failed";
                attempt.Silent = true;
            }
            else if (!answer.Ready || answer.CallInFlight || answer.IdleAt > now)
            {
                // A yes that contradicts itself, a call in flight or a countdown still running, is read as the no
                // it describes.
                attempt.CalledOff = $"relay {relay} said no";
                attempt.Retry = answer.IdleAt > now ? (_clock.GetTimestamp(), answer.IdleAt - now) : null;
            }
            else
            {
                _ = attempt.Yes.Add(relay);
                attempt.AllYes = attempt.Yes.Count == attempt.Asked.Count;
            }

            settle = attempt.CalledOff is not null || attempt.AllYes;
        }

        if (settle)
        {
            ScheduleTick();
        }
    }

    /// <summary>The question's deadline: whoever has not answered by now has not answered.</summary>
    private void OnAskDeadline(Attempt attempt)
    {
        try
        {
            bool settle;

            lock (_gate)
            {
                settle = ReferenceEquals(_attempt, attempt) && attempt.CalledOff is null && !attempt.AllYes;

                if (settle)
                {
                    var silent = string.Join(", ", attempt.Asked.Where(relay => !attempt.Yes.Contains(relay)));

                    attempt.CalledOff = string.Create(
                        CultureInfo.InvariantCulture,
                        $"relay {silent} did not answer within {ReadyToEndBound.TotalSeconds} s");
                    attempt.Silent = true;
                }
            }

            if (settle)
            {
                ScheduleTick();
            }
        }
#pragma warning disable CA1031 // An exception out of a timer callback ends the process; this one is a log line.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.TickFailed(_logger, failure);
        }
    }

    /// <summary>One question to the relays, from the ask to its settling.</summary>
    private sealed class Attempt : IDisposable
    {
        private readonly CancellationTokenSource _asks = new();
        private ITimer? _deadline;
        private int _disposed;

        /// <summary>Opens a question about one package to a set of relays.</summary>
        public Attempt(UpdateCandidate candidate, IReadOnlyList<RelayState> relays)
        {
            Candidate = candidate;
            Asked = [.. relays.Select(relay => relay.Id)];
            Token = _asks.Token;
        }

        /// <summary>The package the question is about.</summary>
        public UpdateCandidate Candidate { get; }

        /// <summary>Its version.</summary>
        public string Version => Candidate.Version;

        /// <summary>The relays asked.</summary>
        public HashSet<string> Asked { get; }

        /// <summary>The relays that said yes.</summary>
        public HashSet<string> Yes { get; } = [with(StringComparer.Ordinal)];

        /// <summary>Cancelled once the question is settled either way.</summary>
        public CancellationToken Token { get; }

        /// <summary>Why it was called off, once something did.</summary>
        public string? CalledOff { get; set; }

        /// <summary>Whether every relay asked said yes.</summary>
        public bool AllYes { get; set; }

        /// <summary>Whether every relay has been asked.</summary>
        public bool Dispatched { get; set; }

        /// <summary>Whether the core has acted on how it ended.</summary>
        public bool Settled { get; set; }

        /// <summary>What is left of the countdown that a no carried, from its answer on. Nobody is asked again before it ends.</summary>
        public (long Since, TimeSpan Wait)? Retry { get; set; }

        /// <summary>Whether a relay did not answer.</summary>
        public bool Silent { get; set; }

        /// <summary>Arms the deadline every answer must beat.</summary>
        public void StartDeadline(TimeProvider clock, TimerCallback expired, TimeSpan after) =>
            _deadline = clock.CreateTimer(expired, this, after, Timeout.InfiniteTimeSpan);

        /// <summary>Ends the asks still waiting and the deadline. Once.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is not 0)
            {
                return;
            }

            _deadline?.Dispose();

            try
            {
                _asks.Cancel();
            }
            finally
            {
                _asks.Dispose();
            }
        }
    }
}
