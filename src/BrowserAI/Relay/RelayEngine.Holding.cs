// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>Calls the relay holds while it has no background, and what it tells each one when holding cannot help.</summary>
internal sealed partial class RelayEngine
{
    /// <summary>Calls waiting for a background, in the order they arrived.</summary>
    private readonly List<HeldCall> _held = [];

    /// <summary>Calls a closed pipe interrupted, waiting for the finder to say whether the background crashed.</summary>
    private readonly Dictionary<RequestId, Forwarded> _awaitingExplanation = [];

    /// <summary>Whether the finder is being asked now, on behalf of the held calls.</summary>
    private bool _explaining;

    /// <summary>
    /// Whether a call arrived, or a deadline came, while the finder was being asked. The answer under way may
    /// be older than that, so the finder is asked again once it is in.
    /// </summary>
    private bool _explainAgain;

    /// <summary>Holds a call until a background takes it or its deadline comes.</summary>
    private void Hold(RelayFrame frame, RequestId id, string tool, DateTimeOffset at)
    {
        _held.Add(new HeldCall(frame, id, tool, at));
        ArmHoldTimer();
        LookSooner();
    }

    /// <summary>Arms the hold timer for the earliest deadline nobody has asked about yet, or the earliest end of the grace of one that was asked about.</summary>
    private void ArmHoldTimer()
    {
        var next = DateTimeOffset.MaxValue;

        foreach (var call in _held)
        {
            var moment = call.DeadlineAsked ? call.LastMoment : call.Deadline;

            if (moment < next)
            {
                next = moment;
            }
        }

        if (next == DateTimeOffset.MaxValue)
        {
            Disarm(RelayTimer.Hold);
        }
        else
        {
            Arm(RelayTimer.Hold, next);
        }
    }

    /// <summary>
    /// Some held call has reached its deadline: the finder is asked why there is no background, and its answer
    /// decides the sentence. A call that waits on the greeting is answered as not run, to be called again.
    /// </summary>
    /// <remarks>
    /// The finder can take about 7 s, for a process that is ending and for the Task Scheduler, so a call whose
    /// question is not answered when the grace runs out is answered without it.
    /// </remarks>
    private async Task OnHoldTimerAsync()
    {
        var now = Now;
        var ask = false;

        foreach (var call in _held.ToList())
        {
            if (now < (call.DeadlineAsked ? call.LastMoment : call.Deadline))
            {
                continue;
            }

            if (_phase is LinkPhase.Greeting or LinkPhase.Replaying)
            {
                _ = _held.Remove(call);
                await AnswerInPlaceAsync(call.Id, RelayErrors.SlowToAnswer(call.Tool, now - call.ArrivedAt), "the background did not finish its greeting in time").ConfigureAwait(false);
            }
            else if (call.DeadlineAsked)
            {
                _ = _held.Remove(call);
                await AnswerInPlaceAsync(call.Id, RelayErrors.NoReasonYet(call.Tool, now - call.ArrivedAt), "no background appeared while it was held, and why was not found out in time").ConfigureAwait(false);
            }
            else
            {
                call.DeadlineAsked = true;
                ask = true;
            }
        }

        if (ask)
        {
            ExplainUnlessAsked();
        }

        ArmHoldTimer();
    }

    /// <summary>Asks the finder why there is no background; or, when it is being asked already, asks again once that answer is in.</summary>
    /// <remarks>
    /// A call is never decided by an answer older than itself. An answer read just before a crash is recorded
    /// says "starting", and the call would be held for the whole bound where it has to be answered at once.
    /// </remarks>
    private void ExplainUnlessAsked()
    {
        if (_explaining)
        {
            _explainAgain = true;
            return;
        }

        Explain([]);
    }

