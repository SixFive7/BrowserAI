// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>
/// The guard over every open call: one timer, and the answer the relay gives itself when
/// the background has not given one in time.
/// </summary>
/// <remarks>
/// <para>
/// <b>250, decided 2026-12-28.</b> The shortest limit of the three clients is DeepSeek
/// Harness's 60 s, and a call that a client gives up on is lost with its result. So every
/// call has an answer <see cref="RelayConstants.AnswerWithin"/> after it reached the relay.
/// The background gives it: the call's own result, or <c>still_running</c> with the value
/// its result is fetched by. This is for the call it gives none for.
/// </para>
/// <para>
/// <b>Three kinds of open call are judged here</b>: one passed on, one an update agreement
/// holds, and one whose background ended while it ran and whose reason is being asked for. A
/// call held for a background has a deadline of its own (<see cref="OnHoldTimerAsync"/>).
/// </para>
/// <para>
/// <b>Nothing is ended and nobody is sent anywhere</b> by an answer given here. A background
/// that stays silent is called hung at <see cref="RelayConstants.HangBound"/>, as before, and
/// that is what sends a person to the log.
/// </para>
/// </remarks>
internal sealed partial class RelayEngine
{
    /// <summary>
    /// Whether the relay has answered a call in the background's place and the background has
    /// answered no probe since. The relay goes on probing while it is set, so that a
    /// background that fell silent under one call is still called hung when nothing is
    /// outstanding any more.
    /// </summary>
    private bool _doubted;

    /// <summary>How long after its arrival an open call is answered by the relay at the latest.</summary>
    private static TimeSpan LastAnswer => RelayConstants.AnswerWithin + RelayConstants.AnswerGrace;

    /// <summary>
    /// Arms the guard for the next moment an open call has to be judged: the bound every call
    /// has, or the end of the grace once that has passed.
    /// </summary>
    /// <remarks>
    /// Called when a call becomes open and after each judgement, and not when one is answered:
    /// a timer that finds nothing due arms itself for what is still open, or not at all.
    /// </remarks>
    private void ArmAnswerTimer()
    {
        var now = Now;
        var next = DateTimeOffset.MaxValue;

        foreach (var arrivedAt in _forwarded.Values.Select(call => call.ArrivedAt)
            .Concat(_awaitingExplanation.Values.Select(call => call.ArrivedAt))
            .Concat(_deferred.Where(waiting => waiting.Frame.Kind is FrameKind.Request).Select(waiting => waiting.ArrivedAt)))
        {
            var judged = arrivedAt + RelayConstants.AnswerWithin;

            if (judged <= now)
            {
                judged = arrivedAt + LastAnswer;
            }

            if (judged < next)
            {
                next = judged;
            }
        }

        if (next == DateTimeOffset.MaxValue)
        {
            Disarm(RelayTimer.Answer);
        }
        else
        {
            Arm(RelayTimer.Answer, next);
        }
    }

    /// <summary>Answers every open call whose moment has come, and arms the guard for the rest.</summary>
    /// <returns>A task that completes once they are answered.</returns>
    private async Task OnAnswerTimerAsync()
    {
        var now = Now;
        var silent = now - _lastLife >= RelayConstants.SilentAfter;

        foreach (var call in _forwarded.Values.ToList())
        {
            var since = now - call.ArrivedAt;

            // A background that answers its probes is left the grace: `still_running` can come
            // from it alone, and has to win from this.
            if (since >= LastAnswer || (silent && since >= RelayConstants.AnswerWithin))
            {
                _doubted = true;
                await AnswerForTheBackgroundAsync(call, RelayErrors.Unanswered(call.Tool, since), "the background has not answered it in time").ConfigureAwait(false);
            }
        }

        foreach (var waiting in _deferred.ToList())
        {
            var since = now - waiting.ArrivedAt;

            if (waiting.Frame is { Kind: FrameKind.Request, Id: { } id } && since >= RelayConstants.AnswerWithin)
            {
                _doubted = true;
                _ = _deferred.Remove(waiting);
                await AnswerInPlaceAsync(id, RelayErrors.UpdateBeingAgreed(ToolOf(waiting.Frame), since), "the update it was held for was neither installed nor called off in time").ConfigureAwait(false);
            }
        }

        foreach (var call in _awaitingExplanation.Values.ToList())
        {
            if (now - call.ArrivedAt >= LastAnswer)
            {
                _ = _awaitingExplanation.Remove(call.Id);
                await AnswerInPlaceAsync(call.Id, RelayErrors.StoppedDuringTheCall(call.Tool, _facts.DeveloperStart), "the background's pipe closed while the call was running, and why was not found out in time").ConfigureAwait(false);
            }
        }

        UpdateProbing();
        ArmAnswerTimer();
    }

    /// <summary>
    /// Answers a call that was passed on, in the background's place: the answer that may
    /// still come is dropped, and a wait for a result is cancelled in the background.
    /// </summary>
    /// <remarks>
    /// <b>The wait and nothing else is cancelled.</b> The background releases a result once it
    /// has answered a wait with it, so a background that comes back to a wait nobody hears the
    /// answer of any more would lose it. Any other call goes on: it may be at work, and its
    /// reader is told so.
    /// </remarks>
    /// <param name="call">The call.</param>
    /// <param name="sentence">The sentence.</param>
    /// <param name="reason">Why, for the log.</param>
    /// <returns>A task that completes once the answer is written.</returns>
    private async Task AnswerForTheBackgroundAsync(Forwarded call, string sentence, string reason)
    {
        _ = _forwarded.Remove(call.Id);
        _ = _answeredByRelay.Add(call.Id);

        if (RelayErrors.IsTheWait(call.Tool))
        {
            _link?.Send(RelayWire.Notification(
                NotificationMethods.CancelledNotification,
                new JsonObject { ["requestId"] = Value(call.Id), ["reason"] = "The relay answered this wait itself." }));
        }

        await AnswerInPlaceAsync(call.Id, sentence, reason).ConfigureAwait(false);
    }
}
