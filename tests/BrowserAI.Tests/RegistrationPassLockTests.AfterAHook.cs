// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Sessions;
using BrowserAI.TestProbe;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <content>
/// What a hook leaves for the pass that begins after it, and what a pass that died leaves for
/// the one that takes over: neither starts a RegisterAI that Velopack would end, or one beside
/// another.
/// </content>
/// <remarks>
/// <b>Added 2026-12-26</b>, when a reading of the lock found that only a pass that had waited
/// for a hook let Velopack's look through the processes go by, that the update hook took no
/// lock, and that a RegisterAI outlives the BrowserAI that started it.
/// </remarks>
internal sealed partial class RegistrationPassLockTests
{
    /// <summary>
    /// A pass that finds the lock free a moment after a hook starts no RegisterAI before
    /// <see cref="ProcessBounds.AfterAnotherPass"/> has gone by since the hook ended, after an
    /// install's and an update's alike.
    /// </summary>
    /// <remarks>
    /// The hook is the product's; its file is then given the time of the arm's clock, which
    /// stands still. Red against a pass that let the time go by only when it had waited, and
    /// against hooks that left no file: RegisterAI ran with the clock standing still.
    /// </remarks>
    /// <param name="update">Whether the hook is the update's.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task APassThatBeginsRightAfterAHookStartsNothingBeforeVelopackHasEndedTheInstall(bool update)
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-right-after");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-right-after-data");
        using var log = new CapturingLoggerProvider();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var ended = HookEnd.In(install.Path);
        var tool = new FakeRegisterAi();
        var clock = new ManualClock();
        var since = ProcessBounds.AfterAnotherPass / 4;

        _ = await HookAsync(update ? RegistrationIntent.Update : RegistrationIntent.Install, image, new FakeRegisterAi(), data.Path);

        await Assert.That(File.Exists(ended)).IsTrue().Because("the hook said nothing of its end");

        clock.Advance(TimeSpan.FromDays(1));
        File.SetLastWriteTimeUtc(ended, clock.GetUtcNow().UtcDateTime);
        clock.Advance(since);

        await using var follower = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), clock);

        var pass = follower.FollowAsync(RegistrationIntent.Start);

        await BackgroundServerRig.WaitUntilAsync(() => clock.TimersCreated > 0 || pass.IsCompleted, "the pass neither let the time go by nor ended");

        clock.Advance(ProcessBounds.AfterAnotherPass - since - TimeSpan.FromTicks(ManualClock.OneTick));

        await Assert.That(pass.IsCompleted).IsFalse();
        await Assert.That(tool.Calls.Count).IsEqualTo(0);

        clock.AdvanceTicks(ManualClock.OneTick);

        var outcome = await pass.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(tool.Calls.Count).IsGreaterThan(0);
        await Assert.That(Waits(log)).IsEqualTo(0).Because("the lock was free");
    }

    /// <summary>
    /// What is left of the time after a hook, for a hook that has just ended, for one at the end
    /// of it, for a clock that was set back since, and for no hook at all; and an uninstall
    /// leaves no file, because its marker stops every pass.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheTimeLeftAfterAHookIsNeverLongerThanTheWholeOfIt()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-hook-end");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-hook-end-data");

        var clock = new ManualClock();
        var whole = ProcessBounds.AfterAnotherPass;
        var second = TimeSpan.FromSeconds(1);

        clock.Advance(TimeSpan.FromDays(1));

        await Assert.That(HookEnd.LeftAfterOneIn(install.Path, clock)).IsEqualTo(TimeSpan.Zero);

        await HookEnd.SayAsync(install.Path, logger: null);

        foreach (var (ago, left) in new[] { (TimeSpan.Zero, whole), (second, whole - second), (whole - second, second), (whole, TimeSpan.Zero), (whole * 2, TimeSpan.Zero), (-second, whole), (-whole, TimeSpan.Zero) })
        {
            File.SetLastWriteTimeUtc(HookEnd.In(install.Path), (clock.GetUtcNow() - ago).UtcDateTime);

            await Assert.That(HookEnd.LeftAfterOneIn(install.Path, clock)).IsEqualTo(left).Because(string.Create(CultureInfo.InvariantCulture, $"a hook that ended {ago.TotalSeconds:0} s ago"));
        }

        File.Delete(HookEnd.In(install.Path));

        _ = await HookAsync(RegistrationIntent.Uninstall, await InstalledLayout.CreateAsync(install.Path), new FakeRegisterAi(), data.Path);

        await Assert.That(File.Exists(HookEnd.In(install.Path))).IsFalse();
        await Assert.That(SettingsRegistration.UninstallUnderWayIn(install.Path)).IsTrue();
    }

    /// <summary>
    /// The update hook holds the lock while it does its steps, and lets it go with them, so that
    /// a background a client starts meanwhile sets nothing up until the hook has ended.
    /// </summary>
    /// <remarks>Red against an update hook that took no lock: a pass beside it got it at once.</remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnUpdateHookHoldsTheLockWhileItRuns()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-update");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-update-data");
        using var log = new CapturingLoggerProvider();

        var image = await InstalledLayout.CreateAsync(install.Path);
        string? beside = null;

        var tasks = new TasksWithALook(async () =>
        {
            await using var asked = await RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, TimeSpan.Zero, log.CreateLogger("beside"));
            beside = asked.NotHeld ?? "it got the lock";
        });

        _ = await HookAsync(RegistrationIntent.Update, image, new FakeRegisterAi(), data.Path, tasks: tasks);

        await Assert.That(beside).IsNotNull().And.Contains("still under way in this install");

        await using var after = await HeldByAnotherAsync(install.Path, data.Path);
    }

    /// <summary>
    /// An update hook that does not get the lock in time does its steps all the same, says that
    /// it did not wait any longer, and leaves the time it ended.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnUpdateThatDoesNotGetTheLockDoesItsStepsAllTheSame()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-update-on");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-update-on-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var userPath = new ScratchUserPath();
        var tasks = new ScratchLogonTasks();

        await using var other = await HeldByAnotherAsync(install.Path, data.Path);

        _ = await HookAsync(RegistrationIntent.Update, image, tool, data.Path, userPath, tasks, TimeSpan.Zero);

        await Assert.That(tool.Calls.Count).IsEqualTo(0);
        await Assert.That(userPath.Writes).IsEqualTo(1);
        await Assert.That(tasks.Registered.Count).IsEqualTo(1);
        await Assert.That(File.Exists(HookEnd.In(install.Path))).IsTrue();
        await Assert.That(await ProbeProcess.ReadProcessLogAsync(data.Path)).Contains("The Update goes on without waiting any longer");
    }

    /// <summary>
    /// A pass that takes over from a background that died while its RegisterAI ran waits for that
    /// RegisterAI before it begins, and says which one it waits for, whether Windows reported the
    /// death or not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The background is the suite's probe, ended while it holds the lock, and the RegisterAI it
    /// leaves is a copy of <c>cmd.exe</c> at the place an install keeps its own, because the
    /// real one is started outside every job for the same reason: it outlives its starter.
    /// </para>
    /// <para>
    /// <b>Windows reports a holder's death to a process that had the mutex open at that moment</b>
    /// and to no other, since a mutex nobody has open is gone. A background that is started again
    /// after the crash is the second case.
    /// </para>
    /// <para>
    /// Red against a lock that took a dead holder's place at once: with the death reported the
    /// pass let only Velopack's time go by, and without it the pass ran at once.
    /// </para>
    /// </remarks>
    /// <param name="reported">Whether the mutex is open here when its holder dies.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task APassThatTakesOverWaitsForTheRegisterAiThatStillRuns(bool reported)
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-died");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-died-data");
        using var shared = await ScratchDirectory.CreateAsync("pass-lock-died-shared");
        using var log = new CapturingLoggerProvider();
        using var scope = new JobObjectScope();

        var image = await InstalledLayout.CreateAsync(install.Path);

        await File.WriteAllTextAsync(SharedRegisterAi.HoldOf(shared.Path, RegistrationProbe.Who), "until it is ended");

        var background = await LaunchTheBackgroundAsync(scope, image, data.Path, shared.Path, RegistrationProbe.Start);

        await BackgroundServerRig.WaitUntilAsync(() => File.Exists(SharedRegisterAi.BegunBy(shared.Path, RegistrationProbe.Who)) || background.HasExited, "the background's pass never began to register");

        var run = await PlantedProcess.StartAtAsync(scope, RegisterAiTool.In(install.Path));

        using var open = reported ? MachineMutex.Create(RegistrationPassLock.NameFor(install.Path, data.Path)) : null;

        await Assert.That(background.TryTerminate()).IsTrue();
        await BackgroundServerRig.WaitUntilAsync(() => background.HasExited, "the background did not end");

        var tool = new FakeRegisterAi();
        var clock = new ManualClock();

        await using var follower = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), clock);

        var pass = follower.FollowAsync(RegistrationIntent.Start);
        var waited = string.Create(CultureInfo.InvariantCulture, $"still runs (pid {run.Id}, started {DateTimeOffset.FromFileTime(ProcessIdentity.CreationTimeOf(run.Id)):o})");

        await BackgroundServerRig.WaitUntilAsync(() => Says(log, waited) || clock.TimersCreated > 0 || pass.IsCompleted, "the pass neither waited for the RegisterAI nor went on");

        await Assert.That(Says(log, waited)).IsTrue().Because(string.Join("\n", log.Records.Select(record => record.Message)));
        await Assert.That(pass.IsCompleted).IsFalse();
        await Assert.That(clock.TimersCreated).IsEqualTo(0).Because("the RegisterAI has not ended yet");
        await Assert.That(tool.Calls.Count).IsEqualTo(0);
        await Assert.That(Says(log, "ended before it had finished")).IsEqualTo(reported);

        await Assert.That(run.TryTerminate()).IsTrue();
        await BackgroundServerRig.WaitUntilAsync(() => clock.TimersCreated > 0 || pass.IsCompleted, "the pass did not go on once the RegisterAI had ended");
        await Assert.That(tool.Calls.Count).IsEqualTo(0);

        clock.Advance(ProcessBounds.AfterAnotherPass);

        var outcome = await pass.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(InstalledLayout.ServerIn(install.Path));
    }

    /// <summary>
    /// A RegisterAI that has run for longer than one may hangs, as one left suspended does, and
    /// keeps no pass waiting; a moment before that it still does.
    /// </summary>
    /// <remarks>
    /// The run's age is the arm's clock's to give. Red against a lock that waited for each
    /// RegisterAI it met: every start and every change on the page waited for one that never ends.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARegisterAiThatHangsKeepsNoPassWaiting()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-hangs");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-hangs-data");
        using var log = new CapturingLoggerProvider();
        using var scope = new JobObjectScope();

        var run = await PlantedProcess.StartAtAsync(scope, RegisterAiTool.In(install.Path));
        var clock = new ManualClock();

        clock.Advance(DateTimeOffset.FromFileTime(ProcessIdentity.CreationTimeOf(run.Id)) + ProcessBounds.RegisterAiBudget - TimeSpan.FromTicks(ManualClock.OneTick) - clock.GetUtcNow());

        await using (var met = await RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, TimeSpan.Zero, log.CreateLogger("lock"), clock: clock))
        {
            await Assert.That(met.Held).IsTrue();
            await Assert.That(met.MetAnother).IsTrue().Because("it still had a moment of its time");
        }

        clock.AdvanceTicks(ManualClock.OneTick);

        await using var taken = await RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, TimeSpan.Zero, log.CreateLogger("lock"), clock: clock);

        await Assert.That(taken.Held).IsTrue();
        await Assert.That(taken.MetAnother).IsFalse();
        await Assert.That(taken.Waited).IsEqualTo(TimeSpan.Zero);
        await Assert.That(Says(log, "so it hangs")).IsTrue();
        await Assert.That(run.HasExited).IsFalse();
    }

    /// <summary>
    /// A run of RegisterAI this process started itself keeps no pass of it waiting: the page
    /// reads how each client stands while a pass runs.
    /// </summary>
    /// <remarks>
    /// Red against a lock that waited for every RegisterAI of the install: it met one and waited
    /// for nothing it had to. The run is a copy of <c>ping.exe</c> asking this computer, because
    /// it runs for a set time without a standard input.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARunOfThisProcessKeepsNoPassWaiting()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-own-run");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-own-run-data");
        using var log = new CapturingLoggerProvider();

        var executable = RegisterAiTool.In(install.Path);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        await TestFiles.CopyAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe"), executable, overwrite: false);

        var reading = new RegisterAiTool(executable).RunAsync(["-n", "300", "127.0.0.1"], TestDefaults.ProcessHang);
        HeldProcess? run = null;

        try
        {
            await BackgroundServerRig.WaitUntilAsync(
                () =>
                {
                    run ??= BrowserProcesses.HoldRunning(executable).SingleOrDefault();
                    return (run is not null && RegisterAiTool.StartedByThisProcess(run.ProcessId)) || reading.IsCompleted;
                },
                "the run was never seen");

            await Assert.That(run).IsNotNull();
            await SpawnRecord.AddAsync(run!.ProcessId);

            await using var taken = await RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, TimeSpan.Zero, log.CreateLogger("lock"));

            await Assert.That(taken.Held).IsTrue();
            await Assert.That(taken.MetAnother).IsFalse();
            await Assert.That(taken.Waited).IsEqualTo(TimeSpan.Zero);
            await Assert.That(log.Records.Count).IsEqualTo(0);
        }
        finally
        {
            if (run is not null)
            {
                ProcessIdentity.Terminate(run.ProcessId, run.CreatedFileTime);
                run.Dispose();
            }
        }

        _ = await reading.WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(RegisterAiTool.StartedByThisProcess(run!.ProcessId)).IsFalse();
    }

    /// <summary>
    /// A run this process has started and not listed yet, and one that has just ended, are its own
    /// to a pass that takes the lock at that moment.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28.</b> A run is another process's when its pid is not on the list of this
    /// one's, and Windows shows it before the list can: a page that read the apps as a switch was
    /// turned made the change wait 10 s for a BrowserAI that was not there. The arm holds one run
    /// between its start and the list, takes the lock, and ends another run meanwhile.
    /// </para>
    /// <para>
    /// <b>Red against a lock that looked without waiting for either</b>: it was taken while the run
    /// was held, and had met another. And red against a run that left the list by itself: it ended
    /// while the look could still find it. <b>The two seconds are what a lock or a run without the
    /// wait gets to show itself in</b>, and none is asserted on.
    /// </para>
    /// <para>
    /// <b>It runs beside nothing</b>, because for those two seconds no other RegisterAI of this test
    /// host can start.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    [NotInParallel]
    public async Task ARunOfThisProcessThatIsStartingOrEndingKeepsNoPassWaiting()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-own-start");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-own-start-data");
        using var log = new CapturingLoggerProvider();

        var executable = RegisterAiTool.In(install.Path);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        await TestFiles.CopyAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe"), executable, overwrite: false);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string[] forLong = ["-n", "300", "127.0.0.1"];
        var held = new List<HeldProcess>();
        var runs = new List<Task<ToolRun>>();

        try
        {
            // One that is on the list, and is ended below.
            var ending = new RegisterAiTool(executable).RunAsync(forLong, TestDefaults.ProcessHang);

            runs.Add(ending);
            await BackgroundServerRig.WaitUntilAsync(() => SeenOn(executable, held, 1) || ending.IsCompleted, "the first run was never seen");
            await Assert.That(held.Count).IsEqualTo(1);

            var first = held[0];

            await SpawnRecord.AddAsync(first.ProcessId);
            await BackgroundServerRig.WaitUntilAsync(() => RegisterAiTool.StartedByThisProcess(first.ProcessId) || ending.IsCompleted, "the first run was never listed");

            // One that Windows shows and the list does not.
            var starting = new RegisterAiTool(executable)
            {
                BeforeListed = () =>
                {
                    started.SetResult();
                    return goOn.Task;
                },
            }.RunAsync(forLong, TestDefaults.ProcessHang);

            runs.Add(starting);
            _ = await Task.WhenAny(started.Task, starting).WaitAsync(TestDefaults.ProcessHang);
            await Assert.That(SeenOn(executable, held, 2)).IsTrue();
            await SpawnRecord.AddAsync(held[1].ProcessId);
            await Assert.That(RegisterAiTool.StartedByThisProcess(held[1].ProcessId)).IsFalse();

            var taking = RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, TimeSpan.Zero, log.CreateLogger("lock"));

            // Ended, and held by this arm no longer, so that nothing but its own run keeps it visible.
            ProcessIdentity.Terminate(first.ProcessId, first.CreatedFileTime);
            _ = held.Remove(first);
            first.Dispose();

            using (var over = new CancellationTokenSource())
            {
                _ = await Task.WhenAny(Task.WhenAll(taking, ending), Task.Delay(TimeSpan.FromSeconds(2), over.Token));
                await over.CancelAsync();
            }

            var tookTheLock = taking.IsCompleted;
            var leftTheList = ending.IsCompleted || !RegisterAiTool.StartedByThisProcess(first.ProcessId);

            goOn.SetResult();

            await using var taken = await taking.WaitAsync(TestDefaults.ProcessHang);

            await Assert.That(tookTheLock).IsFalse().Because("the pass looked for other runs while this process had one it had not listed");
            await Assert.That(leftTheList).IsFalse().Because("a run left the list while a pass could be looking for it");
            await Assert.That(taken.Held).IsTrue();
            await Assert.That(taken.MetAnother).IsFalse();
            await Assert.That(taken.Waited).IsEqualTo(TimeSpan.Zero);
            await Assert.That(log.Records.Count).IsEqualTo(0);
        }
        finally
        {
            _ = goOn.TrySetResult();
            _ = SeenOn(executable, held, 2);

            foreach (var run in held)
            {
                if (!await HandleWaits.WhenSignaledAsync(run, TimeSpan.Zero))
                {
                    ProcessIdentity.Terminate(run.ProcessId, run.CreatedFileTime);
                }

                run.Dispose();
            }
        }

        _ = await Task.WhenAll(runs).WaitAsync(TestDefaults.ProcessHang);
        await Assert.That(held.Exists(run => RegisterAiTool.StartedByThisProcess(run.ProcessId))).IsFalse();
    }

    /// <summary>Holds every run of an executable that is not held yet, and says whether there are as many as asked.</summary>
    /// <param name="executable">The executable, a copy in the arm's own folder.</param>
    /// <param name="held">The runs held so far, which this adds to.</param>
    /// <param name="wanted">How many there are to be.</param>
    /// <returns>Whether there are.</returns>
    private static bool SeenOn(string executable, List<HeldProcess> held, int wanted)
    {
        foreach (var run in BrowserProcesses.HoldRunning(executable))
        {
            if (held.Exists(each => each.ProcessId == run.ProcessId && each.CreatedFileTime == run.CreatedFileTime))
            {
                run.Dispose();
            }
            else
            {
                held.Add(run);
            }
        }

        return held.Count >= wanted;
    }

    /// <summary>
    /// A lock Windows does not let this process open is another pass's and is waited for, by
    /// asking again until it is gone.
    /// </summary>
    /// <remarks>
    /// The mutex here refuses this user, as one made by a hook of a Setup that ran with more
    /// rights in another sign-in may. Red against a lock that took the refusal for one that
    /// lasts: the start's pass ended, and nothing followed the settings until the next start.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALockThisProcessMayNotOpenIsWaitedFor()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-access");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-access-data");
        using var log = new CapturingLoggerProvider();
        using var identity = WindowsIdentity.GetCurrent();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var name = RegistrationPassLock.NameFor(install.Path, data.Path);
        var security = new MutexSecurity();

        security.AddAccessRule(new MutexAccessRule(identity.User!, MutexRights.FullControl, AccessControlType.Deny));

        var elsewhere = MutexAcl.Create(initiallyOwned: false, name, out _, security);

        try
        {
            await Assert.That(() => MachineMutex.Create(name)).Throws<UnauthorizedAccessException>();

            await using (var refused = await RegistrationPassLock.TakeAsync(RegistrationIntent.Settings, install.Path, data.Path, TimeSpan.Zero, log.CreateLogger("lock")))
            {
                await Assert.That(refused.Held).IsFalse();
                await Assert.That(refused.MayComeFree).IsTrue();
                await Assert.That(refused.NotHeld).Contains("still under way in this install");
            }

            var tool = new FakeRegisterAi();
            var clock = new ManualClock();

            await using var follower = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), clock);

            var start = follower.FollowAfterStartingAsync();

            await BackgroundServerRig.WaitUntilAsync(() => Waits(log) > 0 || start.IsCompleted, "the start neither waited nor ended");
            await Assert.That(start.IsCompleted).IsFalse();

            elsewhere.Dispose();

            await BackgroundServerRig.WaitUntilAsync(() => clock.TimersCreated > 0 || start.IsCompleted, "the start did not take the lock once it had gone");

            clock.Advance(ProcessBounds.AfterAnotherPass);

            var outcome = await start.WaitAsync(TestDefaults.InProcessHang);

            await Assert.That(outcome.NotFollowed).IsNull();
            await Assert.That(tool.Calls.Count).IsGreaterThan(0);
        }
        finally
        {
            elsewhere.Dispose();
        }
    }

    /// <summary>Whether a record says something.</summary>
    private static bool Says(CapturingLoggerProvider log, string what) =>
        log.Records.Any(record => record.Message.Contains(what, StringComparison.Ordinal));

    /// <summary>A scheduler that looks at something while the hook registers its task.</summary>
    /// <param name="look">What it does first.</param>
    private sealed class TasksWithALook(Func<Task> look) : ILogonTasks
    {
        private readonly ScratchLogonTasks _tasks = new();

        public async Task<TaskReport> RegisterAsync(string name, string definition)
        {
            await look();
            return await _tasks.RegisterAsync(name, definition);
        }

        public Task<TaskReport> RemoveAsync(string name) => _tasks.RemoveAsync(name);

        public Task<TaskReport> RunAsync(string name, string argument) => _tasks.RunAsync(name, argument);
    }
}
