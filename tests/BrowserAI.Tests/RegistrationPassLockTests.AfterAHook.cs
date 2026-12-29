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
/// What a hook leaves for the pass that begins after it, and what a pass that died leaves for the
/// one that takes over: neither starts a RegisterAI that Velopack would end, or one beside
/// another.
/// </content>
internal sealed partial class RegistrationPassLockTests
{
    /// <summary>
    /// A pass that finds the lock free a moment after a hook starts no RegisterAI until
    /// <see cref="ProcessBounds.AfterAnotherPass"/> has gone by since the hook ended.
    /// </summary>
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

        await WaitUntilAsync(() => clock.TimersCreated > 0 || pass.IsCompleted, "the pass neither let the time go by nor ended");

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
    /// What is left of the time after a hook: for one that has just ended, for one at the end of it,
    /// for a clock that was set back, and for no hook at all. An uninstall leaves no file, because its
    /// marker stops every pass.
    /// </summary>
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
    /// The update hook holds the lock until its steps are done, so that a background a client starts
    /// meanwhile sets nothing up before the hook has ended.
    /// </summary>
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
    /// An update hook that does not get the lock in time does its steps all the same, says so in the
    /// log, and leaves the time it ended.
    /// </summary>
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
    /// RegisterAI before it begins, and says which one it waits for.
    /// </summary>
    /// <remarks>
    /// Windows reports a holder's death only to a process that had the mutex open at that moment: a
    /// mutex that nobody has open is gone. A background that starts again after a crash gets no
    /// report, so both cases are here. The planted RegisterAI runs outside the background's job, as
    /// the real one does, and so it outlives its starter.
    /// </remarks>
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

        await WaitUntilAsync(() => File.Exists(SharedRegisterAi.BegunBy(shared.Path, RegistrationProbe.Who)) || background.HasExited, "the background's pass never began to register");

        var run = await PlantedProcess.StartAtAsync(scope, RegisterAiTool.In(install.Path));

        using var open = reported ? MachineMutex.Create(RegistrationPassLock.NameFor(install.Path, data.Path)) : null;

        await Assert.That(background.TryTerminate()).IsTrue();
        await WaitUntilAsync(() => background.HasExited, "the background did not end");

        var tool = new FakeRegisterAi();
        var clock = new ManualClock();

