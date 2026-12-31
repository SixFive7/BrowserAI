// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Page;
using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// An installed BrowserAI with its one background, through the suite's own pack, its real
/// <c>Setup.exe</c> and the real Task Scheduler. The task is the only thing that starts the
/// background of an install.
/// </summary>
/// <remarks>
/// <para>
/// Each test has an install of its own, so that one fault cannot hide the next. Nothing reaches the
/// screen: a person's start gets <c>--write-address</c> and a desktop of the suite's own, and every
/// session is headless. A background is stopped through its pipe and never through the task's End.
/// </para>
/// <para>
/// The relays and the person's starts get a client's environment, without <c>BROWSERAI_ROOT</c> and
/// <c>BROWSERAI_UPDATE_FEED</c>, so that the data root reaches them as an argument, as it does through
/// a registration and through the task's action. Only the installer gets the two variables.
/// </para>
/// <para>
/// Whether a relay held a call is read from its own log (<see cref="RelayRecords"/>) and not from a clock,
/// which on a busy PC says something about the PC.
/// </para>
/// </remarks>
internal sealed partial class RealInstallerTests
{
    /// <summary>The seconds a held call's answer names, which are never fewer than the hold.</summary>
    /// <remarks>
    /// How long it may take beyond that is no question for a real clock: the relay asks the Task Scheduler once
    /// the hold has run out, and on a busy PC the answer takes as long as it takes. <c>RelayTests.Holding.cs</c>
    /// holds the bound on a clock that it moves, and a relay that never answers fails the call here.
    /// </remarks>
    private static async Task<TimeSpan> NamedHoldAsync(string text)
    {
        var named = System.Text.RegularExpressions.Regex.Match(text, "in the ([0-9]+) seconds this call was held", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        await Assert.That(named.Success).IsTrue().Because(text);

        var held = TimeSpan.FromSeconds(int.Parse(named.Groups[1].Value, CultureInfo.InvariantCulture));

        await Assert.That(held).IsGreaterThanOrEqualTo(RelayConstants.HoldBound).Because(text);
        return held;
    }

    /// <summary>What the task's <c>$(Arg0)</c> carries when a test runs the task itself, the way its sign-in trigger does.</summary>
    private const string StartedByTheSuite = "suite";

    /// <summary>The exit code of a background that cannot serve, here because its data root was refused.</summary>
    private const int RefusedExitCode = 1;

    /// <summary>
    /// <c>SCHED_E_TASK_DISABLED</c>, the Task Scheduler's answer to a run of a disabled task, as the log
    /// of a person's start spells it.
    /// </summary>
    private const string DisabledByTheScheduler = "0x80041326";

    /// <summary>The harmless executable a stand-in updater is a copy of.</summary>
    private static string StandInSource { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");

    /// <summary>
    /// A person's start of the installed BrowserAI runs the task. The background the scheduler starts
    /// serves the page at the address it hands out, shows no window, and keeps a session across a relay
    /// that is killed. The page still opens at that address after its last tab.
    /// </summary>
    [Test]
    [Property("Ring", "Installed")]
    public async Task APersonsStartRunsTheTaskAndTheBackgroundServesThePageAndKeepsASessionAcrossItsRelays()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var install = await SuiteInstall.InstallAsync(setup, "real-scheduler");

        await Assert.That(install.SetupExitCode).IsEqualTo(0).Because(await install.EvidenceAsync());

        // A copy of the suite's own Chromium, so that the session below downloads nothing.
        await SeedTheProvisionedChromiumAsync(install.DataRoot);

        // No background runs, so a person's start asks the scheduler for one.
        await Assert.That(await install.BackgroundRunsAsync()).IsFalse();

        var start = await PersonStartAsync(install, "first");

        await Assert.That(start.ExitCode).IsEqualTo(0).Because(start.Evidence + await install.EvidenceAsync());
        await Assert.That(start.Address).IsNotNull().Because(start.Evidence);

        var background = await TheSchedulersBackgroundAsync(install, PersonStart.StartedByPerson);

        // No visible window on the person's desktop. The background keeps one hidden window, and finding it
        // shows that this looks at the desktop the background runs on. The two input indicator classes belong
        // to Windows' input framework.
        var owned = TopLevelWindows.All()
            .Where(window => TopLevelWindows.ProcessIdOf(window) == background.ProcessId)
            .ToList();

        await Assert.That(owned.Count).IsGreaterThan(0)
            .Because("the background keeps one hidden top-level window, which is how a sign-out reaches it");

        var visible = owned
            .Where(TopLevelWindows.IsVisible)
            .Select(TopLevelWindows.ClassNameOf)
            .Where(name => !InputIndicatorClasses.Contains(name, StringComparer.Ordinal))
            .ToList();

        await Assert.That(string.Join(", ", visible)).IsEmpty();

        // The page answers at the address the start was handed.
        var uri = new Uri(start.Address!);
        // OpenPageAsync trades the address that carries the token for a cookie.
        var page = await RawHttp.OpenPageAsync(start.Address!);

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);

        // The header names BrowserAI and its version. The headline depends on what this PC holds, so it is
        // not asserted.
        await Assert.That(page.Body).Contains("data-page=\"status\"").Because(page.Raw);
        await Assert.That(page.Body).Contains("<span>BrowserAI</span> <span class=\"version\">");

        // A tab connects and closes.
        using (var tab = await RawEventStream.OpenAsync(uri.Port, uri.AbsolutePath.Trim('/'), tab: 1))
        {
            await Assert.That(tab.Status).IsEqualTo(101);
            await Assert.That(await tab.NextNamedAsync(PageEvents.State)).IsNotNull();
        }

        // A relay, started the way a registration starts it: the handshake and the tool list come from the
        // binary, and a session opened through it is the background's.
        using var sessions = await ScratchDirectory.CreateAsync("real-scheduler-session");
        var session = Path.Combine(sessions.Path, "kept-across-a-relay");
        var marker = $"KEPT-{Guid.NewGuid():N}";

        var first = await install.StartRelayAsync();
        var relay = first.ProcessId;

        try
        {
            var hello = await first.InitializeAsync(SliceRun.OfferedProtocolVersion);

            await Assert.That((string?)hello["protocolVersion"]).IsEqualTo(SliceRun.OfferedProtocolVersion);
            await Assert.That((string?)hello["serverInfo"]?["version"]).IsEqualTo(PublishedSlice.BakedVersion());

            var listed = await first.RoundTripAsync("tools/list", new JsonObject());

            await Assert.That(NamesIn(listed)).IsEqualTo(NamesIn(SessionToolSurface.Rewrite(UpstreamToolList.Compiled.Result(), ToolVerdicts.Compiled)));

            // Every setting an open has to name, each at the default of a hidden session.
            _ = await CallOkAsync(first, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the real-scheduler arm's session, kept across a relay's death",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                [IdleSetting.ParameterName] = SessionTimes.HiddenIdleMinutes,
            });

            _ = await CallOkAsync(first, "browser_navigate", new JsonObject
            {
                ["url"] = "data:text/html," + Uri.EscapeDataString($"<title>{marker}</title><h1>{marker}</h1><input id=typed value=left-as-it-was>"),
                ["session"] = session,
                ["why"] = "the suite leaving a page in a session whose relay it is about to kill",
            });
        }
        finally
        {
            // The way Codex ends a server: terminated, with nothing sent and nothing closed first.
            await first.DisposeAsync();
        }

