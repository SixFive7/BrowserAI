// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using System.Threading.Channels;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Relay;

/// <summary>The relay: what <c>BrowserAI.exe --mcp</c> runs between one client and the one background process that holds every session.</summary>
/// <remarks>
/// <para>
/// It answers the handshake, the tool list and <c>ping</c> itself, passes every tool call to the background
/// byte for byte, and holds a call while there is no background. It never starts one. When the background
/// cannot answer in time the relay does, with a sentence from <see cref="RelayErrors"/>, so no call is left
/// without an answer.
/// </para>
/// <para>
/// One loop owns all state. The client's input, the background's pipe, the timers and the finder's answers
/// become events on one channel, and <see cref="RunAsync"/> handles them one at a time, so there is nothing to
/// lock and the client sees the order of the loop. Work that may block, the finder and the writes to the
/// background's pipe, runs outside the loop, because it would stall every answer to the client.
/// </para>
/// <para>
/// Nothing from the environment and no frame's contents reaches a log. A Claude Code server inherits a
/// messaging socket and its secret token in its environment, so never enumerate it: only the reader of the
/// client reads variables, each by name
/// (<see cref="ClientRecognition.Read(string?, Interop.ParentReading?, Func{string, string?})"/>). A log record
/// carries a frame's method and id, and never its <c>params</c>, <c>result</c> or <c>error</c>.
/// </para>
/// <para>Every timer runs on the <see cref="TimeProvider"/> it is given, so that a test can move the clock.</para>
/// </remarks>
internal sealed partial class RelayEngine
{
    private readonly Stream _clientInput;
    private readonly Stream _clientOutput;
    private readonly IBackgroundFinder _finder;
    private readonly IHandshake _handshake;
    private readonly Func<JsonObject> _toolList;
    private readonly Func<string?, ClientReading> _readClient;
    private readonly RelayFacts _facts;
    private readonly IToolListRecord _toolListRecord;
    private readonly Func<int> _giveWay;
    private readonly TimeProvider _clock;
    private readonly long _madeAtTimestamp;
    private readonly ILogger _logger;

    /// <summary>Every event, in the order it was posted.</summary>
    /// <remarks>Not made with the single-reader option: such a channel cannot count what it holds, which <see cref="EventsWaiting"/> needs.</remarks>
    private readonly Channel<RelayEvent> _events = Channel.CreateUnbounded<RelayEvent>();

    private readonly Dictionary<RelayTimer, ITimer> _timers = [];
    private readonly Lock _settleGate = new();

    private TaskCompletionSource _settled = Settled();
    private CancellationToken _stopping;
    private int _pending;
    private int _started;
    private RelayEnd? _end;

    /// <summary>Creates a relay over one client's streams.</summary>
    /// <param name="clientInput">What the client writes. Its end ends the relay. Not disposed here.</param>
    /// <param name="clientOutput">Where the client reads. Only this engine writes to it. Not disposed here.</param>
    /// <param name="finder">How the background is reached, and why it is not.</param>
    /// <param name="handshake">What answers every request that needs no background, except the tool list.</param>
    /// <param name="toolList">The rewritten tool list, asked once, when it is first needed.</param>
    /// <param name="readClient">What the relay reads about a client of a given <c>clientInfo.name</c>. Asked off the loop after each <c>initialize</c>, and sent in the greeting and nowhere else.</param>
    /// <param name="facts">What the relay knows about itself and its client.</param>
    /// <param name="toolListRecord">Where the tool list this relay's client was last answered is kept.</param>
    /// <param name="giveWay">
    /// Puts this process at Below Normal processor and Low disk priority: <see cref="Interop.ProcessPriority.Lower"/>
    /// in production. Zero says it is done, and anything else is Windows' refusal. Asked once in a relay's life.
    /// </param>
    /// <param name="clock">The clock every countdown runs on. The type makes sure that its timestamp and its timers agree about sleep.</param>
    /// <param name="logger">Where the relay logs.</param>
    public RelayEngine(
        Stream clientInput,
        Stream clientOutput,
        IBackgroundFinder finder,
        IHandshake handshake,
        Func<JsonObject> toolList,
        Func<string?, ClientReading> readClient,
        RelayFacts facts,
        IToolListRecord toolListRecord,
        Func<int> giveWay,
        AwakeClock clock,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(clientInput);
        ArgumentNullException.ThrowIfNull(clientOutput);
        ArgumentNullException.ThrowIfNull(finder);
        ArgumentNullException.ThrowIfNull(handshake);
        ArgumentNullException.ThrowIfNull(toolList);
        ArgumentNullException.ThrowIfNull(readClient);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(toolListRecord);
        ArgumentNullException.ThrowIfNull(giveWay);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        _clientInput = clientInput;
        _clientOutput = clientOutput;
        _finder = finder;
        _handshake = handshake;
        _toolList = toolList;
        _readClient = readClient;
        _facts = facts;
        _toolListRecord = toolListRecord;
        _giveWay = giveWay;
        _clock = clock;
        MadeAt = clock.GetUtcNow();
        _madeAtTimestamp = clock.GetTimestamp();
        _idle = new IdleMoment(clock, MadeAt);
        _reportedIdleAt = _idle.Planned;
        _logger = logger;
    }

