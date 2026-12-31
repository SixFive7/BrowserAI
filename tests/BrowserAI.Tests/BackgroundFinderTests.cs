// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// How a relay learns why it has no background: which reason outranks another, each answer, and the one thing
/// it writes, the moment a crash was first found.
/// </summary>
/// <remarks>
/// The order: an updater running from this install, then the record (a starting background or a crash), then
/// a build that is not installed, and last the task, which is read and never changed. Every look goes
/// through the settings' seams, so no updater, task or background is looked for on this PC.
/// </remarks>
internal sealed class BackgroundFinderTests
{
    private const string TaskName = "BrowserAI.app.scratch sign-in finder-tests";

    private const string Executable = @"C:\Users\someone\builds\BrowserAI.exe";

    /// <summary>
    /// During an install nothing the record or the task says is about the background the update will start. An
    /// updater that cannot be looked for is read as none, and the log says so.
    /// </summary>
    [Test]
    public async Task AnUpdaterRunningFromThisInstallOutranksARecordedCrashAndTheTask()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-updater");
        using var install = await ScratchDirectory.CreateAsync("finder-updater-install");

        var seams = new FinderSeams { UpdaterRuns = true, Task = new ScheduledTaskReading(ScheduledTaskState.Missing, null) };
        using var logs = new CapturingLoggerProvider();
        var settings = Settings(data.Path, install.Path, TaskName, seams, new ManualClock());

        await HandWrittenRecord.GoneAsync(settings.RecordPath);
        await OthersLetGoOfTheRecordAsync(settings);

        using var finder = new BackgroundFinder(settings, logs.CreateLogger("BrowserAI.Relay"));

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsTypeOf<BackgroundAbsence.UpdateInstalling>();
        await Assert.That(string.Join(" | ", seams.UpdatersLookedFor)).IsEqualTo(install.Path);
        await Assert.That(seams.UpdatersLetGo).IsEqualTo(1).Because("the updater found was held past the look");
        await Assert.That(seams.TasksRead).IsEmpty();
        await Assert.That((await BackgroundRecord.ReadAsync(settings.RecordPath))!.ExitedAt).IsNull().Because("nothing below the updater was even read");

        // Gone: the crash it outranked.
        seams.UpdaterRuns = false;

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsTypeOf<BackgroundAbsence.Crashed>();

