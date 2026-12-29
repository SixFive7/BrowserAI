// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>The guard over every open call: one timer, and the answer the relay gives itself when the background has not given one in time.</summary>
/// <remarks>
/// <para>
/// A call that its client gives up on is lost with its result, so every call has an answer
/// <see cref="RelayConstants.AnswerWithin"/> after it reached the relay. The background gives it: the
/// call's own result, or <c>still_running</c>. This is for the call it gives none for: one passed on, one
/// held for an update agreement, and one whose background ended while it ran. A call held for a background
/// has a deadline of its own (<see cref="OnHoldTimerAsync"/>).
/// </para>
/// <para>
/// An answer given here ends nothing and sends nobody anywhere. That is for
/// <see cref="RelayConstants.HangBound"/>.
/// </para>
/// </remarks>
internal sealed partial class RelayEngine
{
    /// <summary>
    /// Whether the relay has answered a call in the background's place and the background has answered no
    /// probe since. The relay goes on probing while it is set, so that a background that fell silent is still
    /// called hung when nothing is outstanding any more.
    /// </summary>
    private bool _doubted;

    /// <summary>The results that came for a wait the relay had answered itself, by the value they are fetched under.</summary>
    /// <remarks>The background lets go of a result once it has written it, so these are the only copies. They outlive the connection.</remarks>
    private readonly Dictionary<string, RelayFrame> _lateResults = [with(StringComparer.Ordinal)];

    /// <summary>How long after its arrival an open call is answered by the relay at the latest.</summary>
    private static TimeSpan LastAnswer => RelayConstants.AnswerWithin + RelayConstants.AnswerGrace;

    /// <summary>Arms the guard for the next moment an open call has to be judged: its bound, or the end of the grace once that has passed.</summary>
    /// <remarks>It is not called when a call is answered: a timer that finds nothing due arms itself for what is still open.</remarks>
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
    private async Task OnAnswerTimerAsync()
    {
        var now = Now;
        var silent = now - _lastLife >= RelayConstants.SilentAfter;

        foreach (var call in _forwarded.Values.ToList())
        {
            var since = now - call.ArrivedAt;

            // A background that answers its probes is left the grace: `still_running` can come from it alone,
            // and has to win from this.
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
    /// Answers a call that was passed on, in the background's place. The answer that may still come is
    /// dropped, and a wait for a result is cancelled in the background.
    /// </summary>
    /// <remarks>
    /// Only a wait is cancelled. The background lets go of a result once it has answered a wait with it, so
    /// without the cancellation it would answer one nobody hears any more. A result that was on its way
    /// already goes to the next wait (<see cref="HandOnAsync"/>). Any other call may be at work, and its reader
    /// is told so.
    /// </remarks>
    /// <param name="call">The call.</param>
    /// <param name="sentence">The sentence.</param>
    /// <param name="reason">Why, for the log.</param>
    /// <returns>A task that completes once the answer is written.</returns>
    private async Task AnswerForTheBackgroundAsync(Forwarded call, string sentence, string reason)
    {
        _ = _forwarded.Remove(call.Id);
        _answeredByRelay[call.Id] = call.WaitsFor;

        if (RelayErrors.IsTheWait(call.Tool))
        {
            _link?.Send(RelayWire.Notification(
                NotificationMethods.CancelledNotification,
                new JsonObject { ["requestId"] = Value(call.Id), ["reason"] = "The relay answered this wait itself." }));
        }

        await AnswerInPlaceAsync(call.Id, sentence, reason).ConfigureAwait(false);
    }

    /// <summary>The value that a wait for a result names, or <see langword="null"/> for any other call.</summary>
    private static string? ValueWaitedFor(RelayFrame frame, string tool) =>
        RelayErrors.IsTheWait(tool)
            ? RelayFrame.StringMember(RelayFrame.ValueOf(frame.Params, "arguments"u8), Encoding.UTF8.GetBytes(SessionToolSurface.CallParameter))
            : null;

    /// <summary>Whether the answer to a wait is the result, and not the word that there is none yet or none at all.</summary>
    private static bool IsAResult(RelayFrame answer) =>
        answer.IsError
        || Member(RelayFrame.Node(answer.Payload), "content") is not JsonArray { Count: > 0 } content
        || Text(Member(content[0], "text")) is not { } text
        || !(text.StartsWith(StillRunningText.Opening, StringComparison.Ordinal) || string.Equals(text, SessionErrors.NoResultUnderThatCall(), StringComparison.Ordinal));

    /// <summary>Gives a result that came for a wait the relay had answered to the client's next wait for it: the one that is open, or the one that comes.</summary>
    private async Task HandOnAsync(string value, RequestId answered, RelayFrame late)
    {
        RelayLog.LateResultKept(_logger, answered);

        if (_forwarded.Values.FirstOrDefault(call => string.Equals(call.WaitsFor, value, StringComparison.Ordinal)) is not { } open)
        {
            _lateResults[value] = late;
            return;
        }

        // Its own answer may only say that there is no such result any more.
        _ = _forwarded.Remove(open.Id);
        _answeredByRelay[open.Id] = null;
        UpdateProbing();

        await AnswerClientAsync(open.Id, RelayFrame.Read(RelayWire.Verbatim(open.Id, late.Payload, late.IsError))).ConfigureAwait(false);
    }

    /// <summary>Answers a wait whose result came after the relay had answered the wait before it.</summary>
    /// <returns><see langword="true"/> when the wait has its answer.</returns>
    private async Task<bool> AnswerFromALateResultAsync(RelayFrame frame, RequestId id, string tool)
    {
        if (ValueWaitedFor(frame, tool) is not { } value || !_lateResults.Remove(value, out var late))
        {
            return false;
        }

        await AnswerClientAsync(id, RelayFrame.Read(RelayWire.Verbatim(id, late.Payload, late.IsError))).ConfigureAwait(false);
        return true;
    }
}