    /// <summary>The timers the loop arms.</summary>
    private enum RelayTimer
    {
        /// <summary>The next look for the background.</summary>
        Look,

        /// <summary>The earliest deadline of a held call.</summary>
        Hold,

        /// <summary>The next moment an open call that is not held has to be judged.</summary>
        Answer,

        /// <summary>The next liveness probe.</summary>
        Probe,

        /// <summary>The moment the background has been silent for the hang bound.</summary>
        Hang,

        /// <summary>The activity report that was put off because the last one was too recent.</summary>
        Report,

        /// <summary>The moment no <c>tools/list</c> has come for the first-list bound.</summary>
        FirstList,
    }

    /// <summary>How many events are queued and not yet handled, for a test that has to order two of them.</summary>
    internal int EventsWaiting => _events.Reader.Count;

    /// <summary>The moment every deadline of this engine is set by and compared with. It only goes forward, and never says what time it is.</summary>
    /// <remarks>
    /// It is not the PC's clock: Windows can set that back, by an hour in the first minutes after a start, and
    /// every deadline would then lie an hour further away. What another process reads or what is written down is
    /// <see cref="WallNow"/>. It stands still while the PC sleeps, as the background does whose answers it waits for.
    /// </remarks>
    private DateTimeOffset Now => MadeAt + _clock.GetElapsedTime(_madeAtTimestamp);

    /// <summary>When this engine was made, by the PC's clock: what <see cref="Now"/> counts from.</summary>
    private DateTimeOffset MadeAt { get; }

    /// <summary>A moment of <see cref="Now"/> as the background reads it: in milliseconds on the clock of the PC's time awake, which is one clock for every process.</summary>
    private long AwakeAt(DateTimeOffset moment) =>
        (_madeAtTimestamp + (moment - MadeAt).Ticks) / TimeSpan.TicksPerMillisecond;

    /// <summary>The PC's clock: for the activity countdown, which the background compares with its own reading of it, and for a time that is written down.</summary>
    private DateTimeOffset WallNow => _clock.GetUtcNow();