        await using var follower = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), clock);

        var pass = follower.FollowAsync(RegistrationIntent.Start);
        var waited = string.Create(CultureInfo.InvariantCulture, $"still runs (pid {run.Id}, started {DateTimeOffset.FromFileTime(ProcessIdentity.CreationTimeOf(run.Id)):o})");

        // The wait's own bound is the first timer on this clock.
        await WaitUntilAsync(() => clock.TimersCreated > 0 || pass.IsCompleted, "the pass neither waited for the RegisterAI nor went on");

        await Assert.That(Says(log, waited)).IsTrue().Because(string.Join("\n", log.Records.Select(record => record.Message)));
        await Assert.That(pass.IsCompleted).IsFalse();
        await Assert.That(clock.TimersCreated).IsEqualTo(1).Because("the RegisterAI has not ended yet");
        await Assert.That(Says(log, "goes on without waiting any longer")).IsFalse().Because("the wait ran out although the clock stood still");
        await Assert.That(tool.Calls.Count).IsEqualTo(0);
        await Assert.That(Says(log, "ended before it had finished")).IsEqualTo(reported);

        await Assert.That(run.TryTerminate()).IsTrue();
        await WaitUntilAsync(() => clock.TimersCreated > 1 || pass.IsCompleted, "the pass did not go on once the RegisterAI had ended");
        await Assert.That(tool.Calls.Count).IsEqualTo(0);

        clock.Advance(ProcessBounds.AfterAnotherPass);

        var outcome = await pass.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(InstalledLayout.ServerIn(install.Path));
    }

    /// <summary>
    /// A RegisterAI that has run for longer than one may is taken to hang, as one left suspended
    /// does, and keeps no pass waiting. A moment before that it still does.
    /// </summary>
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
    /// A RegisterAI that still runs when the wait for it is over is left alone: the pass says so and
    /// begins.
    /// </summary>
    [Test]
    public async Task ARegisterAiThatOutlastsTheWaitIsLeftAlone()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-outlasts");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-outlasts-data");
        using var log = new CapturingLoggerProvider();
        using var scope = new JobObjectScope();

        var run = await PlantedProcess.StartAtAsync(scope, RegisterAiTool.In(install.Path));
        var clock = new ManualClock();

        // As long after the run began as it is, so that the run has all of its time left.
        clock.Advance(DateTimeOffset.FromFileTime(ProcessIdentity.CreationTimeOf(run.Id)) - clock.GetUtcNow());

        var taking = RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, RegistrationPassLock.BackgroundWait, log.CreateLogger("lock"), clock: clock);

        await WaitUntilAsync(() => clock.TimersCreated > 0 || taking.IsCompleted, "the pass did not wait for the RegisterAI");
        await Assert.That(taking.IsCompleted).IsFalse();

        clock.Advance(ProcessBounds.RegisterAiBudget);

        await using var taken = await taking.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(taken.Held).IsTrue();
        await Assert.That(taken.MetAnother).IsTrue();
        await Assert.That(Says(log, string.Create(CultureInfo.InvariantCulture, $"The RegisterAI with pid {run.Id} still runs, and this set-up (Start) goes on without waiting any longer"))).IsTrue()
            .Because(string.Join("\n", log.Records.Select(record => record.Message)));
        await Assert.That(run.HasExited).IsFalse();
    }

    /// <summary>
    /// The bound of that wait runs on the wait's own clock, from the moment the lock is held. A look for
    /// the runs that takes longer than the bound on a busy PC leaves the wait whole, and one that takes the
    /// whole bound on that clock leaves none.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WhatTheLookForARunTakesCountsOnTheClockOfTheWait(bool onTheClock)
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-look");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-look-data");
        using var log = new CapturingLoggerProvider();
        using var scope = new JobObjectScope();

        _ = await PlantedProcess.StartAtAsync(scope, RegisterAiTool.In(install.Path));

        // It begins long before that run, which so keeps the whole of its own time.
        var clock = new ManualClock();

        // Longer than all of this may really take, or shorter than the look below really takes.
        var bound = onTheClock ? TestDefaults.InProcessHang : TimeSpan.FromMilliseconds(50);

        var taking = RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, bound, log.CreateLogger("lock"), clock, lookAsync);

        await WaitUntilAsync(() => clock.TimersCreated > 0 || taking.IsCompleted, "the pass neither waited for the RegisterAI nor went on");
        await Assert.That(clock.TimersCreated).IsEqualTo(onTheClock ? 0 : 1);

        clock.Advance(bound);

        await using var taken = await taking.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(taken.Held).IsTrue();
        await Assert.That(taken.MetAnother).IsTrue();
        await Assert.That(Says(log, "goes on without waiting any longer")).IsTrue();

        async Task<IReadOnlyList<HeldProcess>> lookAsync(string installRoot, CancellationToken stopping)
        {
            if (onTheClock)
            {
                clock.Advance(bound);
            }
            else
            {
                await Task.Delay(bound * 2, stopping);
            }

            return await RegisterAiTool.HoldRunsOfOthersAsync(installRoot, stopping);
        }
    }

    /// <summary>
    /// A run of RegisterAI that this process started itself keeps no pass of it waiting, because the
    /// page reads how each client stands while a pass runs.
    /// </summary>
    /// <remarks>The run is a copy of <c>ping.exe</c>, which runs for a set time without a standard input.</remarks>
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
            await WaitUntilAsync(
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
    /// A run this process has started and not listed yet, and one that has just ended, count as its
    /// own for a pass that takes the lock at that moment.
    /// </summary>
    /// <remarks>
    /// A run is another process's when its pid is not on this process's list, and Windows shows a new
    /// process before the list can. So the pass and the run that ends both have to wait here until the
    /// start is done. Each is looked at once it has asked for its turn: a pass that does not wait has
    /// its answer by then, and a run that does not wait never asks.
    /// </remarks>
    [Test]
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
        var looks = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var leaves = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        string[] forLong = ["-n", "300", "127.0.0.1"];
        var held = new List<HeldProcess>();
        var runs = new List<Task<ToolRun>>();
        var ids = new List<int>();

        try
        {
            // One that is on the list, and is ended below.
            var ending = new RegisterAiTool(executable) { WhenLeaving = leaves.SetResult }.RunAsync(forLong, TestDefaults.ProcessHang);

            runs.Add(ending);
            await WaitUntilAsync(() => SeenOn(executable, held, 1) || ending.IsCompleted, "the first run was never seen");
            await Assert.That(held.Count).IsEqualTo(1);

            var first = held[0];

            ids.Add(first.ProcessId);
            await SpawnRecord.AddAsync(first.ProcessId);
            await WaitUntilAsync(() => RegisterAiTool.StartedByThisProcess(first.ProcessId) || ending.IsCompleted, "the first run was never listed");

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
            ids.Add(held[1].ProcessId);
            await SpawnRecord.AddAsync(ids[1]);
            await Assert.That(RegisterAiTool.StartedByThisProcess(ids[1])).IsFalse();

            var taking = RegistrationPassLock.TakeAsync(
                RegistrationIntent.Start,
                install.Path,
                data.Path,
                TimeSpan.Zero,
                log.CreateLogger("lock"),
                runsOfOthers: (installRoot, stopping) =>
                {
                    var look = RegisterAiTool.HoldRunsOfOthersAsync(installRoot, stopping);

                    _ = looks.TrySetResult(look);
                    return look;
                });

            // Ended, and no longer held here, so that only its own run keeps it visible.
            ProcessIdentity.Terminate(first.ProcessId, first.CreatedFileTime);
            _ = held.Remove(first);
            first.Dispose();

            _ = await Task.WhenAny(looks.Task, taking).WaitAsync(TestDefaults.ProcessHang);
            _ = await Task.WhenAny(leaves.Task, ending).WaitAsync(TestDefaults.ProcessHang);

            var looked = !looks.Task.IsCompleted || (await looks.Task).IsCompleted;
            var leftTheList = !leaves.Task.IsCompleted || (await leaves.Task).IsCompleted || !RegisterAiTool.StartedByThisProcess(ids[0]);

            goOn.SetResult();

            await using var taken = await taking.WaitAsync(TestDefaults.ProcessHang);

            await Assert.That(looked).IsFalse().Because("the pass looked for other runs while this process had one it had not listed");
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
        await Assert.That(ids.Count).IsEqualTo(2);
        await Assert.That(ids.Exists(RegisterAiTool.StartedByThisProcess)).IsFalse();
    }

    /// <summary>
    /// A start of another install's RegisterAI in this process keeps no pass waiting: the pass looks for the runs of
    /// its own install's file.
    /// </summary>
    /// <remarks>
    /// The test host holds many installs. When their passes queue for each other, the hooks among them run out of the
    /// time that Velopack gives.
    /// </remarks>
    [Test]
    public async Task AStartOfAnotherInstallsRegisterAiKeepsNoPassWaiting()
    {
        using var other = await ScratchDirectory.CreateAsync("pass-lock-other-start");
        using var install = await ScratchDirectory.CreateAsync("pass-lock-beside-it");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-beside-it-data");
        using var log = new CapturingLoggerProvider();

        var executable = RegisterAiTool.In(other.Path);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        await TestFiles.CopyAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe"), executable, overwrite: false);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // One ping, so that it ends by itself.
        var starting = new RegisterAiTool(executable)
        {
            BeforeListed = () =>
            {
                started.SetResult();
                return goOn.Task;
            },
        }.RunAsync(["-n", "1", "127.0.0.1"], TestDefaults.ProcessHang);

        try
        {
            _ = await Task.WhenAny(started.Task, starting).WaitAsync(TestDefaults.ProcessHang);

            await using var taken = await RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, TimeSpan.Zero, log.CreateLogger("lock")).WaitAsync(TestDefaults.InProcessHang);

            await Assert.That(taken.Held).IsTrue();
            await Assert.That(starting.IsCompleted).IsFalse().Because("the other start has to be under way all this time");
        }
        finally
        {
            _ = goOn.TrySetResult();
        }

        await Assert.That((await starting.WaitAsync(TestDefaults.ProcessHang)).ExitCode).IsEqualTo(0);
    }

    /// <summary>Holds every run of an executable that is not held yet, and says whether there are as many as asked.</summary>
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
    /// A lock Windows does not let this process open belongs to another pass and is waited for, by
    /// asking again until it is gone.
    /// </summary>
    /// <remarks>
    /// The mutex here refuses this user, as one made by the hook of a Setup that ran with more rights
    /// may.
    /// </remarks>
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

            await WaitUntilAsync(() => Waits(log) > 0 || start.IsCompleted, "the start neither waited nor ended");
            await Assert.That(start.IsCompleted).IsFalse();

            elsewhere.Dispose();

            await WaitUntilAsync(() => clock.TimersCreated > 0 || start.IsCompleted, "the start did not take the lock once it had gone");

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

    /// <summary>
    /// A lock that another account has under this name is no pass of this user, so no pass waits for it. One account
    /// cannot make such a lock, so this asks the decision and not the wait.
    /// </summary>
    [Test]
    public async Task ALockKnownToBeAnotherAccountsIsNotWaitedFor()
    {
        await Assert.That(RegistrationPassLock.MayEnd(LockNotOursException.For(new OtherAccount(@"PC\bob")))).IsFalse();

        await Assert.That(RegistrationPassLock.MayEnd(LockNotOursException.For(new OtherAccount(null)))).IsTrue();
        await Assert.That(RegistrationPassLock.MayEnd(LockNotOursException.For(other: null))).IsTrue();
        await Assert.That(RegistrationPassLock.MayEnd(new UnauthorizedAccessException())).IsTrue();
    }

    private static bool Says(CapturingLoggerProvider log, string what) =>
        log.Records.Any(record => record.Message.Contains(what, StringComparison.Ordinal));

    /// <summary>A scheduler that looks at something while the hook registers its task.</summary>
    private sealed class TasksWithALook(Func<Task> look) : ILogonTasks
    {
        private readonly ScratchLogonTasks _tasks = new();

        public async Task<TaskReport> RegisterAsync(string name, string definition)
        {
            await look();
            return await _tasks.RegisterAsync(name, definition);
        }

        public async Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false)
        {
            await look();
            return await _tasks.ReplaceAsync(name, definition, disabledDefinition, orCreate);
        }

        public Task<TaskReport> RemoveAsync(string name) => _tasks.RemoveAsync(name);

        public Task<TaskReport> RunAsync(string name, string argument) => _tasks.RunAsync(name, argument);
    }
}
