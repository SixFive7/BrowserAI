// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>The relay's side of an update: its activity countdown, and the agreement in two steps through which an update ends it.</summary>
/// <remarks>
/// <para>
/// A relay holds an update until its countdown after the client's last message has run out; that by itself does
/// nothing to the relay. The background asks every relay whether it is ready to end. A relay says yes only with
/// its countdown run out and nothing in flight, and from then on it holds what its client sends. A message it
/// holds calls the update off for everyone, and only when every relay has agreed does the background tell each
/// one to end.
/// </para>
/// <para>
/// The countdown is reported as a moment and never as a remaining time, so a report read a second late is still
/// right.
/// </para>
/// </remarks>
internal sealed partial class RelayEngine
{
    /// <summary>Client messages held while the relay has agreed to end, in arrival order.</summary>
    private readonly List<Deferred> _deferred = [];

    /// <summary>When the activity countdown runs out, on the PC's clock, as the background reads it.</summary>
    private IdleMoment _idle;

    /// <summary>The countdown the background was last told, as it was planned.</summary>
    private DateTimeOffset _reportedIdleAt;

    /// <summary>When the background was last told it, for the spacing of reports.</summary>
    private DateTimeOffset? _lastReportAt;

    /// <summary>Whether the relay has said yes to ending for an update and has not been released.</summary>
    private bool _agreed;

    /// <summary>Whether a message arrived after the yes and the withdrawal went out.</summary>
    private bool _withdrawn;

    /// <summary>Whether the background has committed the update and told the relay to end.</summary>
    private bool _ending;

    /// <summary>The version the background named when it committed.</summary>
    private string? _endVersion;

    /// <summary>The client did something other than <c>ping</c>: the countdown starts again, and the background hears of it.</summary>
    private void Activity()
    {
        _idle = new IdleMoment(_clock, WallNow + RelayConstants.IdleCountdown);

        if (!_agreed)
        {
            ReportActivity();
            return;
        }

        // The first message after a yes calls the update off for everyone, and is held itself: this relay
        // no longer meets the condition it agreed under.
        if (!_withdrawn)
        {
            _withdrawn = true;
            _link?.Send(RelayWire.Notification(RelayProtocol.Withdraw, new JsonObject { ["idleAt"] = RelayWire.Instant(_idle.At) }));
            _reportedIdleAt = _idle.Planned;
            _lastReportAt = Now;
            RelayLog.Withdrawn(_logger);
        }
    }

    /// <summary>
    /// Tells the background that the countdown moved, at most once per
    /// <see cref="RelayConstants.ActivityReportGap"/>, and never leaves the last move untold.
    /// </summary>
    private void ReportActivity()
    {
        if (_phase is not LinkPhase.Ready || _agreed || _link is null || _reportedIdleAt == _idle.Planned)
        {
            return;
        }

        var now = Now;

        if (_lastReportAt is { } last && now - last < RelayConstants.ActivityReportGap)
        {
            // The last report: whatever the countdown is when the gap has passed.
            Arm(RelayTimer.Report, last + RelayConstants.ActivityReportGap);
            return;
        }

        _link.Send(RelayWire.Notification(RelayProtocol.Activity, new JsonObject { ["idleAt"] = RelayWire.Instant(_idle.At) }));
        _reportedIdleAt = _idle.Planned;
        _lastReportAt = now;
    }