        // The background has to have seen the first relay go: until then that relay drives the session.
        await WaitUntilAsync(
            async () => (await ProcessLogRecords.InAsync(new LocalAppDataPaths(install.DataRoot).LogDirectory, background.ProcessId, background.CreatedFileTime))
                .Split('\n')
                .Any(line => line.Contains($"Relay {relay.ToString(CultureInfo.InvariantCulture)}-", StringComparison.Ordinal) && line.Contains(" disconnected; ", StringComparison.Ordinal)),
            "the background never said that the killed relay had gone");

        // The next relay takes the session over, page and all.
        await using (var second = await install.StartRelayAsync())
        {
            _ = await second.InitializeAsync(SliceRun.OfferedProtocolVersion);

            var snapshot = await CallOkAsync(second, "browser_snapshot", new JsonObject
            {
                ["session"] = session,
                ["why"] = "the suite's next relay reading the page the killed relay left",
            });

            await Assert.That(TextOf(snapshot)).Contains(marker)
                .Because("the browser the first relay drove is the one the second relay reads, page and all");
            await Assert.That(TextOf(snapshot)).Contains("left-as-it-was");

            _ = await CallOkAsync(second, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                ["why"] = "the suite cleaning up its session",
            });
        }

        // After its last tab the listener is still up at the same address, and the background is the same
        // process on the same pipe.
        var still = await RawHttp.OpenPageAsync(start.Address!);

        await Assert.That(still.Status).IsEqualTo(200).Because(still.Raw);
        await Assert.That(ProcessIdentity.IsAlive(background.ProcessId, background.CreatedFileTime)).IsTrue()
            .Because("the background is resident, and its tab's listener with it");
        await Assert.That(PipeState.HasFreeInstanceNow(install.Pipe)).IsTrue();

        // Stopped through its pipe, never through the task's End.
        var (stopped, detail) = await BackgroundStop.AskAndWaitAsync(install.Pipe, install.Record, BackgroundStop.Bound);

        await Assert.That(stopped).IsEqualTo(BackgroundStopOutcome.Ended).Because(detail);
        await Assert.That((await BackgroundRecord.ReadAsync(install.Record))?.Ended).IsEqualTo(BackgroundEnd.Stopped);
    }

    /// <summary>
    /// With no background a relay holds a call and then names why there is none: the task is missing, or it is
    /// disabled. A person's start registers a missing task again, and is refused by a disabled one. The start that
    /// Setup.exe makes ends by itself.
    /// </summary>
    /// <remarks>
    /// Two installs, so that the two holds, which last as long as a client's patience allows, run at the same
    /// moment. Each has a root, a data root, a task and a pipe of its own.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task ARelayHoldsACallAndThenNamesAMissingOrADisabledTaskAndAPersonsStartRegistersOnlyTheMissingOne()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();

        await using var missing = await SuiteInstall.InstallAsync(setup, "real-scheduler-missing");
        await using var disabled = await SuiteInstall.InstallAsync(setup, "real-scheduler-disabled");

        await Assert.That(missing.SetupExitCode).IsEqualTo(0).Because(await missing.EvidenceAsync());
        await Assert.That(disabled.SetupExitCode).IsEqualTo(0).Because(await disabled.EvidenceAsync());

        // The way Setup.exe starts what it installed: a console, a launcher that is gone and the installer's variable.
        // Velopack reads and clears that variable in an installed program only, so a copy outside an install
        // still has it. Both end.
        using (var elsewhere = await ScratchDirectory.CreateUnderProfileAsync("real-scheduler-copy"))
        {
            var copy = Path.Combine(elsewhere.Path, Path.GetFileName(missing.App));

            await TestFiles.CopyAsync(missing.App, copy);

            await EndsWithNobodyToServeAsync(missing.App);
            await EndsWithNobodyToServeAsync(copy);
        }

        await SideBySideAsync(TheMissingTaskAsync(missing), TheDisabledTaskAsync(disabled));
    }

    private static async Task EndsWithNobodyToServeAsync(string program)
    {
        using var data = await ScratchDirectory.CreateUnderProfileAsync("real-scheduler-console");
        await using var run = await OrphanedConsoleStart.BeginAsync(program, data.Path, startedByTheInstaller: true, TestDefaults.ProcessHang);

        await run.HoldThatItEndsWithNobodyToServeAsync();
    }

    /// <summary>Waits for both halves of a test, and fails with what each of them found.</summary>
    private static async Task SideBySideAsync(Task one, Task other)
    {
        var both = Task.WhenAll(one, other);

        await both.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // An await gives the first failure alone.
        if (both.Exception is { InnerExceptions.Count: > 1 } failures)
        {
            throw new InvalidOperationException(string.Join($"{Environment.NewLine}{Environment.NewLine}and{Environment.NewLine}{Environment.NewLine}", failures.InnerExceptions.Select(failure => failure.Message)), failures);
        }

        await both;
    }

    /// <summary>
    /// A relay answers its first call at once with the update sentence while the install's updater runs.
    /// With no updater it holds its next call and names the missing task once the hold runs out. A
    /// person's start then registers the task again from the definition the install saved, and the same
    /// relay reaches the background.
    /// </summary>
    /// <remarks>
    /// The updater is a copy of <c>cmd.exe</c> at the path of the install's own <c>Update.exe</c>, because
    /// the relay knows an updater only by its full image path. Only the saved definition carries the update
    /// feed, so a task registered again with this install's <c>--update-source</c> comes from
    /// <c>background-task.xml</c> and was not composed from defaults.
    /// </remarks>
    private static async Task TheMissingTaskAsync(SuiteInstall install)
    {
        using var listedDirectory = await ScratchDirectory.CreateAsync("real-scheduler-list");
        var list = new JsonObject { ["directory"] = listedDirectory.Path };

        // Nothing has asked the scheduler for a start since the install.
        await Assert.That(await install.BackgroundRunsAsync()).IsFalse();

        // The install's Update.exe runs, and a relay starts.
        await using var updater = await StandInUpdater.StartAsync(install);
        await using var relay = await install.StartRelayAsync();

        _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var update = await CallAsync(relay, SessionToolSurface.List, list);

        await Assert.That((bool?)update["isError"]).IsTrue();
        await Assert.That(TextOf(update))
            .IsEqualTo(RelayErrors.UpdateInstalling(SessionToolSurface.List, version: null, RawStdioClient.DefaultClientName))
            .Because(await install.EvidenceAsync());
        await Assert.That(await RelayRecords.ReasonsAsync(install.DataRoot, relay)).IsEqualTo(RelayRecords.HeldNothing)
            .Because("waiting cannot change an update that is installing, so the relay holds nothing");

        // It started nothing: its job holds the relay alone, and no background runs.
        await Assert.That(relay.JobProcessIds()).IsEquivalentTo([relay.ProcessId]);
        await Assert.That(await install.BackgroundRunsAsync()).IsFalse();

        // The updater goes, and the install's own Update.exe is back at its path.
        await updater.DisposeAsync();

        await Assert.That(await HashAsync(install.UpdateExe)).IsEqualTo(install.UpdaterDigest);

        // The task is deleted, as a person deletes it.
        await Assert.That((await PatientScheduler.Real.RemoveAsync(install.TaskName)).Change).IsEqualTo(TaskChange.Removed);

        // With no updater, the next call is held for the hold bound and then answered with the missing task,
        // which the relay read and did not repair.
        var (missing, late) = await HeldCallAsync(relay, list);

        await Assert.That(TextOf(missing))
            .IsEqualTo(RelayErrors.NotRunning(SessionToolSurface.List, TaskState.Missing, install.TaskName, detail: null, await NamedHoldAsync(TextOf(missing))))
            .Because(await install.EvidenceAsync());

        var reasons = (await RelayRecords.ReasonsAsync(install.DataRoot, relay)).Split('\n');

        await Assert.That(reasons.Length).IsEqualTo(2 + late).Because(string.Join(Environment.NewLine, reasons));
        await Assert.That(reasons[0]).IsEqualTo(RelayRecords.HeldNothing);
        await Assert.That(reasons[^1]).IsEqualTo(RelayRecords.HeldToTheBound)
            .Because("a missing task is said when the hold runs out, since a background appears by itself at sign-in and after an update");
        await Assert.That(await StoredTasks.DefinitionOfAsync(install.TaskName)).IsNull();
        await Assert.That(await install.BackgroundRunsAsync()).IsFalse();
        await Assert.That(relay.JobProcessIds()).IsEquivalentTo([relay.ProcessId]);

        // A person's start registers the task again from background-task.xml, and starts the background
        // through it.
        var start = await PersonStartAsync(install, "registers-again");

        await Assert.That(start.ExitCode).IsEqualTo(0).Because(start.Evidence + await install.EvidenceAsync());
        await Assert.That(start.Address).IsNotNull().Because(start.Evidence);

        var registered = await StoredTaskOfAsync(install.TaskName);

        await Assert.That(registered).IsNotNull().Because(start.Evidence);
        await Assert.That(Normalised(registered!.Command)).IsEqualTo(Normalised(install.App));
        await Assert.That(registered.Arguments).IsEqualTo(install.TaskAction);
        await Assert.That(registered.InstancesPolicy).IsEqualTo(StoredTask.IgnoreNew);

        _ = await TheSchedulersBackgroundAsync(install, PersonStart.StartedByPerson);

        // OpenPageAsync trades the address that carries the token for a cookie.
        var page = await RawHttp.OpenPageAsync(start.Address!);

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);

        // The same relay reaches it: its next call is passed on and served.
        var watch = Stopwatch.StartNew();
        var served = await CallAsync(relay, SessionToolSurface.List, list);

        await Assert.That((bool?)served["isError"]).IsNotEqualTo(true)
            .Because($"{TextOf(served)}{Environment.NewLine}--- answered after {watch.Elapsed}; an instance of {install.Pipe} free now: {PipeState.HasFreeInstanceNow(install.Pipe)} ---{await install.EvidenceAsync(lines: 400)}{Environment.NewLine}--- the relay's standard error ---{Environment.NewLine}{relay.StandardErrorSoFar()}");

        // Stopped through its pipe.
        var (stopped, detail) = await BackgroundStop.AskAndWaitAsync(install.Pipe, install.Record, BackgroundStop.Bound);

        await Assert.That(stopped).IsEqualTo(BackgroundStopOutcome.Ended).Because(detail);
    }

    /// <summary>
    /// A disabled task refuses a person's start, and a relay holds its call and then names the disabled
    /// task with how to enable it. Both leave it disabled and start nothing.
    /// </summary>
    private static async Task TheDisabledTaskAsync(SuiteInstall install)
    {
        // The task is disabled the way a person disables it.
        var (disabled, said) = await SchedulerToolAsync("/Change", "/TN", install.TaskName, "/DISABLE");

        await Assert.That(disabled).IsEqualTo(0).Because(said);
        await Assert.That((await PatientScheduler.StateOfAsync(install.TaskName)).State).IsEqualTo(ScheduledTaskState.Disabled);

        // A person's start is refused, and starts nothing.
        var start = await PersonStartAsync(install, "refused");

        await Assert.That(start.ExitCode).IsEqualTo(1).Because(start.Evidence);
        await Assert.That(start.Address).IsNull().Because(start.Evidence);
        await Assert.That(start.Records).Contains(DisabledByTheScheduler).Because(start.Evidence);
        await Assert.That(await install.BackgroundRunsAsync()).IsFalse();
        await Assert.That((await PatientScheduler.StateOfAsync(install.TaskName)).State).IsEqualTo(ScheduledTaskState.Disabled);

        // A relay's call is held for the hold bound, and then answered with the disabled task and how to
        // enable it.
        using var listedDirectory = await ScratchDirectory.CreateAsync("real-scheduler-disabled-list");
        await using var relay = await install.StartRelayAsync();

        _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var (answer, late) = await HeldCallAsync(relay, new JsonObject { ["directory"] = listedDirectory.Path });

        await Assert.That(TextOf(answer))
            .IsEqualTo(RelayErrors.NotRunning(SessionToolSurface.List, TaskState.Disabled, install.TaskName, detail: null, await NamedHoldAsync(TextOf(answer))))
            .Because(await install.EvidenceAsync());
        await Assert.That(TextOf(answer)).Contains($"schtasks /Change /TN \"{install.TaskName}\" /ENABLE");

        var reasons = (await RelayRecords.ReasonsAsync(install.DataRoot, relay)).Split('\n');

        await Assert.That(reasons.Length).IsEqualTo(1 + late).Because(string.Join(Environment.NewLine, reasons));
        await Assert.That(reasons[^1]).IsEqualTo(RelayRecords.HeldToTheBound)
            .Because("a disabled task is said when the hold runs out, as every reason a background may still appear for is");

        // The task is as the person left it, and nothing was started.
        await Assert.That((await PatientScheduler.StateOfAsync(install.TaskName)).State).IsEqualTo(ScheduledTaskState.Disabled);
        await Assert.That(await install.BackgroundRunsAsync()).IsFalse();
        await Assert.That(relay.JobProcessIds()).IsEquivalentTo([relay.ProcessId]);
    }

    /// <summary>
    /// A background whose data root <see cref="InstallRootScope"/> refuses records the refusal, and every
    /// call from every relay is told at once what was refused and the remedy, with nothing started again.
    /// </summary>
    /// <remarks>
    /// The root is outside the user's profile. The installer names it, so the hooks write it into the
    /// task's action and into both registrations, as for any root a person names. The answer never sends
    /// the person to a bug report, because this is a matter of configuration.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task ABackgroundWhoseDataRootIsRefusedIsARecordedRefusalThatEveryCallIsToldAtOnce()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();

        using var refused = await ScratchDirectory.CreateAsync("real-scheduler-refused-data");

        await using var install = await SuiteInstall.InstallAsync(setup, "real-scheduler-refused", refused.Path);

        await Assert.That(install.SetupExitCode).IsEqualTo(0).Because(await install.EvidenceAsync());
        await Assert.That((await StoredTaskOfAsync(install.TaskName))?.Arguments).IsEqualTo(install.TaskAction);

        // The task runs, as its sign-in trigger runs it.
        var run = await PatientScheduler.Real.RunAsync(install.TaskName, StartedByTheSuite);

        await Assert.That(run.Change).IsEqualTo(TaskChange.Started).Because(run.Detail);

        // The background refuses its data root, records it and exits, which the scheduler's own last result
        // and the record both say.
        await Assert.That(await WaitForAsync(async () => await StoredTasks.LastRunOfAsync(install.TaskName) is { Result: RefusedExitCode }, TestDefaults.ProcessHang))
            .IsTrue()
            .Because($"the task's last result should become {RefusedExitCode}. {run.Detail} {await install.EvidenceAsync()}");

        var refusal = await BackgroundRecord.ReadAsync(install.Record);

        await Assert.That(refusal).IsNotNull().Because(await install.EvidenceAsync());
        await Assert.That(refusal!.Ended).IsEqualTo(BackgroundEnd.Refused);
        await Assert.That(refusal.Refusal).IsNotNull();
        await Assert.That(refusal.Refusal!.Which).IsEqualTo(JudgedRoot.Data);
        await Assert.That(ProcessIdentity.IsAlive(refusal.ProcessId, refusal.CreatedFileTime)).IsFalse();
        await Assert.That(await install.BackgroundRunsAsync()).IsFalse();

        // Every call from every relay is told the refusal at once, and nothing starts.
        var logs = new LocalAppDataPaths(install.DataRoot).LogDirectory;

        using var listedDirectory = await ScratchDirectory.CreateAsync("real-scheduler-refused-list");
        var list = new JsonObject { ["directory"] = listedDirectory.Path };

        for (var relays = 0; relays < 2; relays++)
        {
#pragma warning disable CA2000 // Disposed on every path by the await using; the rule does not follow an awaited factory inside a loop.
            await using var relay = await install.StartRelayAsync();
#pragma warning restore CA2000

            _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

            for (var calls = 0; calls < 2; calls++)
            {
                var answer = await CallAsync(relay, SessionToolSurface.List, list);
                var text = TextOf(answer);

                await Assert.That((bool?)answer["isError"]).IsTrue();
                await Assert.That(text).IsEqualTo(RelayErrors.RootRefused(SessionToolSurface.List, refusal.Refusal, logs)).Because(await install.EvidenceAsync());
                await Assert.That(text).Contains(refusal.Refusal.Root);
                await Assert.That(text).DoesNotContain(RelayErrors.IssuesUrl);
            }

            await Assert.That(await RelayRecords.ReasonsAsync(install.DataRoot, relay)).IsEqualTo($"{RelayRecords.HeldNothing}\n{RelayRecords.HeldNothing}")
                .Because("holding cannot change a recorded refusal, so the relay holds neither call");
            await Assert.That(relay.JobProcessIds()).IsEquivalentTo([relay.ProcessId]);
        }

        // Nothing started it again: the record still names the same process.
        var after = await BackgroundRecord.ReadAsync(install.Record);

        await Assert.That(after?.ProcessId).IsEqualTo(refusal.ProcessId);
        await Assert.That(after?.Ended).IsEqualTo(BackgroundEnd.Refused);
        await Assert.That(await install.BackgroundRunsAsync()).IsFalse();
    }

    /// <summary>
    /// Holds that the background of an install is the Task Scheduler's process, running the install's one
    /// executable with the task's action.
    /// </summary>
    private static async Task<BackgroundRecordState> TheSchedulersBackgroundAsync(SuiteInstall install, string startedBy)
    {
        var record = await BackgroundRecord.ReadAsync(install.Record);

        await Assert.That(record).IsNotNull().Because(await install.EvidenceAsync());
        await Assert.That(record!.Ended).IsNull().Because(await install.EvidenceAsync());
        await Assert.That(ProcessIdentity.IsAlive(record.ProcessId, record.CreatedFileTime)).IsTrue().Because(await install.EvidenceAsync());

        // Its parent is the process that hosts the Task Scheduler's service, and it sits in the scheduler's
        // job: nothing of this suite started it.
        await Assert.That(ParentProcess.IdOf(record.ProcessId)).IsEqualTo(ScheduledProcess.ServiceProcessId());
        await Assert.That(ScheduledProcess.IsInAnyJob(record.ProcessId)).IsTrue();

        // It runs this install's executable, with the start's reason in place of $(Arg0).
        await Assert.That(Normalised(ProcessCommandLine.ImagePathOf(record.ProcessId) ?? "<unreadable>")).IsEqualTo(Normalised(install.App));
        await Assert.That(ProcessCommandLine.Of(record.ProcessId) ?? "<unreadable>")
            .Contains(install.TaskAction.Replace("$(Arg0)", startedBy, StringComparison.Ordinal));

        return record;
    }

    /// <summary>What one person's start did. The exit code is null when it was still running after the hang detector.</summary>
    private sealed record PersonStartRun(int? ExitCode, string? Address, string Records)
    {
        /// <summary>The whole of it, for a failure message.</summary>
        public string Evidence =>
            $"The person's start exited with {ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "<nothing: still running>"} and wrote {Address ?? "<no address>"}. Its own records:{Environment.NewLine}{Records}{Environment.NewLine}";
    }

    /// <summary>
    /// A person's start, made again as long as it ends without a page and its own records say that the scheduler was late.
    /// Such a start says nothing about the task. Any other one is judged at once: one that crashed, and one that a
    /// background refused or answered without an address.
    /// </summary>
    private static async Task<PersonStartRun> PersonStartAsync(SuiteInstall install, string label)
    {
        var began = Stopwatch.GetTimestamp();

        for (var asked = 1; ; asked++)
        {
            var run = await OnePersonStartAsync(install, $"{label}-{asked.ToString(CultureInfo.InvariantCulture)}");

            // The two lines of a start that a background answered: the scheduler was late then, and started it.
            var answered = run.Records.Contains("gave no address for its page", StringComparison.Ordinal)
                || run.Records.Contains("The background refused to open a page", StringComparison.Ordinal);

            if (run is not { ExitCode: 1, Address: null } || answered || !InstalledTask.SaysTooLate(run.Records) || Stopwatch.GetElapsedTime(began) > TestDefaults.ProcessHang)
            {
                return run;
            }
        }
    }

    /// <summary>
    /// A person's start of the installed BrowserAI, on a desktop of the suite's own and with
    /// <c>--write-address</c>, so that nothing reaches the screen.
    /// </summary>
    private static async Task<PersonStartRun> OnePersonStartAsync(SuiteInstall install, string label)
    {
        var addressFile = Path.Combine(install.Logs, $"{label}-address.txt");

        using var desktop = PrivateDesktop.Create($"real-scheduler-{label}");
        using var job = JobObject.CreateKillOnClose();
        using var start = await desktop.LaunchAsync(
            job,
            install.App,
            [PageOpener.WriteAddressArgument, addressFile, Program.DataRootArgument, install.DataRoot],
            install.InstallRoot,
            ClientEnvironment());

        var created = ProcessIdentity.CreationTimeOf(start.Id);

        // Drained, because a pipe nobody reads can stop a child that writes to it.
        var drained = DrainAsync(start);
        var exited = await start.WaitForExitAsync(TestDefaults.ProcessHang);

        // The job and not a kill by pid: a start that hung goes with it, and the background it asked the
        // scheduler for is in the scheduler's job and stays.
        job.Dispose();
        await drained.WaitAsync(TestDefaults.ProcessHang);

        var address = File.Exists(addressFile) ? (await File.ReadAllTextAsync(addressFile)).Trim() : null;

        return new PersonStartRun(
            exited ? start.TryReadExitCode() : null,
            address is { Length: > 0 } ? address : null,
            await ProcessLogRecords.InAsync(new LocalAppDataPaths(install.DataRoot).LogDirectory, start.Id, created));
    }

    /// <summary>
    /// The environment a client gives the BrowserAI it starts: this process's, without the two variables
    /// only the installer's hooks may read.
    /// </summary>
    private static Dictionary<string, string> ClientEnvironment()
    {
        var environment = PublishedSlice.InheritedEnvironment();

        _ = environment.Remove(BrowserAiPaths.AppRootOverride);
        _ = environment.Remove(UpdateConfiguration.FeedVariable);

        return environment;
    }

    /// <summary>Calls a tool through a relay.</summary>
    /// <remarks>The arguments are copied, because a node has one parent and a test calls more than once with the same ones.</remarks>
    private static Task<JsonObject> CallAsync(RawStdioClient relay, string tool, JsonObject arguments) =>
        ToolCalls.CallAsync(relay, tool, arguments.DeepClone().AsObject());

    /// <summary>
    /// A call that the relay holds, made again as long as the relay did not find out in time why there is no background.
    /// The relay asks the scheduler for that, and a late scheduler says nothing about the task. Any other answer is
    /// judged at once.
    /// </summary>
    /// <returns>The answer, and how many late ones came before it.</returns>
    private static async Task<(JsonObject Answer, int Late)> HeldCallAsync(RawStdioClient relay, JsonObject arguments)
    {
        var began = Stopwatch.GetTimestamp();

        for (var late = 0; ; late++)
        {
            var answer = await CallAsync(relay, SessionToolSurface.List, arguments);
            var text = TextOf(answer);
            var notFoundOut = InstalledTask.SaysTooLate(text) || text == RelayErrors.NoReasonYet(SessionToolSurface.List, await NamedHoldAsync(text));

            if (!notFoundOut || Stopwatch.GetElapsedTime(began) > TestDefaults.ProcessHang)
            {
                return (answer, late);
            }
        }
    }

    /// <summary>Calls a tool and requires an answer that is not an error.</summary>
    private static Task<JsonObject> CallOkAsync(RawStdioClient relay, string tool, JsonObject arguments) =>
        ToolCalls.CallOkAsync(relay, tool, arguments.DeepClone().AsObject());

    /// <summary>The names of the tools in a <c>tools/list</c> result, in its order.</summary>
    private static string NamesIn(JsonObject list) =>
        string.Join(",", (list["tools"]?.AsArray() ?? []).Select(tool => (string?)tool?["name"] ?? "<unnamed>"));

    /// <summary>
    /// Copies the suite's Chromium and the two helpers beside it into a data root's browsers, with the
    /// completion markers last.
    /// </summary>
    /// <remarks>
    /// BrowserAI and Playwright take a browser as present from the markers alone, so a marker that arrives
    /// first would hand out a half-copied tree. Without the helpers the installed BrowserAI would start a
    /// real download.
    /// </remarks>
    private static async Task SeedTheProvisionedChromiumAsync(string dataRoot)
    {
        var markers = new List<(string From, string To)>();

        foreach (var source in BrowserAiPaths.SharedComponentDirectoriesIn(BrowserAiPaths.BrowsersDirectory).Prepend(BrowserAiPaths.ChromiumDirectory))
        {
            var target = Path.Combine(new LocalAppDataPaths(dataRoot).BrowsersDirectory, Path.GetFileName(source));

            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(target, Path.GetRelativePath(source, file));

                _ = Directory.CreateDirectory(Path.GetDirectoryName(to)!);

                if (string.Equals(Path.GetDirectoryName(file), source, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(file) is BrowsersManifest.InstallationCompleteMarker or "DEPENDENCIES_VALIDATED")
                {
                    markers.Add((file, to));
                    continue;
                }

                await TestFiles.CopyAsync(file, to);
            }
        }

        foreach (var (from, to) in markers)
        {
            await TestFiles.CopyAsync(from, to);
        }
    }

    /// <summary>Runs <c>schtasks.exe</c>, and gives its exit code and its two outputs joined.</summary>
    private static async Task<(int ExitCode, string Output)> SchedulerToolAsync(params string[] arguments)
    {
        // The launcher closes its input at once, so a question schtasks asks ends and does not wait.
        var run = await ChildRunner.RunAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"),
            arguments,
            Environment.CurrentDirectory,
            TestDefaults.ProcessHang);

        return run.ExitCode is { } exitCode
            ? (exitCode, run.StandardOutput + run.StandardError)
            : throw new TimeoutException($"schtasks did not exit within {TestDefaults.ProcessHang} and was terminated. It said: {run.StandardOutput}{run.StandardError}");
    }

    /// <summary>Where a test sets an install's own <c>Update.exe</c> aside while a stand-in runs at its path.</summary>
    private static string SetAsideUpdaterOf(string installRoot) =>
        Path.Combine(installRoot, Program.UpdaterFileName + ".suite-set-aside");

    /// <summary>
    /// Puts an install's own <c>Update.exe</c> back at its path, waiting out the moment Windows still holds
    /// the stand-in's image. Never throws, because it runs on the failure path too.
    /// </summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>Whether the path holds the install's own <c>Update.exe</c>, or never held anything else.</returns>
    private static async Task<bool> PutTheUpdaterBackAsync(string installRoot)
    {
        var aside = SetAsideUpdaterOf(installRoot);

        if (!File.Exists(aside))
        {
            return true;
        }

        var deadline = DateTime.UtcNow + TestDefaults.ProcessHang;

        while (true)
        {
            try
            {
                File.Move(aside, Path.Combine(installRoot, Program.UpdaterFileName), overwrite: true);
                return true;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow > deadline)
                {
                    return false;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }
    }

    /// <summary>
    /// The suite's pack, installed silently by its real <c>Setup.exe</c> into a scratch root under the
    /// profile, with everything it put on the PC taken back on the way out.
    /// </summary>
    /// <remarks>
    /// The installer is handed scratch folders for the AI apps' settings, the data root and the update feed.
    /// The install hook writes them into the task's action, so the background asks no feed on the network and
    /// writes nothing of the person's. The uninstall is handed the same, so that its hook stops the background
    /// of this data root and unregisters the scratch clients.
    /// </remarks>
    private sealed class SuiteInstall : IAsyncDisposable
    {
        private readonly ScratchDirectory _installRoot;
        private readonly ScratchDirectory? _dataRoot;
        private readonly ScratchDirectory _clientConfig;
        private readonly ScratchDirectory _logs;
        private readonly ScratchDirectory _feed;
        private InstalledPlace? _place;
        private IDisposable? _underWay;
        private int _disposed;

        private SuiteInstall(
            string? dataRoot,
            ScratchDirectory installRoot,
            ScratchDirectory? ownDataRoot,
            ScratchDirectory clientConfig,
            ScratchDirectory logs,
            ScratchDirectory feed)
        {
            _installRoot = installRoot;
            _dataRoot = ownDataRoot;
            _clientConfig = clientConfig;
            _logs = logs;
            _feed = feed;

            DataRoot = dataRoot ?? _dataRoot!.Path;
        }

        /// <summary>
        /// Makes the scratch folders of the apps' settings, and with them the whole of what this install's
        /// installer is handed.
        /// </summary>
        private async Task PrepareAsync()
        {
            _place = new InstalledPlace(InstallRoot, DataRoot, Feed, await ScratchHomes.CreateAsync(_clientConfig.Path));
            _underWay = ReleaseLayout.InstallingInto(InstallRoot);
        }

        /// <summary>Where it is, and what its installer is handed.</summary>
        public InstalledPlace Place => _place ?? throw new InvalidOperationException("This install was never prepared.");

        /// <summary>The install root.</summary>
        public string InstallRoot => _installRoot.Path;

        /// <summary>The data root the installer named.</summary>
        public string DataRoot { get; }

        /// <summary>The update feed the installer named, which is empty until a test packs something into it.</summary>
        public string Feed => _feed.Path;

        /// <summary>Where the setup log, the address files and the relays' working directory are.</summary>
        public string Logs => _logs.Path;

        /// <summary>The scratch folders of every AI app's settings.</summary>
        public ScratchHomes Homes => Place.Homes;

        /// <summary>The scratch Claude Code configuration.</summary>
        public string ClaudeConfig => Homes.ClaudeConfig;

        /// <summary>How <c>Setup.exe</c> exited.</summary>
        public int SetupExitCode { get; private set; } = -1;

        /// <summary>The SHA-256 of the install's own <c>Update.exe</c>, read after the install.</summary>
        public string UpdaterDigest { get; private set; } = string.Empty;

        /// <summary>The one executable, in <c>current\</c>.</summary>
        public string App => Place.App;

        /// <summary>The install's own updater.</summary>
        public string UpdateExe => Place.UpdateExe;

        /// <summary>The task the install hook registers.</summary>
        public string TaskName => Place.TaskName;

        /// <summary>The task's action, as the install hook writes it from the installer's settings.</summary>
        public string TaskAction => Place.TaskAction;

        /// <summary>The background's pipe, for this install and this data root.</summary>
        public string Pipe => Place.Pipe;

        /// <summary>The background's record.</summary>
        public string Record => Place.Record;

        /// <summary>Installs the suite's pack. The test asserts <see cref="SetupExitCode"/>.</summary>
        /// <param name="setup">The suite's installer.</param>
        /// <param name="label">A word for the scratch directories.</param>
        /// <param name="dataRoot">The data root to name, or <see langword="null"/> for a scratch one under the profile.</param>
        /// <returns>The install, whatever <c>Setup.exe</c> said.</returns>
        public static async Task<SuiteInstall> InstallAsync(string setup, string label, string? dataRoot = null)
        {
            var install = new SuiteInstall(
                dataRoot,
                await ScratchDirectory.CreateUnderProfileAsync(label),
                dataRoot is null ? await ScratchDirectory.CreateUnderProfileAsync($"{label}-data") : null,
                await ScratchDirectory.CreateAsync($"{label}-client"),
                await ScratchDirectory.CreateAsync($"{label}-logs"),
                await ScratchDirectory.CreateAsync($"{label}-feed"));

            try
            {
                await install.PrepareAsync();

                install.SetupExitCode = await RealInstallerTests.InstallAsync(setup, install.Place, Path.Combine(install.Logs, "setup.log"));

                if (File.Exists(install.UpdateExe))
                {
                    install.UpdaterDigest = await HashAsync(install.UpdateExe);
                }

                return install;
            }
            catch
            {
                await install.DisposeAsync();
                throw;
            }
        }

        /// <summary>A relay of this install in a job of its own, started the way its registration starts it.</summary>
        public async Task<RawStdioClient> StartRelayAsync() =>
            await RawStdioClient.StartAsync(App, [Program.McpArgument, Program.DataRootArgument, DataRoot], Logs, ClientEnvironment());

        /// <summary>Whether a background of this install runs.</summary>
        public Task<bool> BackgroundRunsAsync() => Place.BackgroundRunsAsync();

        /// <summary>What the background's record, the task and the newest process log say, for a failure message.</summary>
        public async Task<string> EvidenceAsync(int lines = 80)
        {
            var text = new StringBuilder();

            _ = text.Append(CultureInfo.InvariantCulture, $"{Environment.NewLine}--- the background's record, {Record} ---{Environment.NewLine}")
                .Append(File.Exists(Record) ? await TestFiles.ReadSharedAsync(Record) : "<none>")
                .Append(CultureInfo.InvariantCulture, $"{Environment.NewLine}--- the task, '{TaskName}' ---{Environment.NewLine}")
                .Append((await ScheduledTasks.StateOfAsync(TaskName)).State.ToString())
                .Append(CultureInfo.InvariantCulture, $"{Environment.NewLine}--- the last hook ---{Environment.NewLine}{Place.HowTheHookEnded}");

            if (Directory.Exists(Place.LogDirectory)
                && Directory.EnumerateFiles(Place.LogDirectory, "browserai-*.log").Order(StringComparer.Ordinal).LastOrDefault() is { } newest)
            {
                var all = (await TestFiles.ReadSharedAsync(newest)).Split('\n');

                _ = text.Append(CultureInfo.InvariantCulture, $"{Environment.NewLine}--- the last lines of {newest} ---{Environment.NewLine}")
                    .AppendJoin(Environment.NewLine, all.TakeLast(lines).Select(line => line.TrimEnd('\r')));
            }

            return text.ToString();
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is not 0)
            {
                return;
            }

            // Without a place no installer was started.
            if (_place is { } place)
            {
                try
                {
                    // Through its pipe and never through the task's End. With no background this answers at once.
                    _ = await BackgroundStop.AskAndWaitAsync(place.Pipe, place.Record, BackgroundStop.Bound);
                }
#pragma warning disable CA1031 // A cleanup on the failure path reports nothing and must replace no finding.
                catch (Exception)
#pragma warning restore CA1031
                {
                }

                await ReclaimAsync(place);
            }

            // Only now that its uninstall entry has gone.
            _underWay?.Dispose();
            _feed.Dispose();
            _logs.Dispose();
            _clientConfig.Dispose();
            _dataRoot?.Dispose();
            _installRoot.Dispose();
        }
    }

    /// <summary>
    /// A stand-in for an install's own <c>Update.exe</c>, running from its full path. The real one is put
    /// back when it goes.
    /// </summary>
    private sealed class StandInUpdater : IAsyncDisposable
    {
        private readonly string _installRoot;
        private readonly JobObject _job;
        private readonly LaunchedProcess _process;
        private int _disposed;

        private StandInUpdater(string installRoot, JobObject job, LaunchedProcess process)
        {
            _installRoot = installRoot;
            _job = job;
            _process = process;
        }

        /// <summary>Sets the install's own updater aside and starts a stand-in at its path.</summary>
        public static async Task<StandInUpdater> StartAsync(SuiteInstall install)
        {
            File.Move(install.UpdateExe, SetAsideUpdaterOf(install.InstallRoot));

            try
            {
                await TestFiles.CopyAsync(StandInSource, install.UpdateExe);

                var job = JobObject.CreateKillOnClose();

                try
                {
                    // /d: no AutoRun commands. /q: no echo. /k: stay, reading an input nothing writes to.
                    var process = await JobLauncher.Start(job, install.UpdateExe, ["/d", "/q", "/k"], install.InstallRoot, PublishedSlice.InheritedEnvironment());

                    return new StandInUpdater(install.InstallRoot, job, process);
                }
                catch
                {
                    job.Dispose();
                    throw;
                }
            }
            catch
            {
                _ = await PutTheUpdaterBackAsync(install.InstallRoot);
                throw;
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is not 0)
            {
                return;
            }

            // The stand-in ends with its job.
            _job.Dispose();
            _ = await _process.WaitForExitAsync(TestDefaults.ProcessHang);
            _process.Dispose();

            _ = await PutTheUpdaterBackAsync(_installRoot);
        }
    }
}