        // An updater that cannot be looked for.
        seams.UpdaterUnreadable = true;
        _ = await BackgroundRecord.ClearAsync(settings.RecordPath, (await BackgroundRecord.ReadAsync(settings.RecordPath))!);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.NotRunning(TaskState.Missing, TaskName, null));
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 23 && record.Level is LogLevel.Warning)).IsEqualTo(1);
    }

    /// <summary>
    /// A starting background is held for and a crash is answered at once. A clean end, at a stop, a sign-out or
    /// the task's End, is no crash, and the task is read.
    /// </summary>
    [Test]
    public async Task ALiveRecordIsAStartAGoneOneACrashAndACleanEndNeither()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-records");
        using var install = await ScratchDirectory.CreateAsync("finder-records-install");

        var seams = new FinderSeams();
        var clock = new ManualClock();
        var settings = Settings(data.Path, install.Path, TaskName, seams, clock);

        using var finder = new BackgroundFinder(settings, NullLogger.Instance);

        // Alive: this process's own record.
        _ = await BackgroundRecord.StartedAsync(settings.RecordPath, BackgroundServerRig.Build, "image", HandWrittenRecord.StartedAt);
        await OthersLetGoOfTheRecordAsync(settings);

        // With the moment the process was created, which decides whether a person is asked to end it.
        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null))
            .IsEqualTo(new BackgroundAbsence.Starting(Environment.ProcessId, DateTimeOffset.FromFileTime(ProcessLiveness.CreationTimeOfThisProcess())));

        // Gone, with what a relay that held it saw.
        var exitedAt = HandWrittenRecord.StartedAt.AddMinutes(17);
        await HandWrittenRecord.GoneAsync(settings.RecordPath, exitCode: unchecked((int)0xC0000409), exitedAt);
        await OthersLetGoOfTheRecordAsync(settings);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null))
            .IsEqualTo(new BackgroundAbsence.Crashed(exitedAt, unchecked((int)0xC0000409), settings.LogAt(default)));

        // Gone, with nothing recorded: the moment this relay found it gone, and no code.
        await HandWrittenRecord.GoneAsync(settings.RecordPath);
        await OthersLetGoOfTheRecordAsync(settings);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null))
            .IsEqualTo(new BackgroundAbsence.Crashed(clock.GetUtcNow(), null, settings.LogAt(default)));

        await Assert.That(seams.TasksRead).IsEmpty().Because("a start and a crash are answered from the record alone");

        // Ended cleanly, gone or not: no crash, and the task says the rest.
        await HandWrittenRecord.WriteAsync(settings.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess() - 1, ended: nameof(BackgroundEnd.EndCommand));
        await OthersLetGoOfTheRecordAsync(settings);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.NotRunning(TaskState.Ready, TaskName, null));

        _ = await BackgroundRecord.StartedAsync(settings.RecordPath, BackgroundServerRig.Build, "image", HandWrittenRecord.StartedAt);
        await OthersLetGoOfTheRecordAsync(settings);
        _ = await BackgroundRecord.EndedCleanlyAsync(settings.RecordPath, BackgroundEnd.Stopped, HandWrittenRecord.StartedAt.AddHours(2));

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.NotRunning(TaskState.Ready, TaskName, null));
        await Assert.That(seams.TasksRead.Count).IsEqualTo(2);
    }

    /// <summary>
    /// Nothing writes an end when the power goes. A background from before Windows started ended with the PC, so a
    /// call is held for the one the sign-in task starts, and the record is left as it is.
    /// </summary>
    /// <remarks>
    /// Both halves read the same record, of a background created one tick before this process, and move the
    /// moment Windows started to either side of it.
    /// </remarks>
    [Test]
    public async Task ABackgroundFromBeforeWindowsStartedIsNotRunningAndOneFromAfterItCrashed()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-power-cut");
        using var install = await ScratchDirectory.CreateAsync("finder-power-cut-install");

        var created = DateTimeOffset.FromFileTime(ProcessLiveness.CreationTimeOfThisProcess() - 1);
        var windowsStartedAt = created.AddTicks(1);
        var clock = new ManualClock();
        var settings = Settings(data.Path, install.Path, TaskName, new FinderSeams(), clock) with { WindowsStartedAt = () => windowsStartedAt };

        using var finder = new BackgroundFinder(settings, NullLogger.Instance);

        await HandWrittenRecord.GoneAsync(settings.RecordPath);
        await OthersLetGoOfTheRecordAsync(settings);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.NotRunning(TaskState.Ready, TaskName, null));
        await Assert.That((await BackgroundRecord.ReadAsync(settings.RecordPath))!.ExitedAt).IsNull().Because("a background that ended with the PC was not found gone at the moment of a look");

        // The control: Windows started before the background did.
        windowsStartedAt = created;

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.Crashed(clock.GetUtcNow(), null, settings.LogAt(default)));
    }

    /// <summary>
    /// A PC that slept, hibernated or was started with Fast Startup gives a wrong moment for the start of Windows, so
    /// the sign-ins decide: a background of this relay's own sign-in crashed, and one of an earlier sign-in ended with it.
    /// </summary>
    /// <remarks>
    /// The start of Windows is put on the side that would give the other answer each time. A relay or a record without a
    /// sign-in, as in a service's session or from an older BrowserAI, is judged by the start of Windows alone.
    /// </remarks>
    [Test]
    public async Task TheSignInTellsACrashFromABackgroundThatEndedWithWindows()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-sign-in");
        using var install = await ScratchDirectory.CreateAsync("finder-sign-in-install");

        const long SignedInAt = 134_000_000_000_000_000;

        var created = DateTimeOffset.FromFileTime(ProcessLiveness.CreationTimeOfThisProcess() - 1);
        var before = created.AddTicks(-1);
        var after = created.AddTicks(1);
        var clock = new ManualClock();
        var crashed = new BackgroundAbsence.Crashed(clock.GetUtcNow(), null, Settings(data.Path, install.Path, TaskName, new FinderSeams(), clock).LogAt(default));
        var endedWithWindows = new BackgroundAbsence.NotRunning(TaskState.Ready, TaskName, null);

        (string Case, long? Record, long? Relay, DateTimeOffset WindowsStartedAt, BackgroundAbsence Answer)[] cases =
        [
            ("the PC slept, and by a clock that leaves that out Windows started after the background", SignedInAt, SignedInAt, after, crashed),
            ("Fast Startup went on with the old kernel, so by the clock Windows started before the background", SignedInAt, SignedInAt + 1, before, endedWithWindows),
            ("Windows restarted", SignedInAt, SignedInAt + 1, after, endedWithWindows),
            ("an older BrowserAI wrote no sign-in, and Windows has not started since", null, SignedInAt, before, crashed),
            ("an older BrowserAI wrote no sign-in, and Windows has started since", null, SignedInAt, after, endedWithWindows),
            ("this relay has no sign-in of its own", SignedInAt, null, before, crashed),
        ];

        foreach (var (which, record, relay, windowsStartedAt, answer) in cases)
        {
            var settings = Settings(data.Path, install.Path, TaskName, new FinderSeams(), clock) with
            {
                SignedInAt = () => relay,
                WindowsStartedAt = () => windowsStartedAt,
            };

            using var finder = new BackgroundFinder(settings, NullLogger.Instance);

            await HandWrittenRecord.GoneAsync(settings.RecordPath, signedInAt: record);
            await OthersLetGoOfTheRecordAsync(settings);

            await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(answer).Because(which);
        }
    }

    /// <summary>
    /// The person is sent to the log of the moment the crash happened, and a relay that has run for days is asked
    /// about it long after.
    /// </summary>
    [Test]
    public async Task ACrashNamesTheLogOfTheMomentItHappened()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-log-of-the-crash");
        using var install = await ScratchDirectory.CreateAsync("finder-log-of-the-crash-install");

        var clock = new ManualClock();
        var crashedAt = clock.GetUtcNow();
        var settings = Settings(data.Path, install.Path, TaskName, new FinderSeams(), clock) with { LogAt = static moment => "the log of " + RelayWire.Instant(moment) };

        using var finder = new BackgroundFinder(settings, NullLogger.Instance);

        await HandWrittenRecord.GoneAsync(settings.RecordPath, exitCode: 1, exitedAt: crashedAt);
        await OthersLetGoOfTheRecordAsync(settings);
        clock.Advance(TimeSpan.FromDays(2));

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null))
            .IsEqualTo(new BackgroundAbsence.Crashed(crashedAt, 1, "the log of " + RelayWire.Instant(crashedAt)));
    }

    /// <summary>
    /// The answer names the time, so two clients that were told two times would be told about two crashes. The
    /// first relay that finds the crash writes the time.
    /// </summary>
    [Test]
    public async Task ACrashIsTimedOnceSoEveryRelayNamesTheSameMoment()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-crash-time");
        using var install = await ScratchDirectory.CreateAsync("finder-crash-time-install");

        var firstClock = new ManualClock();
        var secondClock = new ManualClock();

        firstClock.Advance(TimeSpan.FromHours(1));
        secondClock.Advance(TimeSpan.FromHours(2));

        var first = Settings(data.Path, install.Path, TaskName, new FinderSeams(), firstClock);
        var second = first with { Clock = secondClock };

        await HandWrittenRecord.GoneAsync(first.RecordPath);
        await OthersLetGoOfTheRecordAsync(first);

        using var firstRelay = new BackgroundFinder(first, NullLogger.Instance);
        using var secondRelay = new BackgroundFinder(second, NullLogger.Instance);

        var found = firstClock.GetUtcNow();
        var expected = new BackgroundAbsence.Crashed(found, null, first.LogAt(default));

        await Assert.That(await firstRelay.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(expected);
        await Assert.That(await secondRelay.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(expected).Because("the second relay named its own time for the same crash");

        firstClock.Advance(TimeSpan.FromHours(5));

        await Assert.That(await firstRelay.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(expected);

        var record = (await BackgroundRecord.ReadAsync(first.RecordPath))!;

        await Assert.That(record.ExitedAt).IsEqualTo(found);
        await Assert.That(record.ExitCode).IsNull();
        await Assert.That(record.Ended).IsNull();
    }

    /// <summary>
    /// A crash that wrote nothing still leaves its exit code and the time it happened, and only a process that holds
    /// a handle on the background can read them. One that asks days later names that same time and its log. A relay
    /// that was never connected can only say when it found the background gone, and says so until one that was connected
    /// has written the time. The probe stands in for the background, because it has to be a process that ends.
    /// </summary>
    /// <param name="foundFirst">Whether a relay that was never connected finds the background gone before the others look.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TheExitCodeOfTheBackgroundARelayHeldIsWrittenIntoItsRecord(bool foundFirst)
    {
        using var data = await ScratchDirectory.CreateAsync("finder-exit-code");
        using var install = await ScratchDirectory.CreateAsync("finder-exit-code-install");

        const int ExitCode = 77;

        var settings = Settings(data.Path, install.Path, TaskName, new FinderSeams(), new ManualClock()) with { LogAt = static moment => "the log of " + RelayWire.Instant(moment) };
        var later = new ManualClock();
        var ready = Path.Combine(data.Path, "stand-in.ready");

        later.Advance(TimeSpan.FromDays(2));

        using var scope = new JobObjectScope();

        var standIn = await scope.LaunchAsync(
            Path.Combine(AppContext.BaseDirectory, ProbeImage.Name + ".exe"),
            data.Path,
            "background-standin",
            settings.PipeName,
            settings.RecordPath,
            ready,
            ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture));

        await WaitUntilAsync(() => File.Exists(ready) || standIn.HasExited, "the stand-in never took the pipe");
        await Assert.That(standIn.HasExited).IsFalse().Because(await scope.SaidByAsync(standIn.Id));

        using var finder = new BackgroundFinder(settings, NullLogger.Instance);
        using var idle = new BackgroundFinder(settings with { Clock = later }, NullLogger.Instance);
        using var stranger = new BackgroundFinder(settings with { Clock = later }, NullLogger.Instance);
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        await using (var pipe = await finder.TryConnectAsync(hang.Token))
        await using (var other = await idle.TryConnectAsync(hang.Token))
        {
            await Assert.That(pipe).IsNotNull();
            await Assert.That(other).IsNotNull();
        }

        // Opened while it runs, because only an open handle still tells the time of its end afterwards.
        using var watched = Process.GetProcessById(standIn.Id);
        _ = watched.SafeHandle;

        // It goes with the code it was given, and nothing marked its record: a crash.
        await standIn.StandardInput.DisposeAsync();

        await WaitUntilAsync(() => standIn.HasExited, "the stand-in did not end when its input closed");
        await OthersLetGoOfTheRecordAsync(settings);

        var endedAt = new DateTimeOffset(watched.ExitTime);
        var crash = new BackgroundAbsence.Crashed(endedAt, ExitCode, "the log of " + RelayWire.Instant(endedAt));

        if (foundFirst)
        {
            var found = later.GetUtcNow();

            await Assert.That(await stranger.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.Crashed(found, null, "the log of " + RelayWire.Instant(found)));
        }

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: standIn.Id)).IsEqualTo(crash);
        await Assert.That(await idle.ExplainAsync(lastBackgroundPid: standIn.Id)).IsEqualTo(crash);
        await Assert.That(await stranger.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(crash);

        var record = (await BackgroundRecord.ReadAsync(settings.RecordPath))!;

        await Assert.That(record.ProcessId).IsEqualTo(standIn.Id);
        await Assert.That(record.ExitCode).IsEqualTo(ExitCode);
        await Assert.That(record.ExitedAt).IsEqualTo(endedAt);
        await Assert.That(record.Ended).IsNull();
    }

    /// <summary>
    /// A refused root is a setting to change, so it is named at once, before the task is read. An end this build
    /// does not know is no crash: written by another version it is an update or a downgrade, written by this one
    /// it is a bug.
    /// </summary>
    [Test]
    public async Task ARefusedRootIsNamedAsTheRefusalAndALaterBuildsEndIsNoCrash()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-refused");
        using var install = await ScratchDirectory.CreateAsync("finder-refused-install");

        var seams = new FinderSeams();
        var settings = Settings(data.Path, install.Path, TaskName, seams, new ManualClock());
        var refusal = new BrowserAI.Hosting.RootRefusal(
            BrowserAI.Hosting.JudgedRoot.Data,
            @"D:\Shared\BrowserAI",
            "it is outside this user's profile, so it is not per-user storage",
            @"give BrowserAI a data root under 'C:\Users\someone'.");

        using var finder = new BackgroundFinder(settings, NullLogger.Instance);

        // Written by this process, which is alive: a refusal all the same, never a start.
        _ = await BackgroundRecord.RefusedAsync(settings.RecordPath, BackgroundServerRig.Build, "image", refusal, HandWrittenRecord.StartedAt);
        await OthersLetGoOfTheRecordAsync(settings);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.RootRefused(refusal, settings.LogAt(default)));

        // Gone, and nothing about it is a crash.
        await HandWrittenRecord.WriteAsync(settings.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess() - 1, ended: nameof(BackgroundEnd.Refused));
        await OthersLetGoOfTheRecordAsync(settings);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.RootRefused(null, settings.LogAt(default)));
        await Assert.That(seams.TasksRead).IsEmpty().Because("a refusal is answered from the record alone");

        // An end another version wrote.
        await HandWrittenRecord.WriteAsync(settings.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess() - 1, ended: "SomethingALaterBuildWrites", build: "9.9.10-a-later-build");
        await OthersLetGoOfTheRecordAsync(settings);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(
            new BackgroundAbsence.UnreadableEnd("9.9.10-a-later-build", ThisBuild: false, HandWrittenRecord.StartedAt.AddHours(1), settings.LogAt(default)));
        await Assert.That((await BackgroundRecord.ReadAsync(settings.RecordPath))!.ExitedAt).IsNull().Because("an end was timed as a crash");

        // The same end, written by this same version.
        await HandWrittenRecord.WriteAsync(settings.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess() - 1, ended: "SomethingALaterBuildWrites");
        await OthersLetGoOfTheRecordAsync(settings);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(
            new BackgroundAbsence.UnreadableEnd(BackgroundServerRig.Build, ThisBuild: true, HandWrittenRecord.StartedAt.AddHours(1), settings.LogAt(default)));
        await Assert.That(seams.TasksRead).IsEmpty().Because("an end the record names is answered from the record alone");
    }

    [Test]
    [Arguments(ScheduledTaskState.Ready, TaskState.Ready)]
    [Arguments(ScheduledTaskState.Disabled, TaskState.Disabled)]
    [Arguments(ScheduledTaskState.Missing, TaskState.Missing)]
    [Arguments(ScheduledTaskState.Unknown, TaskState.Unknown)]
    [Arguments(ScheduledTaskState.NotOurs, TaskState.NotOurs)]
    public async Task TheTaskIsReadWithoutChangingItAndEachOfItsStatesIsNamed(ScheduledTaskState read, TaskState named)
    {
        using var data = await ScratchDirectory.CreateAsync("finder-task");
        using var install = await ScratchDirectory.CreateAsync("finder-task-install");

        var detail = read is ScheduledTaskState.Unknown ? "The task scheduler could not read 'it': 0x80070005, Access is denied." : null;
        var seams = new FinderSeams { Task = new ScheduledTaskReading(read, detail) };

        using var finder = new BackgroundFinder(Settings(data.Path, install.Path, TaskName, seams, new ManualClock()), NullLogger.Instance);

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.NotRunning(named, TaskName, detail));
        await Assert.That(string.Join(" | ", seams.TasksRead)).IsEqualTo(TaskName);
    }

    /// <summary>
    /// Nothing ever starts a background for a build that is not installed, and it has no updater and no task of
    /// its own. A crash recorded for it is still named first.
    /// </summary>
    [Test]
    public async Task ABuildThatIsNotInstalledIsNamedAndNothingElseIsAsked()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-not-installed");
        using var install = await ScratchDirectory.CreateAsync("finder-not-installed-install");

        var seams = new FinderSeams();
        var settings = Settings(data.Path, installRoot: null, TaskName, seams, new ManualClock());

        using (var finder = new BackgroundFinder(settings, NullLogger.Instance))
        {
            await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.NotInstalled(Executable, data.Path));

            // A crash recorded for it is named first.
            await HandWrittenRecord.GoneAsync(settings.RecordPath);
            await OthersLetGoOfTheRecordAsync(settings);

            await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsTypeOf<BackgroundAbsence.Crashed>();
        }

        await Assert.That(seams.TasksRead).IsEmpty();
        await Assert.That(seams.UpdatersLookedFor).IsEmpty();

        // Installed, with no task name to read. It is not named as unknown, because that answer asks for a start
        // from the Start Menu, which runs nothing here.
        var unnamed = Settings(data.Path, install.Path, taskName: null, seams, new ManualClock());

        using (var finder = new BackgroundFinder(unnamed, NullLogger.Instance))
        {
            await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.NotRunning(TaskState.Unnamed, string.Empty, null));
        }

        await Assert.That(seams.TasksRead).IsEmpty();
    }

    /// <summary>
    /// No background is an ordinary state: the look throws nothing and logs nothing. The control is a pipe that
    /// this test serves.
    /// </summary>
    [Test]
    public async Task ALookForAPipeNobodyServesAnswersNothing()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-connect");

        using var logs = new CapturingLoggerProvider();
        var settings = Settings(data.Path, installRoot: null, TaskName, new FinderSeams(), new ManualClock());

        using var finder = new BackgroundFinder(settings, logs.CreateLogger("BrowserAI.Relay"));
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        await Assert.That(await finder.TryConnectAsync(hang.Token)).IsNull();
        await Assert.That(logs.Records).IsEmpty();

        // The control.
        using var served = NamedPipes.CreateStreamServer(settings.PipeName);

        await using var connected = await finder.TryConnectAsync(hang.Token);

        await Assert.That(connected).IsNotNull();
        await Assert.That(connected!.CanRead && connected.CanWrite).IsTrue();
    }

    /// <summary>
    /// A pipe that another account serves is no background: nothing is sent to it, and it is the reason, before a
    /// recorded crash and the task, because no background can start while it is there. The log says so once and not
    /// at every look.
    /// </summary>
    [Test]
    [NotInParallel(AnotherAccountsPipe.OneAtATime)]
    public async Task AnotherAccountsPipeIsNoBackgroundAndIsTheReasonThereIsNone()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-not-ours");
        using var install = await ScratchDirectory.CreateAsync("finder-not-ours-install");

        using var logs = new CapturingLoggerProvider();
        var seams = new FinderSeams();
        var settings = Settings(data.Path, install.Path, TaskName, seams, new ManualClock()) with { PipeName = AnotherAccountsPipe.Name };

        await HandWrittenRecord.GoneAsync(settings.RecordPath);
        await OthersLetGoOfTheRecordAsync(settings);

        using var finder = new BackgroundFinder(settings, logs.CreateLogger("BrowserAI.Relay"));
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        // Until the first look nothing is known about the pipe.
        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsTypeOf<BackgroundAbsence.Crashed>();

        await Assert.That(await finder.TryConnectAsync(hang.Token)).IsNull();
        await Assert.That(await finder.TryConnectAsync(hang.Token)).IsNull();

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(new BackgroundAbsence.PipeNotOurs(await AnotherAccountsPipe.OwnerAsync()));
        await Assert.That(seams.TasksRead).IsEmpty();

        await Assert.That(string.Join(" | ", logs.Records.Where(record => record.EventId.Id is 37).Select(record => record.Message)))
            .IsEqualTo($"The relay sent nothing to {AnotherAccountsPipe.Name}. {BackgroundPipe.TakenBy(await AnotherAccountsPipe.OwnerAsync())}");

        // An update that is installing is still said first: it ends by itself.
        seams.UpdaterRuns = true;

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsTypeOf<BackgroundAbsence.UpdateInstalling>();
    }

    /// <summary>
    /// A pipe that is there with every place on it taken is a slow background's, however long its process has run, and not
    /// one that never opened its pipe. Once the pipe has gone the record decides again, also when no look came between.
    /// </summary>
    [Test]
    public async Task APipeWithEveryPlaceTakenIsASlowBackgroundsAndNotOneThatNeverOpened()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-busy");
        using var install = await ScratchDirectory.CreateAsync("finder-busy-install");
        using var logs = new CapturingLoggerProvider();

        var settings = Settings(data.Path, install.Path, TaskName, new FinderSeams(), new ManualClock());
        var created = ProcessLiveness.CreationTimeOfThisProcess();

        await HandWrittenRecord.WriteAsync(settings.RecordPath, Environment.ProcessId, created);
        await OthersLetGoOfTheRecordAsync(settings);

        using var finder = new BackgroundFinder(settings, logs.CreateLogger("BrowserAI.Relay"));
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        var withoutAPipe = new BackgroundAbsence.Starting(Environment.ProcessId, DateTimeOffset.FromFileTime(created));

        await Assert.That(await finder.TryConnectAsync(hang.Token)).IsNull();
        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(withoutAPipe);

        // One place, and somebody has it.
        using (NamedPipes.CreateStreamServer(settings.PipeName))
        using (var first = NamedPipes.OpenClient(settings.PipeName, out var error, out _))
        {
            await Assert.That(first.IsInvalid).IsFalse().Because($"the one place on the pipe was not taken: error {error}");
            await Assert.That(await finder.TryConnectAsync(hang.Token)).IsNull();
            await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsTypeOf<BackgroundAbsence.PipeIsOpen>();
        }

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsEqualTo(withoutAPipe);
        await Assert.That(logs.Records).IsEmpty();
    }

    /// <summary>
    /// The person is asked to end a background only for its age and a pipe that is not there, so the finder looks for the
    /// pipe itself before it says the age. The relay's own look can come late on a busy PC, or have the connection already.
    /// </summary>
    /// <param name="connected">Whether the relay's own look has the connection, and not that it was never made.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ABackgroundWhosePipeIsThereIsNeverSaidToHaveNone(bool connected)
    {
        using var data = await ScratchDirectory.CreateAsync("finder-pipe-is-there");
        using var install = await ScratchDirectory.CreateAsync("finder-pipe-is-there-install");

        var settings = Settings(data.Path, install.Path, TaskName, new FinderSeams(), new ManualClock());
        var created = ProcessLiveness.CreationTimeOfThisProcess();

        await HandWrittenRecord.WriteAsync(settings.RecordPath, Environment.ProcessId, created);
        await OthersLetGoOfTheRecordAsync(settings);

        using var finder = new BackgroundFinder(settings, NullLogger.Instance);
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        using (NamedPipes.CreateStreamServer(settings.PipeName))
        {
            await using var connection = connected ? await finder.TryConnectAsync(hang.Token) : null;

            await Assert.That(connection is not null).IsEqualTo(connected);
            await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null)).IsTypeOf<BackgroundAbsence.PipeIsOpen>();
        }

        await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null))
            .IsEqualTo(new BackgroundAbsence.Starting(Environment.ProcessId, DateTimeOffset.FromFileTime(created)));
    }

    /// <summary>
    /// After an update BrowserAI goes on asking the Task Scheduler for the next background for some minutes, which begin once
    /// the update is installed. The finder says for that long and as long again that the last one ended for an update. A PC
    /// whose clock was set back meanwhile changes nothing.
    /// </summary>
    [Test]
    public async Task ABackgroundThatEndedForAnUpdateIsSaidToHaveForAsLongAsTheNextIsAskedFor()
    {
        using var data = await ScratchDirectory.CreateAsync("finder-after-update");
        using var install = await ScratchDirectory.CreateAsync("finder-after-update-install");

        var clock = new ManualClock();
        var settings = Settings(data.Path, install.Path, TaskName, new FinderSeams(), clock);
        var endedAt = HandWrittenRecord.StartedAt.AddHours(1);

        using var finder = new BackgroundFinder(settings, NullLogger.Instance);

        await endedAsync(BackgroundEnd.Update);
        await saysAsync(TimeSpan.Zero, afterAnUpdate: true);
        await saysAsync(ProcessBounds.AfterUpdateAskBound + TimeSpan.FromMinutes(1), afterAnUpdate: true);
        await saysAsync((2 * ProcessBounds.AfterUpdateAskBound) - TimeSpan.FromSeconds(1), afterAnUpdate: true);
        await saysAsync(2 * ProcessBounds.AfterUpdateAskBound, afterAnUpdate: false);
        await saysAsync(TimeSpan.FromMinutes(-1), afterAnUpdate: true);
        await saysAsync(TimeSpan.FromDays(-1), afterAnUpdate: false);

        await endedAsync(BackgroundEnd.EndCommand);
        await saysAsync(TimeSpan.Zero, afterAnUpdate: false);

        async Task endedAsync(BackgroundEnd how)
        {
            await HandWrittenRecord.WriteAsync(settings.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess() - 1, ended: how.ToString());
            await OthersLetGoOfTheRecordAsync(settings);
        }

        async Task saysAsync(TimeSpan since, bool afterAnUpdate)
        {
            clock.SetTheWallClock(endedAt + since - clock.GetUtcNow());

            await Assert.That(await finder.ExplainAsync(lastBackgroundPid: null))
                .IsEqualTo(new BackgroundAbsence.NotRunning(TaskState.Ready, TaskName, null) { AfterAnUpdate = afterAnUpdate })
                .Because($"{since} after the end");
        }
    }

    /// <summary>The settings of a finder whose every look goes through the seams, on a pipe of its own.</summary>
    /// <summary>
    /// Waits until no other program has the record open. A virus scanner can open a file that was just written, and what
    /// changes the record next waits two seconds for it and no longer.
    /// </summary>
    private static Task OthersLetGoOfTheRecordAsync(BackgroundFinderSettings settings) =>
        KeptOnRed.WaitUntilOthersLetGoAsync(Path.GetDirectoryName(settings.RecordPath)!);

    private static BackgroundFinderSettings Settings(string dataRoot, string? installRoot, string? taskName, FinderSeams seams, TimeProvider clock)
    {
        var pipe = PublishedBackground.NewPipeName();

        return new BackgroundFinderSettings
        {
            PipeName = pipe,
            RecordPath = BackgroundRecord.PathFor(dataRoot, pipe),
            InstallRoot = installRoot,
            DataRoot = dataRoot,
            TaskName = taskName,
            Executable = Executable,
            Build = BackgroundServerRig.Build,
            LogAt = _ => Path.Combine(dataRoot, "logs", "browserai.log"),
            Clock = clock,
            ReadTask = seams.ReadTask,
            FindUpdater = seams.FindUpdater,
        };
    }

    /// <summary>The updater and the task a finder looks at, as a test sets them, with a record of every look.</summary>
    private sealed class FinderSeams
    {
        private int _letGo;

        public ScheduledTaskReading Task { get; set; } = new(ScheduledTaskState.Ready, null);

        public bool UpdaterRuns { get; set; }

        public bool UpdaterUnreadable { get; set; }

        public List<string> TasksRead { get; } = [];

        public List<string> UpdatersLookedFor { get; } = [];

        public int UpdatersLetGo => Volatile.Read(ref _letGo);

        public System.Threading.Tasks.Task<ScheduledTaskReading> ReadTask(string name)
        {
            TasksRead.Add(name);
            return System.Threading.Tasks.Task.FromResult(Task);
        }

        public IDisposable? FindUpdater(string installRoot)
        {
            UpdatersLookedFor.Add(installRoot);

            if (UpdaterUnreadable)
            {
                throw new Win32Exception(5, "The suite's process list could not be read.");
            }

            return UpdaterRuns ? new HeldUpdater(this) : null;
        }

        private void LetGo() => _ = Interlocked.Increment(ref _letGo);

        private sealed class HeldUpdater(FinderSeams seams) : IDisposable
        {
            public void Dispose() => seams.LetGo();
        }
    }
}