    /// <summary>Asks the finder why there is no background, on the thread pool.</summary>
    /// <param name="interrupted">The calls a closed pipe left unanswered, for which the answer decides the sentence.</param>
    private void Explain(List<Forwarded> interrupted)
    {
        _explaining = true;

        var epoch = _epoch;
        var askedAt = Now;
        var lastPid = _backgroundPid;

        _ = Beside(
            Task.Run(() => _finder.ExplainAsync(lastPid), CancellationToken.None),
            reading => Post(new Explained(epoch, askedAt, reading, interrupted)));
    }

    /// <summary>
    /// The finder said why there is no background: the calls a closed pipe interrupted are answered, and so is
    /// every held call that waiting cannot help or whose deadline has come.
    /// </summary>
    private async Task OnExplainedAsync(Explained explained)
    {
        BackgroundAbsence absence;

        if (explained.Reading.IsCompletedSuccessfully)
        {
            absence = await explained.Reading.ConfigureAwait(false);
        }
        else
        {
            // The model is told of a task nobody could read; the exception goes to the log alone.
            RelayLog.ExplainFailed(_logger, explained.Reading.Exception);
            absence = new BackgroundAbsence.NotRunning(TaskState.Unknown, string.Empty, null);
        }

        foreach (var call in explained.Interrupted)
        {
            if (!_awaitingExplanation.Remove(call.Id))
            {
                // Cancelled by the client meanwhile, or answered at the bound without this answer.
                continue;
            }

            await AnswerInPlaceAsync(
                call.Id,
                absence switch
                {
                    BackgroundAbsence.Crashed crashed => RelayErrors.CrashedDuringTheCall(call.Tool, crashed.At, crashed.ExitCode, crashed.LogPath, _facts.DeveloperStart),

                    // An end this same version wrote and cannot read is a bug, said as a crash is.
                    BackgroundAbsence.UnreadableEnd { ThisBuild: true } bug => RelayErrors.UnreadableEndDuringTheCall(call.Tool, bug.At, bug.Build, bug.LogPath, _facts.DeveloperStart),
                    _ => RelayErrors.StoppedDuringTheCall(call.Tool, _facts.DeveloperStart),
                },
                "the background's pipe closed while the call was running").ConfigureAwait(false);
        }

        if (explained.Epoch != _epoch)
        {
            // Asked before the relay connected or lost a connection, so it says nothing true about the held
            // calls any more.
            return;
        }

        _explaining = false;

        if (_phase is not (LinkPhase.NotLooking or LinkPhase.Looking or LinkPhase.Connecting))
        {
            _explainAgain = false;
            return;
        }

        var atOnce = AnswersAtOnce(absence);

        foreach (var call in _held.ToList())
        {
            // A deadline is answered only from a question asked at or after it.
            if (!atOnce && call.Deadline > explained.AskedAt)
            {
                continue;
            }

            _ = _held.Remove(call);

            // The log tells a call that was answered at once from one that was held first and could have been
            // answered at once.
            var why = (atOnce, call.DeadlineAsked) switch
            {
                (true, false) => "waiting cannot help",
                (true, true) => "waiting cannot help, which was found out only when its time was up",
                _ => "no background appeared while it was held",
            };

            await AnswerInPlaceAsync(
                call.Id,
                atOnce ? AtOnce(absence, call.Tool) : AtTheDeadline(absence, call.Tool, Now - call.ArrivedAt),
                why).ConfigureAwait(false);
        }

        ArmHoldTimer();

        if (_explainAgain)
        {
            _explainAgain = false;

            if (_held.Count > 0)
            {
                Explain([]);
            }
        }
    }

    /// <summary>Whether waiting cannot change the reason, so that every held call is answered now.</summary>
    private static bool AnswersAtOnce(BackgroundAbsence absence) =>
        absence is BackgroundAbsence.Crashed or BackgroundAbsence.RootRefused or BackgroundAbsence.NotInstalled or BackgroundAbsence.UpdateInstalling
            or BackgroundAbsence.PipeNotOurs or BackgroundAbsence.UnreadableEnd { ThisBuild: true };