    /// <summary>Runs the relay until the client's input ends, the token fires, or the background ends it for an update.</summary>
    /// <remarks>
    /// The client's input is not waited for on the way out: nothing this process does can wake a read parked on a
    /// console's standard input, so the relay's exit must never depend on it.
    /// </remarks>
    /// <param name="cancellationToken">Ends the relay: production fires it when the client's process has gone.</param>
    /// <returns>How it ended.</returns>
    public async Task<RelayEnd> RunAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _started, 1) is not 0)
        {
            throw new InvalidOperationException("A relay engine runs once.");
        }

        using var stopping = new CancellationTokenSource();
        _stopping = stopping.Token;

        // Read before the client's first frame is, so a first call before a list rarely waits for the disk.
        _recordedList = ReadTheRecord();

        // The priority the client gave this process is kept for the first list, and no longer than this.
        Arm(RelayTimer.FirstList, Now + RelayConstants.FirstListBound);

        StartReadingTheClient();

        using var stop = cancellationToken.Register(static state => ((RelayEngine)state!).Post(new StopRequested()), this);

        try
        {
            while (_end is null && await _events.Reader.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false))
            {
                while (_end is null && _events.Reader.TryRead(out var happened))
                {
                    try
                    {
                        await HandleAsync(happened).ConfigureAwait(false);
                    }
                    finally
                    {
                        Leave();
                    }
                }
            }

            if (_end?.Reason is RelayEnding.ForAnUpdate)
            {
                await AnswerWhatArrivedAfterTheEndAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            await ShutDownAsync().ConfigureAwait(false);

            // The record of the list this relay answered is finished before the process can end, so that the
            // relay its client starts next can read it.
            await RecordingFinishedAsync(_end?.Reason is RelayEnding.ForAnUpdate ? RelayConstants.LastWordsBound : Timeout.InfiniteTimeSpan).ConfigureAwait(false);

            // Last: whatever still holds the token, a parked read of the client's input or a finder call, is
            // told the relay has gone.
            await stopping.CancelAsync().ConfigureAwait(false);
        }

        var end = _end ?? new RelayEnd(RelayEnding.ClientWentAway, null);
        RelayLog.Ended(_logger, end.Reason);
        return end;
    }

    /// <summary>
    /// Completes when every event posted so far has been handled, every finder call started so far has come back and
    /// every frame queued for the background has been written.
    /// </summary>
    /// <remarks>
    /// A test waits on it after it moves the clock. A frame that the client or the background writes counts only
    /// from the moment the relay has read it, so a test that writes one waits for its answer, not for this.
    /// </remarks>
    internal Task SettledAsync()
    {
        lock (_settleGate)
        {
            return _pending is 0 ? Task.CompletedTask : _settled.Task;
        }
    }

    private static TaskCompletionSource Settled()
    {
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settled.SetResult();
        return settled;
    }

    private Task HandleAsync(RelayEvent happened) => happened switch
    {
        ClientFrameArrived arrived => OnClientFrameAsync(arrived.Frame, arrived.At, held: false),
        ClientInputEnded => OnClientInputEnded(),
        BackgroundFrameArrived frame when frame.Epoch == _epoch => OnBackgroundFrameAsync(RelayFrame.Read(frame.Bytes)),
        BackgroundEnded ended when ended.Epoch == _epoch => OnBackgroundEndedAsync(),
        LookFinished look => OnLookFinishedAsync(look.Attempt),
        Classified classified => OnClassifiedAsync(classified.Reading),
        Explained explained => OnExplainedAsync(explained),
        TimerFired fired => OnTimerAsync(fired.Timer),
        StopRequested => OnStopRequested(),
        _ => Task.CompletedTask,
    };

    private Task OnTimerAsync(RelayTimer timer) => timer switch
    {
        RelayTimer.Look => OnLookTimer(),
        RelayTimer.Hold => OnHoldTimerAsync(),
        RelayTimer.Answer => OnAnswerTimerAsync(),
        RelayTimer.Probe => OnProbeTimer(),
        RelayTimer.Hang => OnHangTimerAsync(),
        RelayTimer.Report => OnReportTimer(),
        RelayTimer.FirstList => OnFirstListTimer(),
        _ => Task.CompletedTask,
    };

    private Task OnClientInputEnded()
    {
        if (_end is null)
        {
            RelayLog.ClientWentAway(_logger);
            _end = new RelayEnd(RelayEnding.ClientWentAway, null);
        }

        return Task.CompletedTask;
    }

    private Task OnStopRequested()
    {
        _end ??= new RelayEnd(RelayEnding.Cancelled, null);
        return Task.CompletedTask;
    }

    /// <summary>Queues one event for the loop.</summary>
    private void Post(RelayEvent happened)
    {
        Enter();

        if (!_events.Writer.TryWrite(happened))
        {
            Leave();
        }
    }

    /// <summary>Counts one piece of work the loop has not finished.</summary>
    private void Enter()
    {
        lock (_settleGate)
        {
            if (_pending++ is 0)
            {
                _settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    /// <summary>Counts one piece of work finished.</summary>
    private void Leave()
    {
        TaskCompletionSource? settled = null;

        lock (_settleGate)
        {
            if (--_pending is 0)
            {
                settled = _settled;
            }
        }

        _ = settled?.TrySetResult();
    }

    /// <summary>Counts work that runs beside the loop as not finished, until what follows it is done too.</summary>
    /// <param name="work">The work, which was started on the thread pool.</param>
    /// <param name="then">What follows it, however it ended, such as an event for the loop. It runs beside the loop as well.</param>
    /// <returns>A task that completes, and never fails, once both are done.</returns>
    private Task Beside<TWork>(TWork work, Action<TWork>? then = null)
        where TWork : Task
    {
        Enter();

        return work.ContinueWith(
            done =>
            {
                then?.Invoke((TWork)done);
                Leave();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Arms one timer for a moment, or queues its event now when the moment has come.</summary>
    private void Arm(RelayTimer timer, DateTimeOffset at)
    {
        var delay = at - Now;

        if (delay <= TimeSpan.Zero)
        {
            Disarm(timer);
            Post(new TimerFired(timer));
            return;
        }

        if (!_timers.TryGetValue(timer, out var armed))
        {
            armed = _clock.CreateTimer(
                static state => ((TimerState)state!).Fire(),
                new TimerState(this, timer),
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
            _timers[timer] = armed;
        }

        _ = armed.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void Disarm(RelayTimer timer)
    {
        if (_timers.TryGetValue(timer, out var armed))
        {
            _ = armed.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Reads the client's frames on a task of their own, until its input ends.</summary>
    /// <remarks>
    /// The loop above handles nothing while it writes an answer, so what the client sent before it had that answer waits in
    /// the queue meanwhile. This task alone sees it come, which is why it counts the messages and notes the cancellations.
    /// </remarks>
    private void StartReadingTheClient() =>
        _ = Task.Run(async () =>
        {
            try
            {
                await RelayLines.ReadAsync(_clientInput, OnRead, _stopping).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
                // The input ended in a way other than a clean end of file, and it ended all the same.
            }
            finally
            {
                Post(new ClientInputEnded());
            }
        });

    /// <remarks>
    /// The time first, because a call's time counts from here. A long message takes a moment to read, and an answer can go
    /// out meanwhile. The message came before that answer, so whoever counts for the answer waits until this one is counted
    /// and, when it is a cancellation, noted (<see cref="CountOfWhatHasCome"/>).
    /// </remarks>
    private void OnRead(byte[] bytes)
    {
        var at = Now;
        RelayFrame frame;

        lock (_reading)
        {
            frame = RelayFrame.Read(bytes, _lastRead + 1);

            if (CancelledBy(frame) is { } id)
            {
                _ = _cancelsWaiting.TryAdd(id, 0);
            }

            _lastRead++;
        }

        Post(new ClientFrameArrived(frame, at));
    }

    /// <summary>Stops the timers, closes the pipe and refuses every event that arrives after.</summary>
    private async Task ShutDownAsync()
    {
        _ = _events.Writer.TryComplete();

        while (_events.Reader.TryRead(out _))
        {
            Leave();
        }

        foreach (var timer in _timers.Values)
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }

        _timers.Clear();

        // The word that the client has a result is often the last one. Without it the background keeps that result.
        if (_link is { } link)
        {
            await link.WriteTheRestAsync().ConfigureAwait(false);
        }

        await DropTheLinkAsync().ConfigureAwait(false);
    }

    /// <summary>One thing the loop handles.</summary>
    private abstract record RelayEvent;

    /// <summary>A frame of the client.</summary>
    /// <param name="Frame">The frame.</param>
    /// <param name="At">
    /// When it was read. The loop can come to it seconds later, while it waits for a disk, and the client counts its limit on
    /// a call from about this moment.
    /// </param>
    private sealed record ClientFrameArrived(RelayFrame Frame, DateTimeOffset At) : RelayEvent;

    private sealed record ClientInputEnded : RelayEvent;

    /// <summary>A frame from one connection to the background.</summary>
    /// <param name="Epoch">The connection it came on.</param>
    /// <param name="Bytes">The frame.</param>
    private sealed record BackgroundFrameArrived(int Epoch, byte[] Bytes) : RelayEvent;

    /// <summary>One connection to the background ended.</summary>
    /// <param name="Epoch">The connection.</param>
    private sealed record BackgroundEnded(int Epoch) : RelayEvent;

    /// <summary>A look for the background came back.</summary>
    private sealed record LookFinished(Task<Stream?> Attempt) : RelayEvent;

    /// <summary>The client was read: what it needs once an update has ended its relay, and where it keeps its conversation.</summary>
    private sealed record Classified(Task<ClientReading> Reading) : RelayEvent;

    /// <summary>The finder said why there is no background.</summary>
    /// <param name="Epoch">The connection state the question was asked in.</param>
    /// <param name="AskedAt">When the question was asked, which is the newest deadline the answer may decide.</param>
    /// <param name="Reading">The finder's answer, completed one way or another.</param>
    /// <param name="Interrupted">The calls a closed pipe left unanswered, for which this answer decides the sentence.</param>
    private sealed record Explained(int Epoch, DateTimeOffset AskedAt, Task<BackgroundAbsence> Reading, List<Forwarded> Interrupted) : RelayEvent;

    private sealed record TimerFired(RelayTimer Timer) : RelayEvent;

    /// <summary>The token handed to <see cref="RunAsync"/> fired.</summary>
    private sealed record StopRequested : RelayEvent;

    /// <summary>What a timer's callback needs.</summary>
    private sealed record TimerState(RelayEngine Engine, RelayTimer Timer)
    {
        public void Fire() => Engine.Post(new TimerFired(Timer));
    }
}
