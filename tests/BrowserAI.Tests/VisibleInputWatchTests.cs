// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The user's keyboard or mouse input in the browser window of a visible session counts as activity for that
/// session, through one timer for the whole process and four Windows reads for each check.
/// </summary>
/// <remarks>
/// Most tests use a fake desktop and a fake timer, so nothing here touches the keyboard, the mouse or the window in
/// front. The last four cover the shipped numbers, the real reads, the real timer and the product's own watch. Tick
/// counts are in milliseconds, as <c>GetTickCount</c> gives them.
/// </remarks>
internal sealed class VisibleInputWatchTests
{
    /// <summary>The pid that owns the session's browser window.</summary>
    private const int Browser = 4242;

    /// <summary>The pid that owns another application's window.</summary>
    private const int Stranger = 9000;

    /// <summary>The tick count when the first session registers.</summary>
    private const uint Baseline = 1_000_000;

    /// <summary>A window handle of the fake desktop.</summary>
    private static readonly nint BrowserWindow = 0x10010;

    /// <summary>One shipped interval, in milliseconds.</summary>
    private static readonly uint Step = (uint)SessionTimes.VisibleInputCheckInterval.TotalMilliseconds;

    [Test]
    public async Task InputWhileTheSessionsWindowIsInFrontTellsThatSessionOnce()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var session = new Session(Browser);

        using var registration = watch.Watch(session);

        desktop.Show(BrowserWindow, Browser);
        desktop.LastInputTick = Baseline + (Step / 2);
        desktop.Now = Baseline + Step;
        timers.Last.Fire();

        await Assert.That(session.Told).IsEqualTo(1);

        // The same input is still the newest at the next check, and is not new.
        desktop.Now += Step;
        timers.Last.Fire();