    /// <summary>The sentence for a reason that is answered at once.</summary>
    private string AtOnce(BackgroundAbsence absence, string tool) => absence switch
    {
        BackgroundAbsence.Crashed crashed => RelayErrors.Crashed(crashed.At, crashed.ExitCode, crashed.LogPath, _facts.DeveloperStart),
        BackgroundAbsence.RootRefused refused => RelayErrors.RootRefused(tool, refused.Refusal, refused.LogPath),
        BackgroundAbsence.NotInstalled build => RelayErrors.NotInstalled(tool, build.Executable, build.DataRoot),
        BackgroundAbsence.PipeNotOurs taken => RelayErrors.PipeNotOurs(tool, taken.Other, _facts.DeveloperStart),
        BackgroundAbsence.UnreadableEnd { ThisBuild: true } bug => RelayErrors.UnreadableEnd(bug.At, bug.Build, bug.LogPath, _facts.DeveloperStart),
        _ => RelayErrors.UpdateInstalling(tool, null, _clientName),
    };

    /// <summary>The sentence for a call whose deadline came with no background.</summary>
    /// <remarks>
    /// A process that never opened its pipe is a person's to end only once it is
    /// <see cref="RelayConstants.HangBound"/> old, and a younger one is still starting. While the relay's own look is under
    /// way it is nobody's to end either: that look can have the pipe already, and ending the process would close every
    /// browser. Of one whose age the finder did not say, it could not tell whether the pipe is there.
    /// </remarks>
    /// <param name="absence">The reason.</param>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="held">How long the call was held.</param>
    /// <returns>The sentence.</returns>
    private string AtTheDeadline(BackgroundAbsence absence, string tool, TimeSpan held) => absence switch
    {
        BackgroundAbsence.NotRunning { AfterAnUpdate: true, Task: TaskState.Ready or TaskState.Unknown } => RelayErrors.StartsAfterAnUpdate(tool, held),
        BackgroundAbsence.NotRunning notRunning => RelayErrors.NotRunning(tool, notRunning.Task, notRunning.TaskName, notRunning.Detail, held),
        BackgroundAbsence.Starting { StartedAt: { } startedAt } old when WallNow - startedAt >= RelayConstants.HangBound =>
            _phase is LinkPhase.Connecting
                ? RelayErrors.NoReasonYet(tool, held)
                : RelayErrors.NoPipe(tool, old.ProcessId, _facts.LogAt(startedAt), held, _facts.DeveloperStart),
        BackgroundAbsence.Starting { StartedAt: null } => RelayErrors.NoReasonYet(tool, held),
        BackgroundAbsence.Starting starting => RelayErrors.StillStarting(tool, starting.ProcessId, held),
        BackgroundAbsence.PipeIsOpen => RelayErrors.SlowToAnswer(tool, held),

        // Another version's end, met across an update or a downgrade.
        BackgroundAbsence.UnreadableEnd { ThisBuild: false } other => RelayErrors.EndedByAnotherVersion(tool, other.Build, other.LogPath, held),
        _ => RelayErrors.NotRunning(tool, TaskState.Unknown, string.Empty, null, held),
    };

    /// <summary>One held call.</summary>
    private sealed class HeldCall(RelayFrame frame, RequestId id, string tool, DateTimeOffset arrivedAt)
    {
        public RelayFrame Frame { get; } = frame;

        public RequestId Id { get; } = id;

        public string Tool { get; } = tool;

        public DateTimeOffset ArrivedAt { get; } = arrivedAt;

        /// <summary>When the finder is asked for the last time why no background has appeared.</summary>
        public DateTimeOffset Deadline { get; } = arrivedAt + RelayConstants.HoldBound;

        /// <summary>When it is answered whether or not the finder has said why.</summary>
        public DateTimeOffset LastMoment { get; } = arrivedAt + RelayConstants.HoldBound + RelayConstants.AnswerGrace;

        /// <summary>Whether its deadline has come and the finder has been asked about it.</summary>
        public bool DeadlineAsked { get; set; }
    }
}