    private Task OnReportTimer()
    {
        ReportActivity();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Answers the background's question: yes only with the countdown run out and nothing in flight or held. A yes
    /// holds everything the client sends from here on.
    /// </summary>
    private void AnswerReadyToEnd(RequestId id)
    {
        var callInFlight = _forwarded.Count > 0
            || _held.Count > 0
            || _awaitingExplanation.Count > 0
            || _deferred.Exists(waiting => waiting.Frame.Kind is FrameKind.Request);

        var idleAt = _idle.At;
        var ready = WallNow >= idleAt && !callInFlight && _deferred.Count is 0;

        var answer = new JsonObject
        {
            ["ready"] = ready,
            ["idleAt"] = RelayWire.Instant(idleAt),
        };

        if (ready)
        {
            _agreed = true;
            _withdrawn = false;
            RelayLog.Agreed(_logger, idleAt);
        }
        else
        {
            answer["callInFlight"] = callInFlight;
        }

        _link?.Send(RelayWire.Result(id, answer));
    }

    /// <summary>The update was called off: the agreement ends, and what the relay held goes on, in the order it arrived.</summary>
    private async Task OnCalledOffAsync()
    {
        if (!_agreed)
        {
            return;
        }

        _agreed = false;
        _withdrawn = false;

        var deferred = _deferred.ToList();
        _deferred.Clear();

        RelayLog.CalledOff(_logger, deferred.Count);

        foreach (var waiting in deferred)
        {
            await OnClientFrameAsync(waiting.Frame, waiting.ArrivedAt, held: true).ConfigureAwait(false);
        }

        ReportActivity();
    }

    /// <summary>
    /// The background committed the update: every held call is answered with the update sentence, every call in
    /// flight with its own form of it, and the relay ends.
    /// </summary>
    /// <param name="parameters">The commit's <c>params</c>: <c>now</c>, and the <c>version</c> being installed.</param>
    /// <returns>A task that completes once every call is answered and the pipe is closed.</returns>
    private async Task OnEndAsync(JsonNode? parameters)
    {
        var now = WireJson.Value<bool>(Member(parameters, "now")) is true;
        var version = Text(Member(parameters, "version"));

        _ending = true;
        _endVersion = version;
        _agreed = false;

        var answered = 0;

        foreach (var waiting in _deferred)
        {
            if (waiting.Frame.Kind is FrameKind.Request && waiting.Frame.Id is { } id)
            {
                var tool = ToolOf(waiting.Frame);
                await AnswerInPlaceAsync(id, RelayErrors.UpdateInstalling(tool, version, _clientName), "an update is installing").ConfigureAwait(false);
                answered++;
            }
        }

        _deferred.Clear();

        foreach (var call in _held)
        {
            await AnswerInPlaceAsync(call.Id, RelayErrors.UpdateInstalling(call.Tool, version, _clientName), "an update is installing").ConfigureAwait(false);
            answered++;
        }

        _held.Clear();

        // Without `now` there are none, because a relay says yes only with nothing in flight and holds
        // everything after. With `now` a person chose Install now, and a running call is cut off.
        foreach (var call in _forwarded.Values.Concat(_awaitingExplanation.Values).ToList())
        {
            await AnswerInPlaceAsync(call.Id, RelayErrors.UpdateInstallingDuringTheCall(call.Tool, version, _clientName), "an update is installing").ConfigureAwait(false);
            answered++;
        }

        _forwarded.Clear();
        _awaitingExplanation.Clear();

        // Last, so that a client that opens a subscription again on hearing of its end has had every
        // answer it waits for.
        await CloseTheSubscriptionsAsync().ConfigureAwait(false);

        RelayLog.EndingForAnUpdate(_logger, now, answered);

        _end = new RelayEnd(RelayEnding.ForAnUpdate, version);
        await DropTheLinkAsync().ConfigureAwait(false);
    }

    /// <summary>Answers the client's frames that were already queued when the end was handled.</summary>
    private async Task AnswerWhatArrivedAfterTheEndAsync()
    {
        while (_events.Reader.TryRead(out var happened))
        {
            try
            {
                if (happened is ClientFrameArrived arrived)
                {
                    await OnClientFrameAsync(RelayFrame.Read(arrived.Bytes), arrived.At, held: false).ConfigureAwait(false);
                }
            }
            finally
            {
                Leave();
            }
        }
    }

    /// <summary>
    /// A client frame after the commit: a call gets the update sentence, what the relay answers by itself is
    /// answered as always, and a notification is dropped.
    /// </summary>
    private async Task AnswerAfterTheEndAsync(RelayFrame frame)
    {
        if (frame.Kind is not FrameKind.Request || frame.Id is not { } id)
        {
            return;
        }

        switch (frame.Method)
        {
            case RequestMethods.ToolsCall:
            {
                var tool = ToolOf(frame);
                await AnswerInPlaceAsync(id, RelayErrors.UpdateInstalling(tool, _endVersion, _clientName), "an update is installing").ConfigureAwait(false);
                break;
            }

            case RequestMethods.ToolsList:
                _listed = true;
                await AnswerToolListAsync(id).ConfigureAwait(false);
                break;

            case RequestMethods.SubscriptionsListen when _modern.ContainsKey(id):
                await OnListenAsync(frame, id).ConfigureAwait(false);
                await CloseTheSubscriptionsAsync().ConfigureAwait(false);
                break;

            default:
                await AnswerLocallyAsync(frame).ConfigureAwait(false);
                break;
        }
    }

    private static string ToolOf(RelayFrame frame) =>
        RelayFrame.StringMember(frame.Params, "name"u8) ?? "<none>";

    /// <summary>A client message held while the relay agreed to end.</summary>
    /// <param name="Frame">The message.</param>
    /// <param name="ArrivedAt">When it arrived, which is when it counted as activity.</param>
    private sealed record Deferred(RelayFrame Frame, DateTimeOffset ArrivedAt);
}