        await Assert.That(session.Told).IsEqualTo(1);
    }

    [Test]
    public async Task InputWhileAnotherWindowIsInFrontTellsNobody()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var session = new Session(Browser);

        using var registration = watch.Watch(session);

        desktop.Show(BrowserWindow, Stranger);
        desktop.LastInputTick = Baseline + (Step / 2);
        desktop.Now = Baseline + Step;
        timers.Last.Fire();

        await Assert.That(session.Told).IsEqualTo(0);
    }

    /// <summary>
    /// With no window in front, input counts for nobody, and the check still reads both tick counts. Otherwise that
    /// input would later count for a window the user only switched to.
    /// </summary>
    [Test]
    public async Task ANullWindowInFrontAttributesNothingAndStillMovesTheBaseline()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var session = new Session(Browser);

        using var registration = watch.Watch(session);

        desktop.Show(nint.Zero, Browser);
        desktop.LastInputTick = Baseline + (Step / 2);
        desktop.Now = Baseline + Step;
        desktop.ForgetReads();
        timers.Last.Fire();

        await Assert.That(session.Told).IsEqualTo(0);
        await Assert.That(desktop.LastInputReads).IsEqualTo(1);
        await Assert.That(desktop.TickReads).IsEqualTo(1);

        // The user switches to the browser window and types nothing.
        desktop.Show(BrowserWindow, Browser);
        desktop.Now += Step;
        timers.Last.Fire();

        await Assert.That(session.Told).IsEqualTo(0);
    }

    /// <summary>
    /// A window whose thread reads as zero counts for nobody, even when the pid beside it is the session's, and the
    /// check still reads both tick counts.
    /// </summary>
    [Test]
    public async Task AZeroThreadAttributesNothingAndStillMovesTheBaseline()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var session = new Session(Browser);

        using var registration = watch.Watch(session);

        desktop.Show(BrowserWindow, Browser);
        desktop.Thread = 0;
        desktop.LastInputTick = Baseline + (Step / 2);
        desktop.Now = Baseline + Step;
        desktop.ForgetReads();
        timers.Last.Fire();

        await Assert.That(session.Told).IsEqualTo(0);
        await Assert.That(desktop.LastInputReads).IsEqualTo(1);
        await Assert.That(desktop.TickReads).IsEqualTo(1);

        desktop.Thread = 7;
        desktop.Now += Step;
        timers.Last.Fire();

        await Assert.That(session.Told).IsEqualTo(0);
    }

    /// <summary>The session's window in front without new input tells nobody: being in front is no activity.</summary>
    [Test]
    public async Task NoNewInputTellsNobody()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var session = new Session(Browser);

        using var registration = watch.Watch(session);

        desktop.Show(BrowserWindow, Browser);
        desktop.LastInputTick = Baseline - (Step / 2);
        desktop.Now = Baseline + Step;
        timers.Last.Fire();

        await Assert.That(session.Told).IsEqualTo(0);
    }

    /// <summary>
    /// <c>GetTickCount</c> starts again at zero after 49.7 days. Input made across that moment is new input, and only
    /// once.
    /// </summary>
    /// <remarks>Compared directly, the input's tick would be lower than the baseline and so look older.</remarks>
    [Test]
    public async Task TheComparisonHoldsAcrossTheTickCountWrappingToZero()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var session = new Session(Browser);
        var beforeTheWrap = unchecked(0u - (Step / 2));

        desktop.Now = beforeTheWrap;

        using var registration = watch.Watch(session);

        desktop.Show(BrowserWindow, Browser);
        desktop.LastInputTick = unchecked(beforeTheWrap + (Step * 3 / 4));
        desktop.Now = unchecked(beforeTheWrap + Step);
        timers.Last.Fire();

        // Both readings are past the wrap and the baseline is not.
        await Assert.That(desktop.LastInputTick).IsLessThan(beforeTheWrap);
        await Assert.That(desktop.Now).IsLessThan(beforeTheWrap);
        await Assert.That(session.Told).IsEqualTo(1);

        desktop.Now += Step;
        timers.Last.Fire();

        await Assert.That(session.Told).IsEqualTo(1);
    }

    [Test]
    public async Task ASessionWithNoKnownBrowserIsNeverTold()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var unknown = new Session(null);

        using var registration = watch.Watch(unknown);

        desktop.Show(BrowserWindow, Stranger);
        desktop.LastInputTick = Baseline + (Step / 2);
        desktop.Now = Baseline + Step;
        timers.Last.Fire();

        await Assert.That(unknown.Told).IsEqualTo(0);
    }

    /// <summary>
    /// The timer starts with the first registration and stops with the last, and nothing is read while nothing is
    /// registered.
    /// </summary>
    [Test]
    public async Task OneTimerRunsOnlyWhileASessionIsRegistered()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);

        await Assert.That(timers.Started).IsEqualTo(0);
        await Assert.That(watch.IsRunning).IsFalse();

        var first = watch.Watch(new Session(Browser));
        var second = watch.Watch(new Session(Browser + 4));

        await Assert.That(timers.Started).IsEqualTo(1);
        await Assert.That(watch.IsRunning).IsTrue();

        first.Dispose();

        await Assert.That(timers.Last.Stopped).IsFalse();
        await Assert.That(watch.IsRunning).IsTrue();

        second.Dispose();
        second.Dispose();

        await Assert.That(timers.Last.Stopped).IsTrue();
        await Assert.That(watch.IsRunning).IsFalse();

        // Nothing registered: a check reads nothing at all.
        desktop.ForgetReads();
        watch.Tick();

        await Assert.That(desktop.ForegroundReads + desktop.ThreadReads + desktop.LastInputReads + desktop.TickReads).IsEqualTo(0);

        // The next session starts a new timer.
        using (watch.Watch(new Session(Browser)))
        {
            await Assert.That(timers.Started).IsEqualTo(2);
            await Assert.That(watch.IsRunning).IsTrue();
        }

        await Assert.That(timers.Last.Stopped).IsTrue();
    }

    /// <summary>A check with a hundred sessions registered makes the same four reads as with one.</summary>
    [Test]
    public async Task OneCheckMakesTheSameFourReadsForAHundredSessionsAsForOne()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var sessions = Enumerable.Range(0, 100).Select(index => new Session(Browser + (index * 4))).ToList();
        var registrations = sessions.Select(watch.Watch).ToList();

        desktop.Show(BrowserWindow, Browser);
        desktop.LastInputTick = Baseline + (Step / 2);
        desktop.Now = Baseline + Step;
        desktop.ForgetReads();
        timers.Last.Fire();

        await Assert.That(desktop.ForegroundReads).IsEqualTo(1);
        await Assert.That(desktop.ThreadReads).IsEqualTo(1);
        await Assert.That(desktop.LastInputReads).IsEqualTo(1);
        await Assert.That(desktop.TickReads).IsEqualTo(1);

        // Only the session whose browser is in front was told.
        await Assert.That(sessions[0].Told).IsEqualTo(1);
        await Assert.That(sessions.Skip(1).Sum(session => session.Told)).IsEqualTo(0);

        // Back to one session: the same four.
        foreach (var registration in registrations.Skip(1))
        {
            registration.Dispose();
        }

        desktop.ForgetReads();
        desktop.Now += Step;
        timers.Last.Fire();

        await Assert.That((desktop.ForegroundReads, desktop.ThreadReads, desktop.LastInputReads, desktop.TickReads))
            .IsEqualTo((1, 1, 1, 1));

        registrations[0].Dispose();
    }

    /// <summary>
    /// An idle close asks for a check of its own, and that can come while the timer's check has seen the person's input and
    /// has not told the session yet. The close must not find the session idle then.
    /// </summary>
    [Test]
    public async Task InputThatAnotherCheckIsStillPassingOnIsNotLostToACheckThatComesMeanwhile()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var session = new Session(Browser);
        var told = new List<int>();

        // The timer's check asks this one first, and the other check comes at that moment.
        using var first = watch.Watch(new InterruptedSession(() =>
        {
            told.Add(session.Told);

            // The person has done nothing since, so this check has nothing of its own to tell.
            watch.Tick();
            told.Add(session.Told);
        }));
        using var second = watch.Watch(session);

        desktop.Show(BrowserWindow, Browser);
        desktop.LastInputTick = Baseline + (Step / 2);
        desktop.Now = Baseline + Step;

        timers.Last.Fire();

        await Assert.That(told).IsEquivalentTo([0, 1]);

        // The control: once every session has been told, the same input is not new to any later check.
        var all = session.Told;

        desktop.Now += Step;
        timers.Last.Fire();
        await Assert.That(session.Told).IsEqualTo(all);
    }

    /// <summary>A session that throws when it is told stops neither the other sessions nor the next check.</summary>
    /// <remarks>
    /// In the product two sessions never share a browser. The second one here stands for the rest of the loop.
    /// </remarks>
    [Test]
    public async Task ASessionThatThrowsStopsNeitherTheOthersNorTheNextCheck()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, desktop, timers) = Rig(log);
        var failing = new FailingSession(Browser);
        var other = new Session(Browser);

        using var first = watch.Watch(failing);
        using var second = watch.Watch(other);

        desktop.Show(BrowserWindow, Browser);
        desktop.LastInputTick = Baseline + (Step / 2);
        desktop.Now = Baseline + Step;
        timers.Last.Fire();

        await Assert.That(failing.Told).IsEqualTo(1);
        await Assert.That(other.Told).IsEqualTo(1);
        await Assert.That(log.Records.Count(record => record.EventId.Id is 103 && record.Exception is InvalidOperationException)).IsEqualTo(1);

        desktop.LastInputTick = desktop.Now + (Step / 2);
        desktop.Now += Step;
        timers.Last.Fire();

        await Assert.That(failing.Told).IsEqualTo(2);
        await Assert.That(other.Told).IsEqualTo(2);
    }

    /// <summary>
    /// A timer that Windows will not start refuses no session: the failure is logged, a direct check still works, and
    /// the next registration tries the timer again.
    /// </summary>
    [Test]
    public async Task ATimerThatCannotStartRefusesNoSession()
    {
        using var log = new CapturingLoggerProvider();
        var desktop = new FakeDesktop { Now = Baseline };
        var attempts = 0;
        using var watch = new VisibleInputWatch(
            desktop,
            (_, _, _) =>
            {
                attempts++;
                throw new Win32Exception(1450);
            },
            log.CreateLogger(nameof(VisibleInputWatch)));
        var session = new Session(Browser);

        using var registration = watch.Watch(session);

        await Assert.That(watch.IsRunning).IsFalse();
        await Assert.That(log.Records.Count(record => record.EventId.Id is 102 && record.Level is LogLevel.Warning)).IsEqualTo(1);

        desktop.Show(BrowserWindow, Browser);
        desktop.LastInputTick = Baseline + (Step / 2);
        desktop.Now = Baseline + Step;
        watch.Tick();

        await Assert.That(session.Told).IsEqualTo(1);

        using var another = watch.Watch(new Session(Browser + 4));

        await Assert.That(attempts).IsEqualTo(2);
    }

    /// <summary>The check runs every two seconds, the first time after two as well, and Windows may run it up to a second late.</summary>
    /// <remarks><see cref="SessionTimes"/> says why each number is what it is.</remarks>
    [Test]
    public async Task TheShippedCheckIsEveryTwoSecondsWithASecondOfRoom()
    {
        using var log = new CapturingLoggerProvider();
        var (watch, _, timers) = Rig(log);

        using var registration = watch.Watch(new Session(Browser));

        await Assert.That(timers.Last.Interval).IsEqualTo(TimeSpan.FromSeconds(2));
        await Assert.That(timers.Last.Tolerance).IsEqualTo(TimeSpan.FromSeconds(1));

        // Two seconds from now in units of 100 ns, and the rest in milliseconds.
        await Assert.That(CoalescableTimer.ForWindows(timers.Last.Interval, timers.Last.Tolerance)).IsEqualTo((-20_000_000L, 2_000, 1_000u));
    }

    /// <summary>Windows answers the product's read of the last input.</summary>
    /// <remarks>
    /// It does so only when <c>cbSize</c> is set before the call. The other three reads are made as well, so that a
    /// declaration that does not bind fails here. What they answer depends on the desktop, and is not checked.
    /// </remarks>
    [Test]
    public async Task TheDesktopsLastInputReadIsAnswered()
    {
        var desktop = new VisibleInputWatch.DesktopInput();

        var window = desktop.ForegroundWindow();
        _ = desktop.WindowThread(window, out _);
        _ = desktop.TickCount();

        await Assert.That(desktop.LastInput(out _)).IsTrue();
    }

    /// <summary>
    /// The shipped timer fires once an interval, never sooner than its tolerance allows and not at a longer interval, and
    /// not at all once it is disposed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A real timer. Made with <c>CREATE_WAITABLE_TIMER_MANUAL_RESET</c> it would stay signalled after its first due
    /// time and fire without a pause. The time is taken from before the start, because a busy PC can only make that
    /// longer: between two firings it is short when the thread pool runs the first one late.
    /// </para>
    /// <para>
    /// A busy PC can run any firing late, so no single one says that the timer is too slow. The test waits for three in a
    /// row that lie as close together as the interval and its tolerance have them. A timer that Windows was given twice
    /// the interval for never has such three: they lie seven seconds apart at the least, and five is the most here.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheShippedTimerFiresOnceAnIntervalAndStopsWhenDisposed()
    {
        var stamps = new List<long>();

        var started = Stopwatch.GetTimestamp();
        var timer = CoalescableTimer.Start(
            SessionTimes.VisibleInputCheckInterval,
            SessionTimes.VisibleInputCheckTolerance,
            () =>
            {
                lock (stamps)
                {
                    stamps.Add(Stopwatch.GetTimestamp());
                }
            });

        var threeInARow = (SessionTimes.VisibleInputCheckInterval * 2) + SessionTimes.VisibleInputCheckTolerance;
        bool cameOnTime;

        try
        {
            cameOnTime = await WaitForAsync(() => closestThree() <= threeInARow);
        }
        finally
        {
            timer.Dispose();
        }

        var fired = $"it fired {string.Join(", ", firedAfter())} s after the start";

        await (TestContext.Current?.OutputWriter.WriteLineAsync($"The shipped timer: {fired}") ?? Task.CompletedTask);

        await Assert.That(cameOnTime).IsTrue()
            .Because($"no three firings in a row came within {threeInARow.TotalSeconds} s, so Windows was given a longer interval than {SessionTimes.VisibleInputCheckInterval.TotalSeconds} s; {fired}");

        // How often it can have fired by now. A firing that the thread pool runs late is written down when it gets there,
        // so the list can still grow after the disposal.
        var due = (Stopwatch.GetElapsedTime(started) + SessionTimes.VisibleInputCheckTolerance) / SessionTimes.VisibleInputCheckInterval;
        long third;

        lock (stamps)
        {
            third = stamps[2];
        }

        await Assert.That(Stopwatch.GetElapsedTime(started, third))
            .IsGreaterThanOrEqualTo((SessionTimes.VisibleInputCheckInterval * 3) - SessionTimes.VisibleInputCheckTolerance);

        await Task.Delay(SessionTimes.VisibleInputCheckInterval + SessionTimes.VisibleInputCheckTolerance);

        await Assert.That((double)firedAfter().Count).IsLessThanOrEqualTo(due).Because("a disposed timer still fired");

        TimeSpan closestThree()
        {
            lock (stamps)
            {
                return Enumerable.Range(0, Math.Max(0, stamps.Count - 2))
                    .Select(first => Stopwatch.GetElapsedTime(stamps[first], stamps[first + 2]))
                    .DefaultIfEmpty(TimeSpan.MaxValue)
                    .Min();
            }
        }

        List<string> firedAfter()
        {
            lock (stamps)
            {
                return [.. stamps.Select(stamp => Stopwatch.GetElapsedTime(started, stamp).TotalSeconds.ToString("F1", CultureInfo.InvariantCulture))];
            }
        }
    }

    /// <summary>The product's own watch runs a real timer while a session is registered, and none after that.</summary>
    [Test]
    public async Task TheProductsWatchRunsATimerOnlyWhileASessionIsRegistered()
    {
        using var log = new CapturingLoggerProvider();
        using var watch = VisibleInputWatch.ForThisDesktop(log.CreateLogger(nameof(VisibleInputWatch)));

        await Assert.That(watch.IsRunning).IsFalse();

        using (watch.Watch(new Session(Browser)))
        {
            await Assert.That(watch.IsRunning).IsTrue();
        }

        await Assert.That(watch.IsRunning).IsFalse();
        await Assert.That(log.Records.Count(record => record.EventId.Id is 100)).IsEqualTo(1);
        await Assert.That(log.Records.Count(record => record.EventId.Id is 101)).IsEqualTo(1);
    }

    /// <summary>A watch over a fake desktop and fake timers, with the clock at <see cref="Baseline"/>.</summary>
    private static (VisibleInputWatch Watch, FakeDesktop Desktop, FakeTimers Timers) Rig(CapturingLoggerProvider log)
    {
        var desktop = new FakeDesktop { Now = Baseline };
        var timers = new FakeTimers();

        return (new VisibleInputWatch(desktop, timers.Start, log.CreateLogger(nameof(VisibleInputWatch))), desktop, timers);
    }

    /// <summary>The desktop as a test sets it. Every read is counted.</summary>
    private sealed class FakeDesktop : IInputProbe
    {
        public nint Foreground { get; private set; }

        public uint Thread { get; set; } = 7;

        public int Owner { get; private set; }

        public uint LastInputTick { get; set; }

        public uint Now { get; set; }

        public int ForegroundReads { get; private set; }

        public int ThreadReads { get; private set; }

        public int LastInputReads { get; private set; }

        public int TickReads { get; private set; }

        public void Show(nint window, int owner)
        {
            Foreground = window;
            Owner = owner;
        }

        public void ForgetReads()
        {
            ForegroundReads = 0;
            ThreadReads = 0;
            LastInputReads = 0;
            TickReads = 0;
        }

        public nint ForegroundWindow()
        {
            ForegroundReads++;
            return Foreground;
        }

        // The pid comes back whatever the thread says, so that a test can give a zero thread a pid that would match.
        public uint WindowThread(nint window, out int processId)
        {
            ThreadReads++;
            processId = Owner;
            return Thread;
        }

        public bool LastInput(out uint tick)
        {
            LastInputReads++;
            tick = LastInputTick;
            return true;
        }

        public uint TickCount()
        {
            TickReads++;
            return Now;
        }
    }

    /// <summary>Every timer the watch started, newest last.</summary>
    private sealed class FakeTimers
    {
        private readonly List<FakeTimer> _started = [];

        public int Started => _started.Count;

        public FakeTimer Last => _started[^1];

        public FakeTimer Start(TimeSpan interval, TimeSpan tolerance, Action tick)
        {
            var timer = new FakeTimer(interval, tolerance, tick);

            _started.Add(timer);
            return timer;
        }
    }

    /// <summary>A timer that fires when the test says so.</summary>
    private sealed class FakeTimer(TimeSpan interval, TimeSpan tolerance, Action tick) : IDisposable
    {
        public TimeSpan Interval { get; } = interval;

        public TimeSpan Tolerance { get; } = tolerance;

        public bool Stopped { get; private set; }

        public void Fire() => tick();

        public void Dispose() => Stopped = true;
    }

    /// <summary>A visible session that counts how often it was told.</summary>
    private sealed class Session(int? browser) : IVisibleWindowOwner
    {
        public bool HasAWindowOf(int processId) => processId == browser;

        public int Told { get; private set; }

        public void PersonWasActive() => Told++;
    }

    /// <summary>A session without this window, at which something else happens when it is asked for the first time.</summary>
    private sealed class InterruptedSession(Action meanwhile) : IVisibleWindowOwner
    {
        private bool _asked;

        public bool HasAWindowOf(int processId)
        {
            if (!_asked)
            {
                _asked = true;
                meanwhile();
            }

            return false;
        }

        public void PersonWasActive()
        {
        }
    }

    /// <summary>A visible session that throws every time it is told.</summary>
    private sealed class FailingSession(int? browser) : IVisibleWindowOwner
    {
        public bool HasAWindowOf(int processId) => processId == browser;

        public int Told { get; private set; }

        public void PersonWasActive()
        {
            Told++;
            throw new InvalidOperationException("A planted failure in a session's own answer to input.");
        }
    }
}
