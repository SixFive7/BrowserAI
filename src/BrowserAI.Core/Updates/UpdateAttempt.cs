// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Updates;

/// <summary>
/// One question to the relays whether they may end for an update: which were asked, what they answered, and what
/// called it off.
/// </summary>
/// <remarks>
/// The update core reads and changes it under its own lock, except for <see cref="Token"/>,
/// <see cref="StartDeadline"/> and <see cref="Dispose"/>.
/// </remarks>
internal sealed class UpdateAttempt : IDisposable
{
    private readonly HashSet<string> _yes = [with(StringComparer.Ordinal)];
    private readonly CancellationTokenSource _asks = new();
    private ITimer? _deadline;
    private int _disposed;

    /// <summary>Opens a question about one package to a set of relays, of which there is at least one.</summary>
    public UpdateAttempt(UpdateCandidate candidate, IReadOnlyList<RelayState> relays)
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

    /// <summary>Cancelled once the question is settled either way.</summary>
    public CancellationToken Token { get; }

    /// <summary>Why it was called off, once something did.</summary>
    public string? CalledOff { get; set; }

    /// <summary>Whether every relay asked said yes.</summary>
    public bool AllYes => _yes.Count == Asked.Count;

    /// <summary>Whether an answer can still change it: not every relay has said yes, and nothing called it off.</summary>
    public bool Open => CalledOff is null && !AllYes;

    /// <summary>Whether every relay has been asked.</summary>
    public bool Dispatched { get; set; }

    /// <summary>Whether the core has acted on how it ended.</summary>
    public bool Settled { get; set; }

    /// <summary>What is left of the countdown that a no carried, from its answer on. Nobody is asked again before it ends.</summary>
    public (long Since, TimeSpan Wait)? Retry { get; private set; }

    /// <summary>Whether a relay did not answer.</summary>
    public bool Silent { get; private set; }

    /// <summary>Records one relay's answer.</summary>
    /// <param name="relay">The relay's <see cref="RelayState.Id"/>.</param>
    /// <param name="answer">The answer, or <see langword="null"/> for an ask that failed.</param>
    /// <param name="now">When it answered.</param>
    /// <param name="since">The same moment as a timestamp, which a clock that is set back does not move.</param>
    public void Record(string relay, RelayReadiness? answer, DateTimeOffset now, long since)
    {
        if (answer is null)
        {
            CalledOff = $"asking relay {relay} failed";
            Silent = true;
        }
        else if (!answer.Ready || answer.CallInFlight || answer.IdleAt > now)
        {
            // A yes that contradicts itself, a call in flight or a countdown still running, is read as the no
            // it describes.
            CalledOff = $"relay {relay} said no";
            Retry = answer.IdleAt > now ? (since, answer.IdleAt - now) : null;
        }
        else
        {
            _ = _yes.Add(relay);
        }
    }

    /// <summary>Calls it off for the relays that have not answered, which had <paramref name="bound"/> for it.</summary>
    public void GiveUpOnTheSilent(TimeSpan bound)
    {
        var silent = string.Join(", ", Asked.Where(relay => !_yes.Contains(relay)));

        CalledOff = string.Create(CultureInfo.InvariantCulture, $"relay {silent} did not answer within {bound.TotalSeconds} s");
        Silent = true;
    }

    /// <summary>The first relay that connected after the asking, as one clause for the log, or <see langword="null"/>.</summary>
    public string? NewcomerAmong(IReadOnlyList<RelayState> relays) =>
        relays.FirstOrDefault(relay => !Asked.Contains(relay.Id)) is { } newcomer ? $"relay {newcomer.Id} connected while the question was out" : null;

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
