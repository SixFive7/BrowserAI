// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.IO.Pipes;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Page;
using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A person's start: it asks the background for a tab and opens it, starts a background through the
/// task where none runs, and is the only thing that clears a recorded crash or ends a hung
/// background.
/// </summary>
/// <remarks>
/// The background is the product's own server in this process, <see cref="BackgroundServerRig"/>, and
/// the Task Scheduler is <see cref="ScriptedLogonTasks"/>, whose task starts that server. No task is
/// registered or run on this PC, and no browser opens.
/// </remarks>
internal sealed class PersonStartTests
{
    private const string TaskName = "BrowserAI.app.scratch sign-in person-start-tests";

    /// <summary>The log every start here names in its last box.</summary>
    private const string LogPath = @"X:\logs\browserai.log";

    /// <summary>The path every start here gives as its own, with a space in it so that the quoting shows.</summary>
    private const string Executable = @"C:\Users\someone\source\Browser AI\src\BrowserAI\bin\Debug\BrowserAI.exe";

    /// <summary>A running background hands over the address of the page asked for, or of the status page, and no task is touched.</summary>
    [Test]
    public async Task ARunningBackgroundHandsOverTheAddressOfThePageAskedForAndNoTaskIsTouched()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-shown");
        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName);

        var tasks = new ScriptedLogonTasks();
        using var logs = new CapturingLoggerProvider();

        var sessions = await OpenAsync(scratch.Settings(tasks), "sessions", logs);
        var status = await OpenAsync(scratch.Settings(tasks), page: null, logs);

        await Assert.That(sessions).IsEqualTo(FakeBackgroundVerbs.DefaultAddress);
        await Assert.That(status).IsEqualTo(FakeBackgroundVerbs.DefaultAddress);
        await Assert.That(string.Join(" | ", background.Verbs.Pages.Select(page => page ?? "(status)"))).IsEqualTo("sessions | (status)");
        await Assert.That(tasks.Events).IsEmpty();
    }

    /// <summary>
    /// A background that refuses to hand out a tab is not replaced. The person reads its words in a box, the
    /// only one there is, and the log has them too. So it is for one that runs and for one that the task started.
    /// </summary>
    /// <param name="runs">Whether the background runs before the start.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARefusalIsToldToThePersonAndStartsNothingMore(bool runs)
    {
        using var scratch = await StartScratch.CreateAsync("person-start-refused");

        var verbs = new FakeBackgroundVerbs { Address = null };
        await using var running = runs ? await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: verbs) : null;
        BackgroundServerRig? started = null;

        try
        {
            var told = new ConcurrentQueue<string>();
            var tasks = new ScriptedLogonTasks { Started = async (_, _) => started = await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: verbs) };

            tasks.Registered[TaskName] = "the suite's task";

            using var logs = new CapturingLoggerProvider();

            var settings = scratch.Settings(tasks) with
            {
                TellThePerson = (title, message) =>
                {
                    told.Enqueue($"{title}: {message}");
                    return Task.CompletedTask;
                },
            };

            var refused = await OpenAsync(settings, page: null, logs);

            await Assert.That(refused).IsNull();
            await Assert.That(string.Join(" | ", told)).IsEqualTo($"BrowserAI could not open its page: {verbs.Refusal}\n\nBrowserAI's log:\n\n{LogPath}");
            await Assert.That(logs.Records.Count(record => record.EventId.Id is 6101 && record.Message.Contains(verbs.Refusal, StringComparison.Ordinal))).IsEqualTo(1);
            await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo(runs ? string.Empty : $"run {TaskName} {PersonStart.StartedByPerson}");
        }
        finally
        {
            if (started is not null)
            {
                await started.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// With no background, a build that is not installed or whose pack id is unknown is not shown and
    /// touches no task. The first is told the command that starts its own background, and the second
    /// that a reinstall registers the task.
    /// </summary>
    /// <remarks>
    /// The command carries the full path: a terminal finds a bare <c>BrowserAI.exe</c> on the PATH,
    /// where it is the installed build.
    /// </remarks>
    [Test]
    public async Task WithNoBackgroundABuildThatIsNotInstalledIsNotShownAndNoTaskIsTouched()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-not-installed");

        var tasks = new ScriptedLogonTasks();
        using var notInstalled = new CapturingLoggerProvider();
        using var unnamed = new CapturingLoggerProvider();

        var noRoot = await OpenAsync(scratch.Settings(tasks) with { InstallRoot = null }, page: null, notInstalled);
        var noTask = await OpenAsync(scratch.Settings(tasks) with { TaskName = null }, page: null, unnamed);

        await Assert.That(noRoot).IsNull();
        await Assert.That(noTask).IsNull();
        await Assert.That(tasks.Events).IsEmpty();

        await Assert.That(Lines(notInstalled, 6102)).IsEqualTo(
            "No background runs for this build, and a build that is not installed has nothing that starts one. "
            + $"Start one with: \"{Executable}\" --background --data-root \"{scratch.DataRoot}\"");
        await Assert.That(Lines(notInstalled, 6112)).IsEmpty();

        await Assert.That(Lines(unnamed, 6112)).IsEqualTo(
            $"No background runs for this build, which is installed in '{scratch.InstallRoot}'. "
            + "The pack id is unknown, so the task that starts BrowserAI has no name and was not run. Reinstalling BrowserAI registers the task.");
        await Assert.That(Lines(unnamed, 6102)).IsEmpty().Because("an installed build was told it is not installed");
    }

    /// <summary>
    /// With no background and the task missing, the start registers it again from the definition the
    /// install saved, runs it, waits for the pipe, and hands over the page.
    /// </summary>
    /// <remarks>
    /// The saved definition is the only place that keeps the settings the installer was given. The
    /// background here comes up on another thread, so the start can meet its pipe at any look.
    /// </remarks>
    [Test]
    public async Task AMissingTaskIsRegisteredAgainFromTheSavedDefinitionRunAndThePipeWaitedFor()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-missing");

        var saved = await SaveTheInstallsDefinitionAsync(scratch);
        var tasks = new ScriptedLogonTasks();
        var started = new ConcurrentQueue<Task<BackgroundServerRig>>();

        tasks.Started = (_, _) =>
        {
            started.Enqueue(Task.Run(() => BackgroundServerRig.StartAsync(scratch.PipeName)));
            return Task.CompletedTask;
        };

        try
        {
            using var logs = new CapturingLoggerProvider();
            var shown = await OpenAsync(scratch.Settings(tasks) with { Definition = () => SignInTask.SavedDefinitionAsync(scratch.InstallRoot) }, "update", logs);

            await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress);
            await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson} | register {TaskName} | run {TaskName} {PersonStart.StartedByPerson}");
            await Assert.That(tasks.Registered[TaskName]).IsEqualTo(saved).Because("the task was registered from something other than the definition the install saved");
            await Assert.That(started.Count).IsEqualTo(1);

            var background = await started.Single();

            await Assert.That(string.Join(" | ", background.Verbs.Pages)).IsEqualTo("update");
            await Assert.That(Lines(logs, 6104))
                .IsEqualTo($"The task '{TaskName}' was missing when it was to be started. The task '{TaskName}' is registered.")
                .Because("the start did not say it registered the task again, in these words");
        }
        finally
        {
            foreach (var starting in started)
            {
                await (await starting).DisposeAsync();
            }
        }
    }

    /// <summary>
    /// A saved copy that a program has open is there, and is not one that is missing: it is read again at the next look, and
    /// nobody is told to install BrowserAI again. A task that has come by then, from a call that an earlier start gave up on,
    /// stays as the person left it.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASavedCopyThatCannotBeReadAtFirstIsReadAgain(bool theTaskCameMeanwhile)
    {
        using var scratch = await StartScratch.CreateAsync("person-start-held-copy");
        using var logs = new CapturingLoggerProvider();

        var clock = new ManualClock();
        var tasks = new ScriptedLogonTasks();
        var reads = 0;

        // Nothing serves the pipe here, so the start ends at its bound, which is a few looks.
        var settings = scratch.Settings(tasks) with { Clock = clock, StartBound = PersonStart.LookInterval * 5, Definition = definitionAsync };

        _ = await OpenAsync(settings, page: null, logs, opening => UntilAsync(clock, () => opening.IsCompleted, "the start never ended", PersonStart.LookInterval));

        await Assert.That(reads).IsEqualTo(2);
        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson} | run {TaskName} {PersonStart.StartedByPerson} | register {TaskName} | run {TaskName} {PersonStart.StartedByPerson}");
        await Assert.That(tasks.Registered[TaskName]).IsEqualTo(theTaskCameMeanwhile ? "what the person left" : "what the install saved");
        await Assert.That(Lines(logs, 6130)).IsEqualTo($"The task '{TaskName}' is missing. A program has it open. It is tried again for as long as this start waits.");
        await Assert.That(Lines(logs, 6103)).IsEmpty();

        Task<string?> definitionAsync()
        {
            if (++reads is 1)
            {
                return Task.FromException<string?>(new IOException("A program has it open."));
            }

            if (theTaskCameMeanwhile)
            {
                tasks.Registered[TaskName] = "what the person left";
            }

            return Task.FromResult<string?>("what the install saved");
        }
    }

    /// <summary>
    /// A hook that was ended before its first step for Windows leaves neither the task nor its copy. A person's start of the
    /// shipping install makes both, and starts the task.
    /// </summary>
    [Test]
    public async Task AStandardInstallWithoutATaskAndWithoutItsCopyIsStartedAllTheSame()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-no-copy");
        using var logs = new CapturingLoggerProvider();

        var clock = new ManualClock();
        var tasks = new ScriptedLogonTasks();

        // Nothing serves the pipe here, so the start ends at its bound, which is a few looks.
        var settings = scratch.Settings(tasks) with
        {
            Clock = clock,
            StartBound = PersonStart.LookInterval * 5,
            Definition = () => SignInTask.DefinitionToRegisterAsync(scratch.InstallRoot, StandardLocation.ShippingPackId, scratch.InstallRoot),
        };

        _ = Directory.CreateDirectory(scratch.InstallRoot);
        _ = await OpenAsync(settings, page: null, logs, opening => UntilAsync(clock, () => opening.IsCompleted, "the start never ended", PersonStart.LookInterval));

        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson} | register {TaskName} | run {TaskName} {PersonStart.StartedByPerson}");
        await Assert.That(await SignInTask.SavedDefinitionAsync(scratch.InstallRoot)).IsEqualTo(tasks.Registered[TaskName]);

        // Read from the source, because that start asks the Task Scheduler of the person who runs the tests.
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI.Page", "Start", "Program.cs")))
            .Contains("SignInTask.DefinitionToRegisterAsync(installRoot, InstallLocation.AppId),");
    }

    /// <summary>A saved copy without text, as an interrupted write leaves it, is the same as none: the start says so and registers nothing.</summary>
    [Test]
    [Arguments("")]
    [Arguments(" \r\n")]
    public async Task AMissingTaskWithAnEmptySavedCopyIsSaidAndNothingIsRegistered(string text)
    {
        using var scratch = await StartScratch.CreateAsync("person-start-empty-copy");

        _ = Directory.CreateDirectory(scratch.InstallRoot);
        await File.WriteAllTextAsync(Path.Combine(scratch.InstallRoot, SignInTask.SavedDefinitionFileName), text);

        var tasks = new ScriptedLogonTasks();
        using var logs = new CapturingLoggerProvider();

        var refused = await OpenAsync(scratch.Settings(tasks) with { Definition = () => SignInTask.SavedDefinitionAsync(scratch.InstallRoot) }, page: null, logs);

        await Assert.That(refused).IsNull();
        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson}");
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 6103)).IsEqualTo(1);
    }

    /// <summary>
    /// A disabled task stays disabled: the start is not shown, registers nothing, because registering
    /// enables it again, and logs the Task Scheduler's own sentence.
    /// </summary>
    [Test]
    public async Task ADisabledTaskIsNotShownAndNothingIsRegistered()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-disabled");

        const string Disabled = "The Task Scheduler could not start the task: 0x80041326, The task is disabled.";

        var tasks = new ScriptedLogonTasks { RunAnswer = (_, _) => new TaskReport(TaskChange.Failed, Disabled) };
        using var logs = new CapturingLoggerProvider();

        var refused = await OpenAsync(scratch.Settings(tasks), page: null, logs);

        await Assert.That(refused).IsNull();
        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson}");
        await Assert.That(tasks.Registered).IsEmpty();
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 6105 && record.Message.Contains(Disabled, StringComparison.Ordinal))).IsEqualTo(1);
    }

    /// <summary>
    /// A missing task the Task Scheduler will not register again is never said to be registered again:
    /// its own line carries the scheduler's sentence.
    /// </summary>
    [Test]
    public async Task AMissingTaskTheSchedulerWillNotRegisterAgainIsNeverSaidToBeRegisteredAgain()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-not-registered-again");

        const string Refused = "The Task Scheduler could not register 'BrowserAI.app.scratch sign-in person-start-tests': 0x80070005, Access is denied.";

        var tasks = new RefusingScheduler(Refused);
        using var logs = new CapturingLoggerProvider();

        var refused = await OpenAsync(scratch.Settings(tasks) with { Definition = static () => Task.FromResult<string?>("the definition the install saved") }, page: null, logs);

        await Assert.That(refused).IsNull();
        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson} | register {TaskName}");
        await Assert.That(Lines(logs, 6104)).IsEmpty().Because("a task the scheduler refused was said to be registered again");
        await Assert.That(Lines(logs, 6113)).IsEqualTo($"The task '{TaskName}' was missing and was not registered again, so no background was started. {Refused}");
    }

    /// <summary>A task that starts and no background that opens its pipe is said with its bound in seconds.</summary>
    /// <remarks>The bound is one look of the start's, so that the test does not wait as long as a person does.</remarks>
    [Test]
    public async Task ATaskThatStartsNoBackgroundIsSaidWithItsBoundInSeconds()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-no-pipe");

        // Registered, so the run "starts" the task, and nothing ever serves the pipe.
        var tasks = new ScriptedLogonTasks();
        tasks.Registered[TaskName] = "the suite's task";

        using var logs = new CapturingLoggerProvider();

        var shown = await OpenAsync(scratch.Settings(tasks) with { StartBound = PersonStart.LookInterval }, page: null, logs);

        await Assert.That(shown).IsNull();
        await Assert.That(Lines(logs, 6106)).IsEqualTo(
            $"The task '{TaskName}' was asked for, and no background opened its pipe within {PersonStart.LookInterval.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds. "
            + "The background's own lines in this log, and the task's last run result in Task Scheduler, say why.");
    }

    /// <summary>A recorded crash is cleared with its exit code, or with its code said to be unknown.</summary>
    [Test]
    public async Task ARecordedCrashWithNoExitCodeIsClearedWithItsCodeSaidToBeUnknown()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-crash-code");

        var tasks = new ScriptedLogonTasks { RunAnswer = (_, _) => new TaskReport(TaskChange.Failed, "The suite's task does not start anything.") };
        using var logs = new CapturingLoggerProvider();

        await HandWrittenRecord.GoneAsync(scratch.RecordPath);
        await scratch.OthersLetGoOfTheRecordAsync();
        _ = await OpenAsync(scratch.Settings(tasks), page: null, logs);

        await HandWrittenRecord.GoneAsync(scratch.RecordPath, exitCode: -1073741819);
        await scratch.OthersLetGoOfTheRecordAsync();
        _ = await OpenAsync(scratch.Settings(tasks), page: null, logs);

        await Assert.That(Lines(logs, 6107)).IsEqualTo(
            $"The background's record says pid {Environment.ProcessId} crashed (exit code unknown); this start clears the record and starts a new background."
            + $" | The background's record says pid {Environment.ProcessId} crashed (exit code -1073741819); this start clears the record and starts a new background.");
    }

    /// <summary>The lines about a hung background end in one full stop, whatever the reasons they carry end in.</summary>
    /// <remarks>
    /// The record names this test host, and <see cref="PersonStartSettings.EndProcess"/> answers for
    /// Windows: this process's own pid always opens, and nothing may end it.
    /// </remarks>
    [Test]
    public async Task TheLinesAboutAHungBackgroundEndInOneFullStopWhateverTheirReasonsEndIn()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-hung-full-stops");
        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: new FakeBackgroundVerbs { HoldsShow = true });

        var pid = Environment.ProcessId;
        var created = ProcessLiveness.CreationTimeOfThisProcess();

        await HandWrittenRecord.WriteAsync(scratch.RecordPath, pid, created);
        await scratch.OthersLetGoOfTheRecordAsync();

        var asked = new List<string>();
        var tasks = new ScriptedLogonTasks();
        using var logs = new CapturingLoggerProvider();

        var settings = scratch.Settings(tasks) with
        {
            HungBound = PersonStart.LookInterval,
            EndProcess = (processId, createdFileTime, installRoot) =>
            {
                asked.Add(string.Create(CultureInfo.InvariantCulture, $"{processId} {createdFileTime} {installRoot}"));
                return $"pid {processId} could not be opened: Access is denied.";
            },
        };

        var hung = await OpenAsync(settings, page: null, logs);

        await Assert.That(hung).IsNull();
        await Assert.That(Lines(logs, 6108)).IsEqualTo($"The background (pid {pid}) is judged hung: No answer came within 0.1 s.");
        await Assert.That(Lines(logs, 6109)).IsEqualTo($"The hung background (pid {pid}) was not ended: pid {pid} could not be opened: Access is denied.");
        await Assert.That(string.Join(" | ", asked)).IsEqualTo(string.Create(CultureInfo.InvariantCulture, $"{pid} {created} {scratch.InstallRoot}"));
        await Assert.That(tasks.Events).IsEmpty();
    }

    /// <summary>
    /// The sentence about a silence names the whole bound, also when the question itself had only what remained
    /// of it. A start asks again within one bound when a connection closes without an answer.
    /// </summary>
    [Test]
    public async Task ASilenceNamesTheWholeBoundAlsoWhenTheLastQuestionHadOnlyItsRest()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-rest");
        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: new FakeBackgroundVerbs { HoldsShow = true });

        var answer = await BackgroundClient.AskAsync(scratch.PipeName, BackgroundPipe.Show, null, TimeSpan.FromSeconds(45), PersonStart.LookInterval);

        await Assert.That(answer.Outcome).IsEqualTo(BackgroundAnswerOutcome.NoAnswer);
        await Assert.That(answer.Sentence).IsEqualTo("No answer came within 45 s.");
    }

    /// <summary>
    /// A recorded crash is cleared before the task is asked for a new background, so that no relay of
    /// the new one reads the old crash. The record of a background that is alive or ended cleanly
    /// stays.
    /// </summary>
    [Test]
    public async Task ARecordedCrashIsClearedBeforeTheTaskIsAskedAndOnlyACrashIs()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-crash");

        var recordAtTheRun = new List<bool>();
        var tasks = new ScriptedLogonTasks
        {
            // The task is there and the run is refused, so the start ends at the run.
            RunAnswer = (_, _) => new TaskReport(TaskChange.Failed, "The suite's task does not start anything."),
            Asked = (_, _) => recordAtTheRun.Add(File.Exists(scratch.RecordPath)),
        };
        using var logs = new CapturingLoggerProvider();

        await HandWrittenRecord.GoneAsync(scratch.RecordPath, exitCode: 3);
        await scratch.OthersLetGoOfTheRecordAsync();

        _ = await OpenAsync(scratch.Settings(tasks), page: null, logs);

        await Assert.That(string.Join(" | ", recordAtTheRun)).IsEqualTo("False").Because("the task was asked while the crash was still recorded");
        await Assert.That(File.Exists(scratch.RecordPath)).IsFalse();
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 6107)).IsEqualTo(1);

        // A background that is alive and has not opened its pipe is not a crash.
        _ = await BackgroundRecord.StartedAsync(scratch.RecordPath, BackgroundServerRig.Build, "image", HandWrittenRecord.StartedAt);
        await scratch.OthersLetGoOfTheRecordAsync();
        var alive = await File.ReadAllBytesAsync(scratch.RecordPath);

        _ = await OpenAsync(scratch.Settings(tasks), page: null, logs);

        await Assert.That((await File.ReadAllBytesAsync(scratch.RecordPath)).SequenceEqual(alive)).IsTrue();

        await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess() - 1, ended: nameof(BackgroundEnd.Stopped));
        await scratch.OthersLetGoOfTheRecordAsync();
        var clean = await File.ReadAllBytesAsync(scratch.RecordPath);

        _ = await OpenAsync(scratch.Settings(tasks), page: null, logs);

        await Assert.That((await File.ReadAllBytesAsync(scratch.RecordPath)).SequenceEqual(clean)).IsTrue();
        await Assert.That(string.Join(" | ", recordAtTheRun)).IsEqualTo("False | True | True");
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 6107)).IsEqualTo(1);
    }

    /// <summary>
    /// A record that another program has open does not stop a person's start: the task is asked for a new
    /// background all the same.
    /// </summary>
    [Test]
    public async Task ARecordThatIsOpenInAnotherProgramDoesNotStopTheStart()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-record-open");

        var asked = 0;
        var tasks = new ScriptedLogonTasks
        {
            RunAnswer = (_, _) => new TaskReport(TaskChange.Failed, "The suite's task does not start anything."),
            Asked = (_, _) => asked++,
        };
        using var logs = new CapturingLoggerProvider();

        await HandWrittenRecord.GoneAsync(scratch.RecordPath, exitCode: 3);

        // As a relay reads it: others may read it at that moment, and nobody may delete it.
        await using (new FileStream(scratch.RecordPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous))
        {
            _ = await OpenAsync(scratch.Settings(tasks), page: null, logs);
        }

        await Assert.That(asked).IsEqualTo(1);
        await Assert.That(File.Exists(scratch.RecordPath)).IsTrue();
        await Assert.That(Lines(logs, 6119)).IsEqualTo("The record of a background that is gone could not be cleared, so it stays until the next background writes its own.");
    }

    /// <summary>
    /// A background that takes the connection and does not answer is judged hung, and one its record
    /// does not name is not ended and nothing is started in its place.
    /// </summary>
    /// <remarks>
    /// A pid the record does not name is not known to be BrowserAI's. The pid here is this test host's
    /// own, so no record is written: with one the start could go on to end the test host.
    /// </remarks>
    [Test]
    public async Task AHungBackgroundTheRecordDoesNotNameIsNotEndedAndNothingIsStarted()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-hung");
        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: new FakeBackgroundVerbs { HoldsShow = true });

        var tasks = new ScriptedLogonTasks();
        using var logs = new CapturingLoggerProvider();

        var hung = await OpenAsync(scratch.Settings(tasks) with { HungBound = PersonStart.LookInterval }, page: null, logs);

        await Assert.That(hung).IsNull();
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 6108)).IsEqualTo(1).Because("the start did not judge the background hung");
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 6109)).IsEqualTo(1).Because("the start did not say why it ended nothing");
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 6110)).IsEqualTo(0);
        await Assert.That(tasks.Events).IsEmpty();
    }

    /// <summary>
    /// A hung background that its record names, with its image under the install root, is ended, its
    /// record cleared, and a new one started through the task, whose page is shown.
    /// </summary>
    /// <remarks>
    /// The hung background is the suite's probe, copied into the scratch install, because it has to be
    /// a process of its own whose image lies there. The question it never answers is short. The new
    /// background shares this process with every other test, so its answer may take as long as it needs.
    /// </remarks>
    [Test]
    public async Task AHungBackgroundTheRecordNamesIsEndedItsRecordClearedAndANewOneStarted()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-hung-ended");
        using var scope = new JobObjectScope();

        var standInImage = await ProbeImage.CopyIntoAsync(Path.Combine(scratch.InstallRoot, "current"));
        var ready = Path.Combine(scratch.DataRoot, "stand-in.ready");

        var standIn = await scope.LaunchAsync(standInImage, scratch.DataRoot, "background-standin", scratch.PipeName, scratch.RecordPath, ready, "0");

        await WaitUntilAsync(() => File.Exists(ready) || standIn.HasExited, "the stand-in never took the pipe");
        await Assert.That(standIn.HasExited).IsFalse().Because(await scope.SaidByAsync(standIn.Id));
        await scratch.OthersLetGoOfTheRecordAsync();

        var recordAtTheRun = new List<bool>();
        var started = new ConcurrentQueue<Task<BackgroundServerRig>>();
        var tasks = new ScriptedLogonTasks
        {
            Asked = (_, _) => recordAtTheRun.Add(File.Exists(scratch.RecordPath)),
            Started = async (_, _) =>
            {
                // The new background takes the pipe once the hung one has let it go.
                await EndedAsync(standIn);
                started.Enqueue(Task.Run(() => BackgroundServerRig.StartAsync(scratch.PipeName)));
            },
        };

        // Registered, so the run starts the background and asks for no definition.
        tasks.Registered[TaskName] = "the suite's task";

        try
        {
            using var logs = new CapturingLoggerProvider();
            var told = new ConcurrentQueue<string>();
            var settings = scratch.Settings(tasks) with
            {
                // The box comes before the start knows anything. After any longer time a busy PC could judge the background hung first.
                HandOutBound = TimeSpan.Zero,
                HungBound = PersonStart.LookInterval,
                NewOneBound = TestDefaults.InProcessHang,
                TellThePerson = (title, message) =>
                {
                    told.Enqueue($"{title}: {message}");
                    return Task.CompletedTask;
                },
            };
            var shown = await OpenAsync(settings, page: null, logs);

            await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress)
                .Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Message)));
            await Assert.That(string.Join(" | ", told)).IsEqualTo($"{PersonStart.SlowTitle}: {PersonStart.NotReadySentence}")
                .Because("the person sees one box while the start waits, and the page after it");
            await Assert.That(logs.Records.Count(record => record.EventId.Id is 6108)).IsEqualTo(1).Because("the start did not judge the background hung");
            await Assert.That(logs.Records.Count(record => record.EventId.Id is 6110)).IsEqualTo(1).Because("the start did not say it ended the hung background");
            await Assert.That(logs.Records.Count(record => record.EventId.Id is 6109)).IsEqualTo(0);
            await Assert.That(standIn.HasExited).IsTrue();
            await Assert.That(string.Join(" | ", recordAtTheRun)).IsEqualTo("False").Because("the task was asked while the stuck background's record was still there");
            await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson}");
            await Assert.That(started.Count).IsEqualTo(1);
        }
        finally
        {
            foreach (var starting in started)
            {
                await (await starting).DisposeAsync();
            }
        }
    }

    /// <summary>
    /// A background that is only slow is waited for: the person is told, the page is the one it hands
    /// out, and nothing of it is ended or started.
    /// </summary>
    /// <remarks>
    /// On a busy PC a background can take the connection and answer late, and ending it closes every
    /// browser of every session. It holds its answer here until the person has been told, and the person
    /// is told only after the background has the question, so no wait is a guess.
    /// </remarks>
    [Test]
    public async Task ABackgroundThatIsOnlySlowIsWaitedForAndKeepsEverythingItHas()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-slow");
        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: new FakeBackgroundVerbs { HoldsShow = true });

        await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess());
        await scratch.OthersLetGoOfTheRecordAsync();

        var record = await File.ReadAllBytesAsync(scratch.RecordPath);
        var told = new ConcurrentQueue<string>();
        var ended = new ConcurrentQueue<int>();
        var tasks = new ScriptedLogonTasks();
        var clock = new ManualClock();
        using var logs = new CapturingLoggerProvider();

        var shown = await OpenAsync(
            scratch.ShippingSettings(tasks) with
            {
                Clock = clock,
                TellThePerson = (_, message) =>
                {
                    told.Enqueue(message);
                    background.Verbs.Release();
                    return Task.CompletedTask;
                },
                EndProcess = (processId, _, _) =>
                {
                    ended.Enqueue(processId);
                    return "the suite ends nothing";
                },
            },
            page: null,
            logs,
            async _ =>
            {
                await UntilAsync(clock, () => background.Verbs.Pages.Count is 1, "the background was never asked for its page");
                clock.Advance(PageStart.HandOutBound);
            });

        await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress)
            .Because(string.Join(Environment.NewLine, logs.Records.Select(line => line.Message)));
        await Assert.That(string.Join(" | ", told)).IsEqualTo(
            "BrowserAI is running and has not answered yet. A busy PC can cause that. Its page opens as soon as it answers."
            + "\n\nIf it gives no sign of life within 150 seconds, it is started anew. That closes every browser it drives, also one that an agent is working in.");
        await Assert.That(Lines(logs, 6114)).IsEqualTo("This start has no page after 10 s. It goes on waiting for the background, and opens the page when that answers.");
        await Assert.That(logs.Records.Count(line => line.EventId.Id is 6108)).IsEqualTo(0);
        await Assert.That(ended).IsEmpty();
        await Assert.That(tasks.Events).IsEmpty();
        await Assert.That(background.Verbs.Stops).IsEqualTo(0);
        await Assert.That(background.Verbs.Pages.Count).IsEqualTo(1).Because("the question stays open, and is not asked again of a background that has it");
        await Assert.That((await File.ReadAllBytesAsync(scratch.RecordPath)).SequenceEqual(record)).IsTrue();
    }

    /// <summary>
    /// A background whose page does not come, and that answers beside it, is never ended: its browsers can be at work. The
    /// person reads that, and what to do. So it is for one that runs, for one that the task started, and for a copy that is
    /// not installed.
    /// </summary>
    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task ABackgroundThatAnswersBesideItsPageIsNotEndedAndThePersonReadsThatItLives(bool installed, bool runs)
    {
        using var scratch = await StartScratch.CreateAsync("person-start-alive");

        var verbs = new FakeBackgroundVerbs { HoldsShow = true };
        await using var running = runs ? await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: verbs) : null;
        BackgroundServerRig? started = null;

        try
        {
            if (runs)
            {
                await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess());
                await scratch.OthersLetGoOfTheRecordAsync();
            }

            var clock = new ManualClock();
            var told = new ConcurrentQueue<string>();
            var ended = new ConcurrentQueue<int>();
            var tasks = new ScriptedLogonTasks { Started = async (_, _) => started = await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: verbs) };

            tasks.Registered[TaskName] = "the suite's task";

            using var logs = new CapturingLoggerProvider();

            var settings = scratch.ShippingSettings(tasks) with
            {
                InstallRoot = installed ? scratch.InstallRoot : null,
                Clock = clock,
                TellThePerson = (title, message) =>
                {
                    told.Enqueue($"{title}: {message}");
                    return Task.CompletedTask;
                },
                EndProcess = (processId, _, _) =>
                {
                    ended.Enqueue(processId);
                    return "the suite ends nothing";
                },
            };

            var shown = await OpenAsync(settings, page: null, logs, async _ =>
            {
                await UntilAsync(clock, () => verbs.Pages.Count is 1, "the start never asked for the page");
                clock.Advance(PersonStart.AliveInterval);
                await UntilAsync(clock, () => Lines(logs, 6124).Length > 0, "the background never answered beside its page");
                clock.Advance(ProcessBounds.PersonStartHungBound);
            });

            await Assert.That(shown).IsNull();
            await Assert.That(ended).IsEmpty().Because("ending a background that lives can close a browser that an agent is working in");
            await Assert.That(string.Join(" | ", told)).IsEqualTo(
                $"{PersonStart.SlowTitle}: {(runs ? PersonStart.SlowSentence(ProcessBounds.PersonStartHungBound, endsAHungOne: installed) : PersonStart.NotReadySentence)} | "
                + "BrowserAI could not open its page: BrowserAI gave a sign of life, but its page has not opened. This start ended nothing, so the browsers it drives stay open.\n\n"
                + (installed
                    ? $"Start BrowserAI from the Start Menu again in a moment. When its page still does not open, restart the PC, which closes every browser it drives.\n\nBrowserAI's log:\n\n{LogPath}"
                    : "Start this copy again in a moment. When its page still does not open, end its background in Task Manager, which closes every browser it drives, and start that with this command:"
                        + $"\n\n\"{Executable}\" --background --data-root \"{scratch.DataRoot}\""));
            await Assert.That(Lines(logs, 6125)).IsEqualTo(
                "The background gave a sign of life and handed out no page within 150 s, so this start opens none. It ended nothing and left the browsers as they are. The background's own lines in this log can say what its page waits for.");
            await Assert.That(logs.Records.Count(record => record.EventId.Id is 6108 or 6111)).IsEqualTo(0).Because("a background that answers was judged hung");
            await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo(runs ? string.Empty : $"run {TaskName} {PersonStart.StartedByPerson}");
        }
        finally
        {
            if (started is not null)
            {
                await started.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// A background that answers nothing at all is judged hung at the bound and not before, and is asked one question at a
    /// time beside the page. The time that the PC slept is not its time.
    /// </summary>
    [Test]
    public async Task ABackgroundThatAnswersNothingAtAllIsJudgedHungAtTheBoundAndASleepOfThePcDoesNotCount()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-silent");

        var connections = 0;
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // It takes every connection and reads none of them.
        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName, serving: () =>
        {
            _ = Interlocked.Increment(ref connections);
            return letGo.Task.WaitAsync(TestDefaults.InProcessHang);
        });

        try
        {
            await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess());
            await scratch.OthersLetGoOfTheRecordAsync();

            var clock = new ManualClock();
            var ended = new ConcurrentQueue<int>();
            var tasks = new ScriptedLogonTasks();
            using var logs = new CapturingLoggerProvider();

            var settings = scratch.ShippingSettings(tasks);

            await Assert.That(settings.Clock).IsSameReferenceAs(AwakeClock.OfThisPc);

            var watched = settings with
            {
                Clock = new AwakeClock(clock, clock.AwakeTimestamp),
                EndProcess = (processId, _, _) =>
                {
                    ended.Enqueue(processId);
                    return "the suite ends nothing";
                },
            };

            var shown = await OpenAsync(watched, page: null, logs, async opening =>
            {
                await UntilAsync(clock, () => Volatile.Read(ref connections) is 1 && theQuestionHasItsLimit(), "the start never asked for the page");
                clock.Sleep(ProcessBounds.PersonStartHungBound);

                for (var waited = PersonStart.AliveInterval; waited < ProcessBounds.PersonStartHungBound; waited += PersonStart.AliveInterval)
                {
                    clock.Advance(PersonStart.AliveInterval);
                    await UntilAsync(clock, () => Volatile.Read(ref connections) >= 2, "the start never asked whether the background answers at all");
                }

                clock.Advance(PersonStart.AliveInterval - TimeSpan.FromTicks(ManualClock.OneTick));

                await Assert.That(ended).IsEmpty();
                await Assert.That(opening.IsCompleted).IsFalse();
                await Assert.That(Volatile.Read(ref connections)).IsEqualTo(2).Because("a second question has to wait for the answer to the first");

                clock.AdvanceTicks(ManualClock.OneTick);
            });

            // The background can take the connection before the start has given its question a limit, and a clock that is moved
            // in between would give it that much more.
            bool theQuestionHasItsLimit() => clock.UntilTheNewestTimerFires() > PersonStart.AliveInterval;

            await Assert.That(shown).IsNull();
            await Assert.That(ended.ToList()).IsEquivalentTo([Environment.ProcessId]);
            await Assert.That(Lines(logs, 6108)).IsEqualTo($"The background (pid {Environment.ProcessId}) is judged hung: No answer came within 150 s.");
            await Assert.That(logs.Records.Count(record => record.EventId.Id is 6124 or 6125)).IsEqualTo(0);
        }
        finally
        {
            _ = letGo.TrySetResult();
        }
    }

    /// <summary>
    /// A background that says its first word just after the person was told that it has not answered yet opens its page, and
    /// nothing of it is ended.
    /// </summary>
    [Test]
    public async Task ABackgroundThatAnswersJustAfterTheBoxOpensItsPageAndIsNotEnded()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-after-the-box");

        var connections = 0;
        var speaks = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName, serving: () =>
        {
            _ = Interlocked.Increment(ref connections);
            return speaks.Task.WaitAsync(TestDefaults.InProcessHang);
        });

        try
        {
            await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess());
            await scratch.OthersLetGoOfTheRecordAsync();

            var clock = new ManualClock();
            var ended = new ConcurrentQueue<int>();
            var tasks = new ScriptedLogonTasks();
            using var logs = new CapturingLoggerProvider();

            var settings = scratch.ShippingSettings(tasks) with
            {
                Clock = clock,
                EndProcess = (processId, _, _) =>
                {
                    ended.Enqueue(processId);
                    return "the suite ends nothing";
                },
            };

            var shown = await OpenAsync(settings, page: null, logs, async _ =>
            {
                await UntilAsync(clock, () => Volatile.Read(ref connections) is 1 && clock.UntilTheNewestTimerFires() > PageStart.HandOutBound, "the start never asked for the page");
                clock.Advance(PageStart.HandOutBound + TimeSpan.FromSeconds(1));
                await Assert.That(logs.Records.Count(record => record.EventId.Id is 6114)).IsEqualTo(1);
                speaks.SetResult();
            });

            await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Message)));
            await Assert.That(ended).IsEmpty();
            await Assert.That(tasks.Events).IsEmpty();
            await Assert.That(Lines(logs, 6108)).IsEmpty();
        }
        finally
        {
            _ = speaks.TrySetResult();
        }
    }

    /// <summary>
    /// A hung background whose pipe another process holds is ended as well, by the pid its record
    /// names.
    /// </summary>
    /// <remarks>
    /// The background makes the next place on its pipe itself. Once it hangs, the first to connect has
    /// the last place and every later start finds the pipe busy, which must not read as no background.
    /// </remarks>
    [Test]
    public async Task AHungBackgroundWhosePipeAnotherHoldsIsEndedAsWell()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-hung-busy");
        using var scope = new JobObjectScope();

        var standInImage = await ProbeImage.CopyIntoAsync(Path.Combine(scratch.InstallRoot, "current"));
        var ready = Path.Combine(scratch.DataRoot, "stand-in.ready");

        var standIn = await scope.LaunchAsync(standInImage, scratch.DataRoot, "background-standin", scratch.PipeName, scratch.RecordPath, ready, "0");

        await WaitUntilAsync(() => File.Exists(ready) || standIn.HasExited, "the stand-in never took the pipe");
        await Assert.That(standIn.HasExited).IsFalse().Because(await scope.SaidByAsync(standIn.Id));
        await scratch.OthersLetGoOfTheRecordAsync();

        // The stand-in has two places, and a third open finds that both are taken.
        using var first = NamedPipes.OpenClient(scratch.PipeName, out var firstError, out _);
        using var second = NamedPipes.OpenClient(scratch.PipeName, out var secondError, out _);
        using var third = NamedPipes.OpenClient(scratch.PipeName, out var thirdError, out _);

        await Assert.That(first.IsInvalid).IsFalse().Because($"the first place on the pipe was not taken: error {firstError}");
        await Assert.That(second.IsInvalid).IsFalse().Because($"the second place on the pipe was not taken: error {secondError}");
        await Assert.That(third.IsInvalid).IsTrue().Because("the pipe has a place left, so the start would not find it busy");
        await Assert.That(thirdError).IsEqualTo(NamedPipes.ErrorPipeBusy);

        var tasks = new ScriptedLogonTasks { RunAnswer = (_, _) => new TaskReport(TaskChange.Failed, "The suite's task does not start anything.") };
        using var logs = new CapturingLoggerProvider();

        var shown = await OpenAsync(scratch.Settings(tasks) with { HungBound = PersonStart.LookInterval }, page: null, logs);

        await Assert.That(Lines(logs, 6108)).IsEqualTo($"The background (pid {standIn.Id}) is judged hung: No answer came within 0.1 s, because every place on its pipe was taken.");
        await Assert.That(Lines(logs, 6110)).IsEqualTo($"The hung background (pid {standIn.Id}) was ended, and a new one is started through the task.");
        await Assert.That(await standIn.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(File.Exists(scratch.RecordPath)).IsFalse();
        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson}");
        await Assert.That(shown).IsNull();
    }

    /// <summary>
    /// A background that came while the start waited is asked and not ended: another start has ended the hung one, and the
    /// new one has had none of its time.
    /// </summary>
    [Test]
    public async Task ABackgroundThatCameDuringTheWaitIsAskedAndNotEnded()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-another-came");
        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: new FakeBackgroundVerbs { HoldsShow = true });

        // The hung one, and the one after it. Both are this process here, and only the time tells them apart.
        var created = ProcessLiveness.CreationTimeOfThisProcess();

        var newRecord = scratch.RecordPath + ".new";

        await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, created - 1);
        await HandWrittenRecord.WriteAsync(newRecord, Environment.ProcessId, created);
        await scratch.OthersLetGoOfTheRecordAsync();

        var ended = new ConcurrentQueue<long>();

        // The start runs the task after it has given up on the hung one. From here on the new one answers.
        var tasks = new ScriptedLogonTasks { Asked = (_, _) => background.Verbs.HoldsShow = false };

        tasks.Registered[TaskName] = "the suite's task";

        using var logs = new CapturingLoggerProvider();

        var clock = new ManualClock();

        try
        {
            var shown = await OpenAsync(
                scratch.ShippingSettings(tasks) with
                {
                    Clock = clock,

                    // Shorter than the pause before the question beside the page, which this background answers.
                    HungBound = PersonStart.LookInterval,
                    NewOneBound = ProcessBounds.PersonStartHungBound,
                    EndProcess = (_, at, _) =>
                    {
                        ended.Enqueue(at);
                        return null;
                    },
                },
                page: null,
                logs,
                async _ =>
                {
                    // The start has read the record by now, and reads it again when its limit has passed.
                    await UntilAsync(clock, () => background.Verbs.Pages.Count is 1, "the start never asked for the page");
                    File.Move(newRecord, scratch.RecordPath, overwrite: true);
                    clock.Advance(PersonStart.LookInterval);
                });

            await Assert.That(ended).IsEmpty();
            await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Message)));
            await Assert.That(Lines(logs, 6108)).IsEmpty();
            await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson}");
            await Assert.That((await BackgroundRecord.ReadAsync(scratch.RecordPath))?.CreatedFileTime).IsEqualTo(created);
        }
        finally
        {
            background.Verbs.Release();
        }
    }

    /// <summary>
    /// A start shows one box however often it waits, promises a restart only where there is an install
    /// to restart, and says in a last box that no page came.
    /// </summary>
    /// <remarks>Ending the hung background is only pretended, so the same silent one meets the start twice.</remarks>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AStartShowsOneBoxAndALastOneWhenNoPageCame(bool installed)
    {
        using var scratch = await StartScratch.CreateAsync("person-start-boxes");
        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: new FakeBackgroundVerbs { HoldsShow = true });

        await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess());
        await scratch.OthersLetGoOfTheRecordAsync();

        var told = new ConcurrentQueue<string>();
        var closed = new ConcurrentQueue<string>();
        var tasks = new ScriptedLogonTasks();

        tasks.Registered[TaskName] = "the suite's task";

        using var logs = new CapturingLoggerProvider();

        var clock = new ManualClock();
        var settings = scratch.ShippingSettings(tasks) with
        {
            InstallRoot = installed ? scratch.InstallRoot : null,
            Clock = clock,

            // Shorter than the pause before the question beside the page, which this background answers.
            HandOutBound = PersonStart.LookInterval,
            HungBound = PersonStart.LookInterval * 10,
            EndProcess = static (_, _, _) => null,

            // Closed a moment later, as by a person. The start has to wait for the last box, because the
            // box goes with the process.
            TellThePerson = async (title, message) =>
            {
                told.Enqueue($"{title}: {message}");
                await Task.Delay(PersonStart.LookInterval);
                closed.Enqueue(title);
            },
        };

        var shown = await OpenAsync(settings, page: null, logs, async opening =>
        {
            await UntilAsync(clock, () => background.Verbs.Pages.Count is 1, "the start never asked for the page");
            clock.Advance(settings.HandOutBound);
            await UntilAsync(clock, () => opening.IsCompleted, "the start never ended", settings.HungBound);
        });

        await Assert.That(shown).IsNull();
        await Assert.That(closed).Contains(PersonStart.NoPageTitle).Because("the last box would go with the process before anybody has read it");
        await Assert.That(string.Join(" | ", told)).IsEqualTo(
            "BrowserAI has not answered yet: BrowserAI is running and has not answered yet. A busy PC can cause that. Its page opens as soon as it answers."
            + (installed ? "\n\nIf it gives no sign of life within 1 seconds, it is started anew. That closes every browser it drives, also one that an agent is working in." : string.Empty)
            + " | BrowserAI could not open its page: "
            + (installed
                ? $"BrowserAI was started and does not answer.\n\nStart BrowserAI from the Start Menu again. That start ends the one that does not answer and starts another.\n\nBrowserAI's log:\n\n{LogPath}"
                : "BrowserAI is running and does not answer. This copy of it is not installed, so this start does not end it."
                    + $"\n\nEnd it in Task Manager. Then start its background with this command, and start this copy again:\n\n\"{Executable}\" --background --data-root \"{scratch.DataRoot}\""));
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 6114)).IsEqualTo(1);
        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo(installed ? $"run {TaskName} {PersonStart.StartedByPerson}" : string.Empty);
    }

    /// <summary>
    /// The box about a start that is still waiting comes at its moment after the click, also when the start waits for the
    /// updater or for a background that has no pipe yet, and it comes once.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ThePersonIsToldAfterTenSecondsWhateverTheStartWaitsFor(bool updaterRuns)
    {
        using var scratch = await StartScratch.CreateAsync("person-start-not-ready");
        using var logs = new CapturingLoggerProvider();

        var clock = new ManualClock();
        var began = clock.GetTimestamp();
        var told = new ConcurrentQueue<string>();
        var looks = 0;
        var tasks = new ScriptedLogonTasks();

        tasks.Registered[TaskName] = "the suite's task";

        var settings = scratch.ShippingSettings(tasks) with
        {
            Clock = clock,
            FindUpdater = root =>
            {
                _ = Interlocked.Increment(ref looks);
                return updaterRuns ? new MemoryStream() : null;
            },
            TellThePerson = (title, message) =>
            {
                told.Enqueue($"{title}: {message}");
                return Task.CompletedTask;
            },
        };

        var bound = updaterRuns ? PersonStart.DefaultUpdaterBound : PersonStart.DefaultStartBound;

        const string Box = "BrowserAI has not answered yet: BrowserAI is not ready yet. A busy PC can cause that. Its page opens as soon as it is ready.";

        var shown = await OpenAsync(settings, page: null, logs, async opening =>
        {
            await UntilAsync(clock, () => updaterRuns ? Volatile.Read(ref looks) > 0 : !tasks.Events.IsEmpty, "the start never came to its wait");

            clock.Advance(PageStart.HandOutBound - clock.GetElapsedTime(began) - TimeSpan.FromTicks(ManualClock.OneTick));
            await Assert.That(told).IsEmpty();

            clock.AdvanceTicks(ManualClock.OneTick);
            await Assert.That(string.Join(" | ", told)).IsEqualTo(Box);

            clock.Advance(bound);
            await UntilAsync(clock, () => opening.IsCompleted, "the start never ended", PersonStart.LookInterval);
        });

        await Assert.That(shown).IsNull();
        await Assert.That(clock.GetElapsedTime(began)).IsLessThan(PageStart.HandOutBound + bound + TimeSpan.FromSeconds(1)).Because("each wait ends at its own limit");
        await Assert.That(told.Count).IsEqualTo(2).Because(string.Join(" | ", told));
        await Assert.That(told.Last()).StartsWith("BrowserAI could not open its page: ");
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 6114)).IsEqualTo(1);
        await Assert.That(tasks.Events.IsEmpty).IsEqualTo(updaterRuns);
    }

    /// <summary>
    /// The time before the box counts from the beginning, also while the start still reads its first file. The box then says
    /// nothing that is not known yet, and it stays the only one.
    /// </summary>
    /// <remarks>
    /// The record is a pipe here that says nothing until the test closes it, as a disk that is slow. An empty record is none.
    /// </remarks>
    [Test]
    public async Task ThePersonIsToldAfterTenSecondsAlsoWhileTheStartReadsItsFirstFile()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-slow-disk");
        using var logs = new CapturingLoggerProvider();

        var name = "browserai-test-" + Guid.NewGuid().ToString("N");
        await using var disk = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var clock = new ManualClock();
        var told = new ConcurrentQueue<string>();
        var tasks = new ScriptedLogonTasks { RunAnswer = (_, _) => new TaskReport(TaskChange.Failed, "The suite's task does not start anything.") };

        var settings = scratch.ShippingSettings(tasks) with
        {
            Clock = clock,
            RecordPath = @"\\.\pipe\" + name,
            TellThePerson = (title, message) =>
            {
                told.Enqueue($"{title}: {message}");
                return Task.CompletedTask;
            },
        };

        var shown = await OpenAsync(settings, page: null, logs, async _ =>
        {
            await disk.WaitForConnectionAsync().WaitAsync(TestDefaults.InProcessHang);

            clock.Advance(PageStart.HandOutBound - TimeSpan.FromTicks(ManualClock.OneTick));
            await Assert.That(told).IsEmpty();

            clock.AdvanceTicks(ManualClock.OneTick);
            await Assert.That(string.Join(" | ", told)).IsEqualTo($"{PersonStart.SlowTitle}: {PersonStart.NotReadySentence}");

            await disk.DisposeAsync();
        });

        await Assert.That(shown).IsNull();
        await Assert.That(told.Count).IsEqualTo(2).Because(string.Join(" | ", told));
        await Assert.That(told.Last()).StartsWith("BrowserAI could not open its page: ");
    }

    /// <summary>
    /// On a very busy PC a background can need minutes to open its pipe. The start waits for it for as long as a relay calls
    /// such a background still starting, and opens the page.
    /// </summary>
    [Test]
    public async Task ABackgroundThatIsSlowToOpenItsPipeIsWaitedForAsLongAsARelayCallsItStarting()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-slow-pipe");
        using var logs = new CapturingLoggerProvider();

        var clock = new ManualClock();
        var tasks = new ScriptedLogonTasks();

        tasks.Registered[TaskName] = "the suite's task";

        var settings = scratch.ShippingSettings(tasks) with { Clock = clock };

        var shown = await OpenAsync(settings, page: null, logs, async opening =>
        {
            await UntilAsync(clock, () => !tasks.Events.IsEmpty, "the task was never asked");
            clock.Advance(RelayConstants.HangBound - TimeSpan.FromSeconds(1));

            await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName);

            await UntilAsync(clock, () => opening.IsCompleted, "the start never ended", PersonStart.LookInterval);
        });

        await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Message)));
    }

    /// <summary>
    /// A background that will not serve out of its folder says so in its record and ends. The person reads that at once,
    /// because no wait brings its pipe.
    /// </summary>
    [Test]
    public async Task AFolderThatTheNewBackgroundRefusesIsToldWithoutWaitingForItsPipe()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-refused-early");
        using var logs = new CapturingLoggerProvider();

        var clock = new ManualClock();
        var began = clock.GetTimestamp();
        var tasks = new ScriptedLogonTasks();

        tasks.Registered[TaskName] = "the suite's task";

        var settings = scratch.ShippingSettings(tasks) with { Clock = clock };

        var told = await ToldAsync(settings, logs, async telling =>
        {
            // The start has read the record once by then, and reads it again a second later at the earliest.
            await UntilAsync(clock, () => clock.GetElapsedTime(began) >= PersonStart.LookInterval * 2, "the start never looked for the pipe", PersonStart.LookInterval);
            await RefusesItsRootAsync(scratch, TimeProvider.System.GetUtcNow());

            // Every step of the clock is one look of the start's, so it has moved by what the start waited.
            await UntilAsync(clock, () => telling.IsCompleted, "the start never ended", PersonStart.LookInterval);
        });

        await Assert.That(told).StartsWith(@"BrowserAI could not open its page: BrowserAI does not start, because it will not serve out of its data root 'D:\shared'");
        await Assert.That(clock.GetElapsedTime(began)).IsLessThanOrEqualTo(PersonStart.RecordInterval + PersonStart.LookInterval);
        await Assert.That(Lines(logs, 6127)).StartsWith("The background that this start asked for does not start. BrowserAI does not start, because it will not serve out of its data root");
    }

    /// <summary>
    /// A start that Windows answered with success and that brought no background is asked again, and the page opens then.
    /// It is not asked while the updater runs, which would end what comes.
    /// </summary>
    [Test]
    public async Task ATaskWhoseStartWasLostIsAskedAgainAndThePageOpens()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-ask-again");
        using var logs = new CapturingLoggerProvider();

        var clock = new ManualClock();
        var began = clock.GetTimestamp();
        var askedAt = new ConcurrentQueue<TimeSpan>();
        var updating = false;
        var looks = 0;
        BackgroundServerRig? background = null;

        var tasks = new ScriptedLogonTasks
        {
            Asked = (_, _) => askedAt.Enqueue(clock.GetElapsedTime(began)),

            // The first start is lost: the task still ran.
            Started = async (_, _) => background = askedAt.Count > 1 ? await BackgroundServerRig.StartAsync(scratch.PipeName) : null,
        };

        tasks.Registered[TaskName] = "the suite's task";

        try
        {
            var settings = scratch.ShippingSettings(tasks) with
            {
                Clock = clock,
                FindUpdater = root =>
                {
                    _ = Interlocked.Increment(ref looks);
                    return Volatile.Read(ref updating) ? new MemoryStream() : null;
                },
            };

            var shown = await OpenAsync(settings, page: null, logs, async opening =>
            {
                await UntilAsync(clock, () => !askedAt.IsEmpty, "the task was never asked");
                await UntilAsync(clock, () => clock.GetElapsedTime(began) >= PersonStart.LookInterval * 5, "the start never looked for the pipe", PersonStart.LookInterval);
                await Assert.That(askedAt.Count).IsEqualTo(1).Because("a background needs time to open its pipe");

                Volatile.Write(ref updating, true);
                clock.Advance(PersonStart.DefaultAskAgain);
                await UntilAsync(clock, () => Volatile.Read(ref looks) >= 3, "the start never came to ask again", PersonStart.LookInterval);
                await Assert.That(askedAt.Count).IsEqualTo(1).Because("the updater would have ended the background the task started");

                Volatile.Write(ref updating, false);
                await UntilAsync(clock, () => opening.IsCompleted, "the start never ended", PersonStart.LookInterval);
            });

            await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress);
            await Assert.That(askedAt.Count).IsEqualTo(2);
            await Assert.That(askedAt.Last()).IsGreaterThanOrEqualTo(PersonStart.DefaultAskAgain);
            await Assert.That(Lines(logs, 6126)).IsEqualTo($"No background has opened its pipe yet, so the task '{TaskName}' is asked for one again.");
        }
        finally
        {
            if (background is not null)
            {
                await background.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// A start that meets another account's pipe asks it nothing, ends nothing and runs no task: a background
    /// of this user cannot take the name. The person is told whose it is, in the only box there is.
    /// </summary>
    [Test]
    [NotInParallel(AnotherAccountsPipe.OneAtATime)]
    public async Task AStartThatMeetsAnotherAccountsPipeStartsNothingAndTellsThePersonWhoseItIs()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-not-ours");

        var told = new ConcurrentQueue<string>();
        var ended = new ConcurrentQueue<int>();
        var tasks = new ScriptedLogonTasks();

        tasks.Registered[TaskName] = "the suite's task";

        using var logs = new CapturingLoggerProvider();

        var settings = scratch.Settings(tasks) with
        {
            PipeName = AnotherAccountsPipe.Name,
            TellThePerson = (title, message) =>
            {
                told.Enqueue($"{title}: {message}");
                return Task.CompletedTask;
            },
            EndProcess = (processId, _, _) =>
            {
                ended.Enqueue(processId);
                return "the suite ends nothing";
            },
        };

        var whose = BackgroundPipe.TakenBy(await AnotherAccountsPipe.OwnerAsync());
        var shown = await OpenAsync(settings, page: null, logs);

        await Assert.That(shown).IsNull();
        await Assert.That(string.Join(" | ", told)).IsEqualTo(
            $"BrowserAI could not open its page: {whose}\n\nEnd the program of that account, or restart the PC. Then start BrowserAI from the Start Menu again.");
        await Assert.That(Lines(logs, 6118)).IsEqualTo($"This start opens no page and starts no background. {whose}");
        await Assert.That(tasks.Events).IsEmpty();
        await Assert.That(ended).IsEmpty();
    }

    /// <summary>
    /// A start that finds this install's updater running starts no background until it has gone, and
    /// one that cannot tell goes on.
    /// </summary>
    /// <remarks>
    /// The updater ends whatever runs under the install root. A background it ended would leave no clean
    /// end in its record, which a relay reads as a crash. The start waits and does not give up, because
    /// Velopack's stub starts BrowserAI through the same program.
    /// </remarks>
    [Test]
    public async Task AStartDuringAnUpdateStartsNoBackground()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-update");

        var tasks = new ScriptedLogonTasks { RunAnswer = (_, _) => new TaskReport(TaskChange.Failed, "The suite's task does not start anything.") };
        using var logs = new CapturingLoggerProvider();

        var updating = await OpenAsync(scratch.Settings(tasks) with { FindUpdater = static _ => new MemoryStream(), UpdaterBound = TimeSpan.FromSeconds(1) }, page: null, logs);

        await Assert.That(updating).IsNull();
        await Assert.That(tasks.Events).IsEmpty().Because("the updater would have ended the background the task started");
        await Assert.That(Lines(logs, 6115)).IsEqualTo("BrowserAI's updater is running, so this start waits up to 1 s for it to end before it starts a background.");
        await Assert.That(Lines(logs, 6117)).IsEqualTo("BrowserAI's updater still runs after 1 s, so this start opens no page and starts no background. An update that was installed starts one, unless its task is disabled or deleted.");

        // An updater that is gone at the third look, as the one behind Velopack's stub is.
        var looked = new ConcurrentQueue<string>();

        _ = await OpenAsync(
            scratch.Settings(tasks) with
            {
                FindUpdater = root =>
                {
                    looked.Enqueue(root);
                    return looked.Count < 3 ? new MemoryStream() : null;
                },
            },
            page: null,
            logs);

        await Assert.That(string.Join(" | ", looked)).IsEqualTo($"{scratch.InstallRoot} | {scratch.InstallRoot} | {scratch.InstallRoot}");
        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson}");
        tasks.Events.Clear();

        _ = await OpenAsync(scratch.Settings(tasks) with { FindUpdater = static _ => throw new Win32Exception(5) }, page: null, logs);

        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson}");
        await Assert.That(Lines(logs, 6116)).IsEqualTo("This start could not check whether BrowserAI's updater is running, so it goes on as if it is not.");
    }

    /// <summary>
    /// A background that ends while it is asked is not judged hung: its connection closes, and the
    /// start goes on to the one the task starts.
    /// </summary>
    [Test]
    public async Task ABackgroundThatEndsWhileItIsAskedIsNotJudgedHung()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-gone");
        using var scope = new JobObjectScope();

        var ready = Path.Combine(scratch.DataRoot, "stand-in.ready");
        var standIn = await scope.LaunchAsync(Path.Combine(AppContext.BaseDirectory, ProbeImage.Name + ".exe"), scratch.DataRoot, "background-standin", scratch.PipeName, scratch.RecordPath, ready, "0");

        await WaitUntilAsync(() => File.Exists(ready) || standIn.HasExited, "the stand-in never took the pipe");
        await Assert.That(standIn.HasExited).IsFalse().Because(await scope.SaidByAsync(standIn.Id));

        var started = new ConcurrentQueue<Task<BackgroundServerRig>>();
        var tasks = new ScriptedLogonTasks
        {
            Started = async (_, _) =>
            {
                await EndedAsync(standIn);
                started.Enqueue(Task.Run(() => BackgroundServerRig.StartAsync(scratch.PipeName)));
            },
        };

        tasks.Registered[TaskName] = "the suite's task";

        try
        {
            using var logs = new CapturingLoggerProvider();

            var shown = await OpenAsync(
                scratch.Settings(tasks) with
                {
                    HandOutBound = PersonStart.LookInterval,

                    // The stand-in ends when its standard input closes, with the question open.
                    TellThePerson = async (_, _) => await standIn.StandardInput.DisposeAsync(),
                },
                page: null,
                logs);

            await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress)
                .Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Message)));
            await Assert.That(logs.Records.Count(record => record.EventId.Id is 6108 or 6109 or 6110)).IsEqualTo(0);
            await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson}");
        }
        finally
        {
            foreach (var starting in started)
            {
                await (await starting).DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Every start that gives no page says in a box what is the matter and what to do about it, because the
    /// person who clicked sees nothing else.
    /// </summary>
    /// <remarks>
    /// A background's own refusal, another account's pipe and a page that Windows does not open have a test of
    /// their own. The box that says that BrowserAI has not answered yet comes in none of them.
    /// </remarks>
    [Test]
    public async Task EveryStartThatGivesNoPageSaysWhatIsTheMatterAndWhatToDo()
    {
        const string Log = $"\n\nBrowserAI's log:\n\n{LogPath}";
        const string Again = "Start BrowserAI from the Start Menu again, and restart the PC when that does not help." + Log;
        const string Reinstall = "Install BrowserAI again, which registers the task.";
        const string Scheduler = "The Task Scheduler could not start 'the task': the scheduler did not answer within 5 s.";
        const string NotRegistered = "The Task Scheduler could not register 'the task': 0x80070005, Access is denied.";
        const string RegisteredTooLate = "The Task Scheduler could not register 'the task': the scheduler did not answer within 5 s.";

        var wrong = new List<string>();
        var rigs = new ConcurrentQueue<BackgroundServerRig>();

        async Task<BackgroundServerRig> silentAsync(StartScratch scratch)
        {
            var rig = await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: new FakeBackgroundVerbs { HoldsShow = true });
            rigs.Enqueue(rig);
            return rig;
        }

        async Task caseAsync(string name, Func<StartScratch, Task<PersonStartSettings>> how, Func<StartScratch, string> sentence)
        {
            using var scratch = await StartScratch.CreateAsync("person-start-no-page");
            using var logs = new CapturingLoggerProvider();

            var told = await ToldAsync(await how(scratch), logs);
            var expected = $"BrowserAI could not open its page: {sentence(scratch)}";

            if (!string.Equals(told, expected, StringComparison.Ordinal))
            {
                wrong.Add($"{name}\n  told: {(told.Length is 0 ? "(nothing)" : told)}\n  want: {expected}");
            }

            if (!logs.Records.Any(static record => record.Level >= LogLevel.Warning))
            {
                wrong.Add($"{name}\n  the log has no line about it");
            }
        }

        static ScriptedLogonTasks refusing() => new() { RunAnswer = static (_, _) => new TaskReport(TaskChange.Failed, Scheduler, CanStillCome: true) };

        static ScriptedLogonTasks starting(Func<Task>? started = null)
        {
            var tasks = new ScriptedLogonTasks { Started = started is null ? null : (_, _) => started() };
            tasks.Registered[TaskName] = "the suite's task";
            return tasks;
        }

        static Func<string, Task<ScheduledTaskReading>> reads(ScheduledTaskState state, string? detail = null) =>
            _ => Task.FromResult(new ScheduledTaskReading(state, detail));

        try
        {
            await caseAsync(
                "a task that somebody disabled",
                scratch => Task.FromResult(scratch.Settings(refusing()) with { ReadTask = reads(ScheduledTaskState.Disabled) }),
                _ => $"The task that starts BrowserAI, '{TaskName}', is disabled, and BrowserAI leaves it so.\n\nEnable it in Task Scheduler, under Task Scheduler Library. Then start BrowserAI from the Start Menu again.");

            await caseAsync(
                "a task that is another account's",
                scratch => Task.FromResult(scratch.Settings(refusing()) with { ReadTask = reads(ScheduledTaskState.NotOurs, @"That account is 'PC\ann'.") }),
                _ => $@"The task that starts BrowserAI, '{TaskName}', belongs to another Windows account on this PC, so BrowserAI leaves it alone. That account is 'PC\ann'."
                    + "\n\nDelete it in Task Scheduler, under Task Scheduler Library, which takes administrator rights. Then start BrowserAI from the Start Menu again, which registers BrowserAI's own.");

            await caseAsync(
                "a scheduler that does not answer",
                scratch => Task.FromResult(scratch.Settings(refusing()) with { ReadTask = reads(ScheduledTaskState.Unknown, Scheduler), StartBound = PersonStart.LookInterval }),
                _ => $"Windows did not start BrowserAI. {Scheduler}\n\n{Again}");

            await caseAsync(
                "an updater that still runs",
                scratch => Task.FromResult(scratch.Settings(starting()) with { FindUpdater = static _ => new MemoryStream(), UpdaterBound = PersonStart.LookInterval }),
                _ => "BrowserAI's updater is still running, so BrowserAI has not started.\n\nStart BrowserAI from the Start Menu again in a few minutes. When this message comes again, restart the PC.");

            await caseAsync(
                "a missing task without its saved copy",
                scratch => Task.FromResult(scratch.Settings(new ScriptedLogonTasks()) with { Definition = static () => Task.FromResult<string?>(null) }),
                _ => $"The task that starts BrowserAI is missing, and the copy of it that the install saved could not be read.\n\n{Reinstall}");

            await caseAsync(
                "a missing task whose saved copy a program has open all the time",
                scratch => Task.FromResult(scratch.Settings(new ScriptedLogonTasks()) with { Definition = static () => Task.FromException<string?>(new IOException("A program has it open.")), StartBound = PersonStart.LookInterval }),
                _ => $"The task that starts BrowserAI is missing, and the copy of it that the install saved could not be read.\n\n{Reinstall}");

            await caseAsync(
                "a missing task that Windows does not register again",
                scratch => Task.FromResult(scratch.Settings(new RefusingScheduler(NotRegistered)) with { Definition = static () => Task.FromResult<string?>("the definition the install saved") }),
                _ => $"The task that starts BrowserAI is missing, and Windows did not register it again. {NotRegistered}\n\n{Reinstall}");

            await caseAsync(
                "a missing task that Windows does not say it registered again",
                scratch => Task.FromResult(scratch.Settings(new RefusingScheduler(RegisteredTooLate, canStillCome: true)) with { Definition = static () => Task.FromResult<string?>("the definition the install saved"), StartBound = PersonStart.LookInterval }),
                _ => $"The task that starts BrowserAI is missing, and Windows has not said that it registered it again. {RegisteredTooLate}\n\n{Again}");

            await caseAsync(
                "an install without the name of its task",
                scratch => Task.FromResult(scratch.Settings(starting()) with { TaskName = null }),
                _ => $"BrowserAI is not running, and this install does not know the name of the task that starts it.\n\n{Reinstall}");

            await caseAsync(
                "a copy that is not installed",
                scratch => Task.FromResult(scratch.Settings(starting()) with { InstallRoot = null }),
                scratch => "BrowserAI is not running, and this copy of it is not installed, so nothing starts it."
                    + $"\n\nStart its background with this command, and then start this copy again:\n\n\"{Executable}\" --background --data-root \"{scratch.DataRoot}\"");

            await caseAsync(
                "a background that never opens its pipe",
                scratch => Task.FromResult(scratch.Settings(starting()) with { StartBound = PersonStart.LookInterval }),
                _ => $"BrowserAI was started and was not ready within 0.1 seconds.\n\n{Again}");

            await caseAsync(
                "a background that refuses its data root",
                scratch => Task.FromResult(scratch.Settings(starting(() => RefusesItsRootAsync(scratch, TimeProvider.System.GetUtcNow()))) with { StartBound = PersonStart.LookInterval }),
                _ => @"BrowserAI does not start, because it will not serve out of its data root 'D:\shared': it is outside this user's profile."
                    + "\n\nTo put that right, give BrowserAI a data root under 'C:\\Users\\ann'.");

            await caseAsync(
                "a refusal of a background that was started long before",
                async scratch =>
                {
                    await RefusesItsRootAsync(scratch, HandWrittenRecord.StartedAt);
                    return scratch.Settings(starting()) with { StartBound = PersonStart.LookInterval };
                },
                _ => $"BrowserAI was started and was not ready within 0.1 seconds.\n\n{Again}");

            // Windows can set the PC's clock back or forward between two backgrounds.
            await caseAsync(
                "an old refusal that seems to be of tomorrow",
                async scratch =>
                {
                    await RefusesItsRootAsync(scratch, TimeProvider.System.GetUtcNow() + TimeSpan.FromDays(1));
                    return scratch.Settings(starting()) with { StartBound = PersonStart.LookInterval };
                },
                _ => $"BrowserAI was started and was not ready within 0.1 seconds.\n\n{Again}");

            await caseAsync(
                "a new refusal that seems to be older than the one before it",
                async scratch =>
                {
                    await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess() - 1, ended: nameof(BackgroundEnd.Refused));
                    await scratch.OthersLetGoOfTheRecordAsync();
                    return scratch.Settings(starting(() => RefusesItsRootAsync(scratch, HandWrittenRecord.StartedAt))) with { StartBound = PersonStart.LookInterval };
                },
                _ => @"BrowserAI does not start, because it will not serve out of its data root 'D:\shared': it is outside this user's profile."
                    + "\n\nTo put that right, give BrowserAI a data root under 'C:\\Users\\ann'.");

            await caseAsync(
                "a hung background that cannot be ended",
                async scratch =>
                {
                    _ = await silentAsync(scratch);
                    await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess());
                    await scratch.OthersLetGoOfTheRecordAsync();
                    return scratch.Settings(starting()) with { HungBound = PersonStart.LookInterval, EndProcess = static (_, _, _) => "the suite ends nothing" };
                },
                _ => $"BrowserAI is running and does not answer, and this start could not end it.\n\nRestart the PC, which ends it. Then start BrowserAI from the Start Menu again.{Log}");

            await caseAsync(
                "a hung background of a copy that is not installed",
                async scratch =>
                {
                    _ = await silentAsync(scratch);
                    await HandWrittenRecord.WriteAsync(scratch.RecordPath, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess());
                    await scratch.OthersLetGoOfTheRecordAsync();
                    return scratch.Settings(starting()) with { InstallRoot = null, HungBound = PersonStart.LookInterval };
                },
                scratch => "BrowserAI is running and does not answer. This copy of it is not installed, so this start does not end it."
                    + $"\n\nEnd it in Task Manager. Then start its background with this command, and start this copy again:\n\n\"{Executable}\" --background --data-root \"{scratch.DataRoot}\"");

            await caseAsync(
                "a new background that hangs as well",
                scratch => Task.FromResult(scratch.Settings(starting(async () => _ = await silentAsync(scratch))) with { HungBound = PersonStart.LookInterval }),
                _ => $"BrowserAI was started and does not answer.\n\nStart BrowserAI from the Start Menu again. That start ends the one that does not answer and starts another.{Log}");

            await caseAsync(
                "a background that gives no address",
                async scratch =>
                {
                    rigs.Enqueue(await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: new FakeBackgroundVerbs { Address = string.Empty }));
                    return scratch.Settings(starting());
                },
                _ => $"BrowserAI answered and did not say where its page is.\n\n{Again}");

            await caseAsync(
                "a failure that nobody thought of",
                scratch => Task.FromResult(scratch.Settings(new ScriptedLogonTasks()) with { Definition = static () => throw new InvalidOperationException("The suite's own failure.") }),
                _ => $"BrowserAI met something it did not expect, so its page did not open.\n\n{Again}");
        }
        finally
        {
            foreach (var rig in rigs)
            {
                await rig.DisposeAsync();
            }
        }

        await Assert.That(string.Join("\n", wrong)).IsEmpty();
    }

    /// <summary>Writes the record of a background that would not serve out of its data root.</summary>
    private static async Task RefusesItsRootAsync(StartScratch scratch, DateTimeOffset at)
    {
        _ = await BackgroundRecord.RefusedAsync(
            scratch.RecordPath,
            BackgroundServerRig.Build,
            "image",
            new RootRefusal(JudgedRoot.Data, @"D:\shared", "it is outside this user's profile", @"give BrowserAI a data root under 'C:\Users\ann'."),
            at);

        await scratch.OthersLetGoOfTheRecordAsync();
    }

    /// <summary>
    /// A start whose address Windows would not open fails and says so, with the log that says why. Where nobody
    /// watches it only fails.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AStartWhosePageWindowsDoesNotOpenFailsAndSaysSo(bool watched)
    {
        using var scratch = await StartScratch.CreateAsync("person-start-not-opened");
        await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName);
        using var logs = new CapturingLoggerProvider();

        var opens = false;
        var logger = logs.CreateLogger("start");
        var told = new ConcurrentQueue<string>();
        var settings = scratch.Settings(new ScriptedLogonTasks()) with
        {
            OpenAddress = address => PageOpener.DeliverAsync(address, writeTo: null, _ => Task.FromResult(opens), logger),
            TellThePerson = !watched ? null : (title, message) =>
            {
                told.Enqueue($"{title}: {message}");
                return Task.CompletedTask;
            },
        };

        await Assert.That(await EndOfAsync(settings, page: null, logs)).IsFalse();
        await Assert.That(string.Join(" | ", told)).IsEqualTo(!watched
            ? string.Empty
            : "BrowserAI could not open its page: BrowserAI's page did not open in a browser."
                + "\n\nLook in Windows Settings, under Apps, Default apps, whether a web browser is chosen. Then start BrowserAI from the Start Menu again."
                + $"\n\nBrowserAI's log:\n\n{LogPath}");

        // The control: a page that opened is no failure, and nothing is said.
        opens = true;
        told.Clear();

        await Assert.That(await EndOfAsync(settings, page: null, logs)).IsTrue();
        await Assert.That(told).IsEmpty();
    }

    /// <summary>A folder that Explorer does not open for the page is in the log, and so is a call that throws. The page is told of both.</summary>
    [Test]
    public async Task AFolderThatExplorerDoesNotOpenIsInTheLogAndToldToThePage()
    {
        const string Folder = @"X:\gone\session";

        using var logs = new CapturingLoggerProvider();
        var logger = logs.CreateLogger("page");

        await Assert.That(await FolderWindow.OpenAsync(Folder, static _ => true, logger).WaitAsync(TestDefaults.InProcessHang)).IsTrue();
        await Assert.That(logs.Records.Count).IsEqualTo(0);

        await Assert.That(await FolderWindow.OpenAsync(Folder, static _ => false, logger).WaitAsync(TestDefaults.InProcessHang)).IsFalse();
        await Assert.That(Lines(logs, 7024)).IsEqualTo($"Explorer did not open {Folder}, which was chosen on the page.");

        await Assert.That(await FolderWindow.OpenAsync(Folder, static _ => throw new InvalidOperationException("no shell"), logger).WaitAsync(TestDefaults.InProcessHang)).IsFalse();
        await Assert.That(Lines(logs, 7021)).IsNotEmpty();
    }

    /// <summary>
    /// Every box a start shows, as <c>title: text</c>, in order, joined with <c> | </c>. A start that opens a
    /// page after all adds that.
    /// </summary>
    private static async Task<string> ToldAsync(PersonStartSettings settings, CapturingLoggerProvider logs)
    {
        var told = new ConcurrentQueue<string>();
        var watched = settings with
        {
            TellThePerson = (title, message) =>
            {
                told.Enqueue($"{title}: {message}");
                return Task.CompletedTask;
            },
        };

        if (await EndOfAsync(watched, page: null, logs))
        {
            told.Enqueue("(a page opened)");
        }

        return string.Join(" | ", told);
    }

    /// <summary>Runs a person's start on a clock that the test moves in <paramref name="meanwhile"/>, and answers what the person was told.</summary>
    private static async Task<string> ToldAsync(PersonStartSettings settings, CapturingLoggerProvider logs, Func<Task, Task> meanwhile)
    {
        var telling = ToldAsync(settings, logs);

        await meanwhile(telling);

        return await telling;
    }

    /// <summary>
    /// The Task Scheduler can start the background and answer too late. The click then opens the page all the same, and
    /// the task is not run a second time.
    /// </summary>
    [Test]
    public async Task AStartThatTheSchedulerAnswersTooLateStillOpensThePage()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-late-answer");
        using var logs = new CapturingLoggerProvider();

        var started = new ConcurrentQueue<BackgroundServerRig>();

        try
        {
            var tasks = new ScriptedLogonTasks { RunAnswer = static (_, _) => new TaskReport(TaskChange.Failed, "The scheduler did not answer in time.", CanStillCome: true) };

            var settings = scratch.Settings(tasks) with
            {
                // The task is looked at once the run had no answer, and by then the background is there.
                ReadTask = async _ =>
                {
                    started.Enqueue(await BackgroundServerRig.StartAsync(scratch.PipeName, verbs: new FakeBackgroundVerbs()));
                    return new ScheduledTaskReading(ScheduledTaskState.Ready, null);
                },
            };

            await Assert.That(await OpenAsync(settings, page: null, logs)).IsNotNull();
            await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"run {TaskName} {PersonStart.StartedByPerson}");
        }
        finally
        {
            foreach (var rig in started)
            {
                await rig.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// A missing task that Windows registers too late to say so is asked for again, whatever Windows says of it meanwhile,
    /// and the page opens. Nobody is told to install BrowserAI again.
    /// </summary>
    [Test]
    public async Task ATaskThatWindowsRegistersTooLateIsAskedForAgainAndThePageOpens()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-late-registration");
        using var logs = new CapturingLoggerProvider();

        var missing = new TaskReport(TaskChange.NotRegistered, "There is no task of that name to start.");
        var late = new TaskReport(TaskChange.Failed, "The scheduler did not answer in time.", CanStillCome: true);
        var started = new TaskReport(TaskChange.Started, "The task was started.");

        // Missing, and registered too late. Then a run without an answer, while the task is still not there. Then it is there.
        var tasks = new SlowScheduler([missing, late, late, started], () => BackgroundServerRig.StartAsync(scratch.PipeName));

        try
        {
            var shown = await OpenAsync(
                scratch.Settings(tasks) with
                {
                    Definition = static () => Task.FromResult<string?>("the definition the install saved"),
                    ReadTask = static _ => Task.FromResult(new ScheduledTaskReading(ScheduledTaskState.Missing, null)),
                },
                page: null,
                logs);

            await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Message)));
            await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo("run | register | run | run");
            await Assert.That(Lines(logs, 6128)).IsEqualTo(
                $"The task '{TaskName}' was missing, and the Task Scheduler has not said that it registered it again. That can still come, so the task is asked for again. {late.Detail}");
            await Assert.That(Lines(logs, 6113)).IsEmpty();
        }
        finally
        {
            if (tasks.Background is { } background)
            {
                await background.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// The task can be turned down at a later ask while the background that an earlier ask started opens its pipe. The page
    /// opens then, and the person reads nothing of the refusal.
    /// </summary>
    [Test]
    public async Task ABackgroundOfAnEarlierAskOpensItsPageAlsoWhenALaterAskIsTurnedDown()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-later-refusal");
        using var logs = new CapturingLoggerProvider();

        var asks = 0;
        BackgroundServerRig? background = null;

        // The scheduler answers the first ask too late, and turns the second one down.
        var tasks = new ScriptedLogonTasks { RunAnswer = (_, _) => new TaskReport(TaskChange.Failed, "The suite's scheduler.", CanStillCome: ++asks is 1) };

        try
        {
            var shown = await OpenAsync(
                scratch.Settings(tasks) with
                {
                    AskAgain = TimeSpan.Zero,

                    // The task is looked at behind each ask, and at the second one the background is there.
                    ReadTask = async _ =>
                    {
                        background = asks is 2 ? await BackgroundServerRig.StartAsync(scratch.PipeName) : null;
                        return new ScheduledTaskReading(ScheduledTaskState.Ready, null);
                    },
                },
                page: null,
                logs);

            await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Message)));
            await Assert.That(asks).IsEqualTo(2);
        }
        finally
        {
            if (background is not null)
            {
                await background.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Windows can still carry out a run that it did not answer in time, also after it turned a later one down. So the start
    /// asks no more, and goes on looking for the pipe.
    /// </summary>
    [Test]
    public async Task ARunThatWindowsCanStillCarryOutIsWaitedForAfterALaterOneWasTurnedDown()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-pending-run");
        using var logs = new CapturingLoggerProvider();

        var clock = new ManualClock();
        var asks = 0;
        var tasks = new ScriptedLogonTasks { RunAnswer = (_, _) => new TaskReport(TaskChange.Failed, "The suite's scheduler.", CanStillCome: Interlocked.Increment(ref asks) is 1) };
        var settings = scratch.ShippingSettings(tasks) with { Clock = clock, ReadTask = static _ => Task.FromResult(new ScheduledTaskReading(ScheduledTaskState.Ready, null)) };

        var shown = await OpenAsync(settings, page: null, logs, async opening =>
        {
            await UntilAsync(clock, () => Volatile.Read(ref asks) is 1, "the task was never asked");
            clock.Advance(settings.AskAgain);
            await UntilAsync(clock, () => Volatile.Read(ref asks) is 2, "the task was never asked again", PersonStart.LookInterval);

            // Past the time at which a start that goes on asking has asked again, and then a few looks more.
            clock.Advance(settings.AskAgain);

            var since = clock.GetTimestamp();

            await UntilAsync(clock, () => opening.IsCompleted || clock.GetElapsedTime(since) >= PersonStart.LookInterval * 3, "the start stopped looking for the pipe", PersonStart.LookInterval);

            await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName);

            await UntilAsync(clock, () => opening.IsCompleted, "the start never ended", PersonStart.LookInterval);
        });

        await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Message)));
        await Assert.That(asks).IsEqualTo(2);
    }

    /// <summary>
    /// A record that another program holds until the task was asked can have an old refusal in it, of a folder that was put
    /// right since. It is not the reason of this start, whose background is on its way.
    /// </summary>
    [Test]
    public async Task AnOldRefusalThatCouldNotBeReadAtFirstIsNotTold()
    {
        using var scratch = await StartScratch.CreateAsync("person-start-held-refusal");
        using var logs = new CapturingLoggerProvider();

        await RefusesItsRootAsync(scratch, TimeProvider.System.GetUtcNow());

        await using var holder = new FileStream(scratch.RecordPath, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 1, FileOptions.Asynchronous);

        var clock = new ManualClock();
        var tasks = new ScriptedLogonTasks
        {
            RunAnswer = (_, _) =>
            {
                holder.Dispose();
                return new TaskReport(TaskChange.Started, "The task was started.");
            },
        };

        var shown = await OpenAsync(scratch.ShippingSettings(tasks) with { Clock = clock }, page: null, logs, async opening =>
        {
            await UntilAsync(clock, () => !tasks.Events.IsEmpty, "the task was never asked");

            // The start reads the record at its first look and a second later.
            var since = clock.GetTimestamp();

            await UntilAsync(clock, () => opening.IsCompleted || clock.GetElapsedTime(since) >= PersonStart.RecordInterval * 2, "the start stopped looking for the pipe", PersonStart.LookInterval);

            await using var background = await BackgroundServerRig.StartAsync(scratch.PipeName);

            await UntilAsync(clock, () => opening.IsCompleted, "the start never ended", PersonStart.LookInterval);
        });

        await Assert.That(shown).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Message)));
    }

    /// <summary>
    /// A missing task whose registration Windows did not answer in time can still be registered. So when the next try fails
    /// for good, nobody is told to install BrowserAI again.
    /// </summary>
    /// <param name="savedCopyIsThere">Whether the next try fails at the registration, or at the saved copy before it.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARegistrationThatCanStillComeSendsNobodyToInstallBrowserAIAgain(bool savedCopyIsThere)
    {
        using var scratch = await StartScratch.CreateAsync("person-start-registering");
        using var logs = new CapturingLoggerProvider();

        var missing = new TaskReport(TaskChange.NotRegistered, "There is no task of that name to start.");
        var late = new TaskReport(TaskChange.Failed, "The scheduler did not answer in time.", CanStillCome: true);
        var refused = new TaskReport(TaskChange.Failed, "Access is denied.");
        var tasks = new SlowScheduler([missing, late, missing, refused], () => throw new InvalidOperationException("The suite's scheduler starts nothing here."));
        var reads = 0;

        var told = await ToldAsync(
            scratch.Settings(tasks) with { Definition = () => Task.FromResult(++reads is 1 || savedCopyIsThere ? "the definition the install saved" : null) },
            logs);

        await Assert.That(told).IsEqualTo(
            $"BrowserAI could not open its page: The task that starts BrowserAI is missing, and Windows has not said that it registered it again. {late.Detail}"
            + $"\n\nStart BrowserAI from the Start Menu again, and restart the PC when that does not help.\n\nBrowserAI's log:\n\n{LogPath}");
        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo(savedCopyIsThere ? "run | register | run | register" : "run | register | run");
    }

    /// <summary>
    /// Runs a person's start, and says whether a page opened. The hang detector over it ends after the longest limit that a
    /// test gives the start itself, so that the start says first what it waited for.
    /// </summary>
    private static async Task<bool> EndOfAsync(PersonStartSettings settings, string? page, CapturingLoggerProvider logs)
    {
        var bound = TestDefaults.InProcessHang * 2;

        try
        {
            return await PersonStart.OpenAsync(settings, page, logs.CreateLogger("BrowserAI.App")).WaitAsync(bound);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"The start had not ended after {bound}. It logged:{Environment.NewLine}{string.Join(Environment.NewLine, logs.Records.Select(record => record.Message))}");
        }
    }

    /// <summary>Waits until a stand-in for a background has ended and let go of the pipe.</summary>
    private static async Task EndedAsync(LaunchedProcess standIn)
    {
        if (!await standIn.WaitForExitAsync(TestDefaults.InProcessHang))
        {
            throw new TimeoutException($"The stand-in (pid {standIn.Id}) still ran after {TestDefaults.InProcessHang}, so its pipe is still taken.");
        }
    }

    /// <summary>
    /// Runs a person's start with a hang detector over it, and answers the address it opened, or
    /// <see langword="null"/> when it says that no page opened.
    /// </summary>
    private static async Task<string?> OpenAsync(PersonStartSettings settings, string? page, CapturingLoggerProvider logs)
    {
        var addresses = new ConcurrentQueue<string>();

        var recording = settings with
        {
            OpenAddress = address =>
            {
                addresses.Enqueue(address);
                return Task.FromResult(true);
            },
        };

        var opened = await EndOfAsync(recording, page, logs);

        await Assert.That(addresses.Count).IsEqualTo(opened ? 1 : 0);

        // A test's double that throws is told to the person as any failure, so it would pass for an ordinary end.
        await Assert.That(Lines(logs, 6120)).IsEmpty().Because(string.Join(Environment.NewLine, logs.Records.Select(record => record.Exception)));

        return addresses.SingleOrDefault();
    }

    /// <summary>Runs a person's start on a clock that the test moves in <paramref name="meanwhile"/>, and answers as the other form does.</summary>
    private static async Task<string?> OpenAsync(PersonStartSettings settings, string? page, CapturingLoggerProvider logs, Func<Task, Task> meanwhile)
    {
        var opening = OpenAsync(settings, page, logs);

        await meanwhile(opening);

        return await opening;
    }

    /// <summary>
    /// Waits for what a start does next on a clock that only the test moves. Meanwhile only waits of at most
    /// <paramref name="window"/> are moved on, one for each look at the condition, so that no bound of the start runs out here.
    /// Without a window that is a question that met a busy pipe.
    /// </summary>
    private static Task UntilAsync(ManualClock clock, Func<bool> condition, string whatWentWrong, TimeSpan? window = null) =>
        WaitUntilAsync(
            () =>
            {
                if (condition())
                {
                    return true;
                }

                _ = clock.FireTheNextWithin(window ?? ProcessBounds.PipeBusyRetry);
                return false;
            },
            whatWentWrong);

    /// <summary>Every line one event wrote, in order, joined with <c> | </c>.</summary>
    private static string Lines(CapturingLoggerProvider logs, int eventId) =>
        string.Join(" | ", logs.Records.Where(record => record.EventId.Id == eventId).Select(record => record.Message));

    /// <summary>Saves the definition through the install hook's own step and reads it back.</summary>
    private static async Task<string> SaveTheInstallsDefinitionAsync(StartScratch scratch)
    {
        var resolution = await RegistrationTarget.ResolveAsync(await InstalledLayout.CreateAsync(scratch.InstallRoot));
        var target = resolution.Target;
        var refusal = resolution.Refusal;

        if (!resolution.Resolved)
        {
            throw new InvalidOperationException($"The scratch install does not resolve: {refusal}");
        }

        var report = await SignInTask.ApplyAsync(
            RegistrationIntent.Install,
            target!,
            scratch.DataRoot,
            ScratchLogonTasks.AppId,
            new ScratchLogonTasks(),
            NullLogger.Instance,
            SignInTask.ArgumentsFor(@"C:\Users\someone\BrowserAI-data", updateSource: null));

        return report.Change is TaskChange.Registered && await SignInTask.SavedDefinitionAsync(scratch.InstallRoot) is { } saved
            ? saved
            : throw new InvalidOperationException($"The install hook's step saved no definition: {report.Detail}");
    }

    /// <summary>One start's scratch: an install root, a data root, a pipe of its own and the record beside it.</summary>
    private sealed class StartScratch : IDisposable
    {
        private readonly ScratchDirectory _install;
        private readonly ScratchDirectory _data;

        private StartScratch(ScratchDirectory install, ScratchDirectory data)
        {
            _install = install;
            _data = data;
            PipeName = PublishedBackground.NewPipeName();
            RecordPath = BackgroundRecord.PathFor(DataRoot, PipeName);
        }

        public static async Task<StartScratch> CreateAsync(string label) =>
            new(await ScratchDirectory.CreateAsync(label + "-install"), await ScratchDirectory.CreateAsync(label + "-data"));

        public string InstallRoot => _install.Path;

        public string DataRoot => _data.Path;

        public string PipeName { get; }

        public string RecordPath { get; }

        /// <summary>
        /// Waits until no other program has the record open. A virus scanner can open a file that was just written, and a
        /// start reads the record with one try.
        /// </summary>
        public Task OthersLetGoOfTheRecordAsync() => KeptOnRed.WaitUntilOthersLetGoAsync(Path.GetDirectoryName(RecordPath)!);

        /// <summary>
        /// The settings of <see cref="ShippingSettings"/> with the suite's patience for a real clock. The backgrounds here
        /// share this process with every other test, so one can come up later and answer later than the program's own limits
        /// allow. A test in which none answers sets a short limit.
        /// </summary>
        public PersonStartSettings Settings(ILogonTasks tasks) => ShippingSettings(tasks) with
        {
            HandOutBound = TestDefaults.InProcessHang,
            HungBound = TestDefaults.InProcessHang,
            StartBound = TestDefaults.InProcessHang,
            UpdaterBound = TestDefaults.InProcessHang,
            AskAgain = TestDefaults.InProcessHang,
        };

        /// <summary>
        /// The settings a person's start of this install has, with every limit the program's own. For a test on a clock of
        /// its own: a program with another limit has to fail there.
        /// </summary>
        public PersonStartSettings ShippingSettings(ILogonTasks tasks) => new()
        {
            PipeName = PipeName,
            RecordPath = RecordPath,
            InstallRoot = InstallRoot,
            DataRoot = DataRoot,
            Executable = Executable,
            TaskName = TaskName,
            Definition = static () => throw new InvalidOperationException("The suite's start asked for a definition it was not given."),
            Tasks = tasks,
            ReadTask = static _ => Task.FromResult(new ScheduledTaskReading(ScheduledTaskState.Unknown, null)),

            // Nobody is told anything unless a test says how: a box would be on the person's screen.
            TellThePerson = null,
            OpenAddress = static _ => throw new InvalidOperationException("The suite's start opened a page and was not told where it goes."),
            LogPath = LogPath,
        };

        /// <inheritdoc />
        public void Dispose()
        {
            _install.Dispose();
            _data.Dispose();
        }
    }

    /// <summary>A Task Scheduler that gives one answer after the other, and has a background when it says that it started one.</summary>
    private sealed class SlowScheduler(IEnumerable<TaskReport> answers, Func<Task<BackgroundServerRig>> start) : ILogonTasks
    {
        private readonly ConcurrentQueue<TaskReport> _answers = new(answers);

        /// <summary>Every call's verb, in the order asked.</summary>
        public ConcurrentQueue<string> Events { get; } = new();

        /// <summary>The background that it started, or <see langword="null"/>.</summary>
        public BackgroundServerRig? Background { get; private set; }

        /// <inheritdoc />
        public Task<TaskReport> RegisterAsync(string name, string definition) => NextAsync("register");

        /// <inheritdoc />
        public Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false) => throw new InvalidOperationException("A person's start replaces no task.");

        /// <inheritdoc />
        public Task<TaskReport> RemoveAsync(string name) => throw new InvalidOperationException("A person's start removes no task.");

        /// <inheritdoc />
        public Task<TaskReport> RunAsync(string name, string argument) => NextAsync("run");

        private async Task<TaskReport> NextAsync(string verb)
        {
            Events.Enqueue(verb);

            if (!_answers.TryDequeue(out var answer))
            {
                throw new InvalidOperationException($"The suite's scheduler was asked to {verb} once more than it has answers.");
            }

            if (answer.Change is TaskChange.Started)
            {
                Background = await start();
            }

            return answer;
        }
    }

    /// <summary>A Task Scheduler with no task, which refuses to register one.</summary>
    private sealed class RefusingScheduler(string refusal, bool canStillCome = false) : ILogonTasks
    {
        /// <summary>Every call, as <c>verb name [argument]</c>, in the order asked.</summary>
        public ConcurrentQueue<string> Events { get; } = new();

        /// <inheritdoc />
        public Task<TaskReport> RegisterAsync(string name, string definition)
        {
            Events.Enqueue($"register {name}");
            return Task.FromResult(new TaskReport(TaskChange.Failed, refusal, canStillCome));
        }

        /// <inheritdoc />
        public Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false) => throw new InvalidOperationException("A person's start replaces no task.");

        /// <inheritdoc />
        public Task<TaskReport> RemoveAsync(string name) => throw new InvalidOperationException("A person's start removes no task.");

        /// <inheritdoc />
        public Task<TaskReport> RunAsync(string name, string argument)
        {
            Events.Enqueue($"run {name} {argument}");
            return Task.FromResult(new TaskReport(TaskChange.NotRegistered, $"There is no task '{name}' to start."));
        }
    }
}
