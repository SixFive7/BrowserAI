// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What each place that runs RegisterAI gives it, and that every Velopack hook's longest path
/// ends before Velopack kills it. Velopack 1.2 kills <c>--veloapp-install</c> after 30 s,
/// <c>--veloapp-updated</c> after 15 s and <c>--veloapp-uninstall</c> after 60 s, and has no
/// option to change that. What the install hook gives when it has all its time is asserted by
/// <see cref="RegistrationTests.OneHookRegistersEveryClientAndTheRecordCarriesAnEntryForEach"/>.
/// </summary>
internal sealed class RegistrationBudgetTests
{
    /// <summary>
    /// The update hook starts no RegisterAI and writes no record, because a registration does not
    /// fit in its 15 s. The next start of the background registers instead.
    /// </summary>
    [Test]
    public async Task TheUpdateHookRunsNoRegistrationAndStillDoesItsLocalSteps()
    {
        using var install = await ScratchDirectory.CreateAsync("budget-update-hook");
        using var data = await ScratchDirectory.CreateAsync("budget-update-hook-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Update,
            "9.9.9",
            image,
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId);

        await Assert.That(tool.Calls).IsEmpty();
        await Assert.That(outcome.Registrations).IsEmpty();
        await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsFalse();
        await Assert.That(outcome.PathEntry).IsNotNull();
        await Assert.That(outcome.SignInTask).IsNotNull();
    }

    [Test]
    public async Task EveryStartsPassGivesRegisterAiItsOwnBudgetAndWritesTheRecord()
    {
        using var install = await ScratchDirectory.CreateAsync("budget-start");
        using var data = await ScratchDirectory.CreateAsync("budget-start-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        var outcome = await SettingsRegistration.FollowAsync(RegistrationIntent.Start, image, tool, data.Path, ScratchLogonTasks.AppId, "9.9.9", NullLogger.Instance);

        // One run and no status read before it: RegisterAI leaves what is right as it is.
        await Assert.That(string.Join(" ", tool.Calls.Select(call => call[0]))).IsEqualTo("register");

        var call = tool.Calls[0];

        await Assert.That(FakeRegisterAi.Option(call, "--harness")).IsNull();
        await Assert.That(FakeRegisterAi.Command(call)).IsEqualTo(InstalledLayout.ServerIn(install.Path));

        foreach (var each in tool.Calls)
        {
            await Assert.That(FakeRegisterAi.Option(each, "--timeout")).IsEqualTo(Seconds(ProcessBounds.RegisterAiTimeout)).Because(string.Join(' ', each));
        }

        foreach (var wait in tool.Waits)
        {
            await Assert.That(wait).IsEqualTo(ProcessBounds.RegisterAiBudget);
        }

        foreach (var pass in outcome.Clients)
        {
            await Assert.That(pass.Report.Status).IsEqualTo(RegistrationStatus.Registered).Because(pass.Report.Detail);
        }

        var written = await File.ReadAllTextAsync(RegistrationRecord.PathFor(data.Path));

        await Assert.That(written).Contains("\"intent\": \"Start\"");
        await Assert.That(written).Contains("\"browserAiVersion\": \"9.9.9\"");
    }

    [Test]
    public async Task TheInstallersLogSaysAnUpdatesRegistrationRunsAfterTheHook()
    {
        var lines = new List<string>();

        VelopackStartup.Mirror(new HookOutcome([], null), RegistrationIntent.Update, "9.9.9", (_, message, _) => lines.Add(message));

        await Assert.That(lines.Any(line => line.Contains("MCP registration (Update)", StringComparison.Ordinal)
                && line.Contains("start after this update", StringComparison.Ordinal)
                && line.Contains("follow BrowserAI's settings", StringComparison.Ordinal)))
            .IsTrue().Because(string.Join(Environment.NewLine, lines));
    }

    /// <summary>
    /// The uninstall hook gives RegisterAI what the background's stop left of Velopack's 60 s,
    /// never less than the least budget and never more than RegisterAI's own.
    /// </summary>
    /// <remarks>
    /// The hook is timed and the budget is asserted as a range: on a busy machine the hook itself
    /// can take so long that the run rightly gets a second less than RegisterAI's own.
    /// </remarks>
    [Test]
    public async Task TheUninstallHookGivesRegisterAiWhatTheStopLeft()
    {
        using var install = await ScratchDirectory.CreateAsync("budget-uninstall-hook");
        using var data = await ScratchDirectory.CreateAsync("budget-uninstall-hook-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var hook = Stopwatch.StartNew();

        _ = await HookRegistration.RunAsync(
            RegistrationIntent.Uninstall,
            "9.9.9",
            image,
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId);

        var least = RegistrationBudget.ForUninstallAfter(hook.Elapsed);
        var timeout = TimeSpan.FromSeconds(int.Parse(FakeRegisterAi.Option(tool.Calls.Single(), "--timeout")!, CultureInfo.InvariantCulture));

        await Assert.That(timeout).IsBetween(least.Timeout, ProcessBounds.RegisterAiTimeout);
        await Assert.That(tool.Waits.Single()).IsBetween(least.Wait, ProcessBounds.RegisterAiBudget);

        // Three points: a stop that took nothing, one that leaves exactly the install's wait, and one
        // that took its whole bound or more.
        await Assert.That(RegistrationBudget.ForUninstallAfter(TimeSpan.Zero)).IsEqualTo(RegistrationBudget.Unbounded);

        var leavesTheInstallsWait = ProcessBounds.VelopackUninstallHookLimit - ProcessBounds.ScheduledTasksCallBound - ProcessBounds.HookMargin - ProcessBounds.RegisterAiInstallBudget;

        await Assert.That(RegistrationBudget.ForUninstallAfter(leavesTheInstallsWait))
            .IsEqualTo(new RegistrationBudget(ProcessBounds.RegisterAiInstallBudget - (ProcessBounds.RegisterAiBudget - ProcessBounds.RegisterAiTimeout), ProcessBounds.RegisterAiInstallBudget));
        await Assert.That(RegistrationBudget.ForUninstallAfter(ProcessBounds.BackgroundStopBound)).IsEqualTo(RegistrationBudget.Uninstall);
        await Assert.That(RegistrationBudget.ForUninstallAfter(ProcessBounds.VelopackUninstallHookLimit)).IsEqualTo(RegistrationBudget.Uninstall);
    }

    /// <summary>
    /// The install hook gives RegisterAI what is left of its 30 s when the run starts, so that on a slow PC the run
    /// is cut short and not the hook. A hook that spent no more than one call to the Task Scheduler may take gives
    /// the whole budget, and none gives less than the least. The numbers are written out on purpose.
    /// </summary>
    /// <param name="spent">How many seconds the hook has run when it starts RegisterAI.</param>
    /// <param name="wait">How many seconds BrowserAI waits for the run.</param>
    /// <param name="timeout">What RegisterAI is given as <c>--timeout</c>.</param>
    [Test]
    [Arguments(0, 22, "20")]
    [Arguments(5, 22, "20")]
    [Arguments(6, 21, "19")]
    [Arguments(10, 17, "15")]
    [Arguments(20, 7, "5")]
    [Arguments(29, 7, "5")]
    public async Task TheInstallHookGivesRegisterAiWhatIsLeftOfItsTime(int spent, int wait, string timeout)
    {
        using var install = await ScratchDirectory.CreateAsync("budget-install-hook");
        using var data = await ScratchDirectory.CreateAsync("budget-install-hook-data");

        var tool = new FakeRegisterAi();

        _ = await HookRegistration.RunAsync(
            RegistrationIntent.Install,
            "9.9.9",
            await InstalledLayout.CreateAsync(install.Path),
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            elapsed: () => TimeSpan.FromSeconds(spent));

        await Assert.That(tool.Waits.Single()).IsEqualTo(TimeSpan.FromSeconds(wait));
        await Assert.That(FakeRegisterAi.Option(tool.Calls.Single(), "--timeout")).IsEqualTo(timeout);
    }

    /// <summary>
    /// The install hook asks what is left of its time once it has read the settings, because that read waits for a program
    /// that has the file open.
    /// </summary>
    [Test]
    public async Task TheInstallHookReadsTheSettingsBeforeItAsksWhatIsLeftOfItsTime()
    {
        using var install = await ScratchDirectory.CreateAsync("budget-after-read");
        using var data = await ScratchDirectory.CreateAsync("budget-after-read-data");

        var tool = new FakeRegisterAi();
        var tasks = new ScratchLogonTasks();
        var program = new List<FileStream>();
        var asked = 0;

        _ = await HookRegistration.RunAsync(
            RegistrationIntent.Install,
            "9.9.9",
            await InstalledLayout.CreateAsync(install.Path),
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            tasks,
            ScratchLogonTasks.AppId,
            elapsed: () =>
            {
                // After the sign-in task the hook asks how long that step took, how long the PATH took, and then what is left
                // for RegisterAI. From there to the next question a program has the settings, so a read that comes after it
                // finds them closed.
                if (!tasks.Registered.IsEmpty && ++asked is 3)
                {
                    program.Add(new FileStream(RegistrationSettingsFile.In(data.Path).Where, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0, FileOptions.Asynchronous));
                }
                else
                {
                    program.ForEach(static file => file.Dispose());
                }

                return TimeSpan.Zero;
            });

        await Assert.That(program).Count().IsEqualTo(1);
        await program[0].DisposeAsync();
        await Assert.That(tool.Verbs).Contains("register");
    }

    /// <summary>
    /// Velopack counts a hook's time from the start of its process, and on an overloaded PC seconds go by before the
    /// program's first line. The time of day tells how many; from there on the hook's own clock counts.
    /// </summary>
    [Test]
    public async Task AHookCountsItsTimeFromTheCreationOfItsProcess()
    {
        var clock = new ManualClock();
        var created = (clock.GetUtcNow() - TimeSpan.FromSeconds(7)).ToFileTime();

        var elapsed = HookSteps.SinceTheProcessWasMade(created, clock);

        await Assert.That(elapsed()).IsEqualTo(TimeSpan.FromSeconds(7));

        clock.Advance(TimeSpan.FromSeconds(2));
        clock.SetTheWallClock(TimeSpan.FromHours(1));

        await Assert.That(elapsed()).IsEqualTo(TimeSpan.FromSeconds(9));

        // A time of day that was put back since the process was made is no time that the hook gets on top.
        elapsed = HookSteps.SinceTheProcessWasMade((clock.GetUtcNow() + TimeSpan.FromMinutes(5)).ToFileTime(), clock);

        await Assert.That(elapsed()).IsEqualTo(TimeSpan.Zero);

        // And every hook of an installer is given that count. Read from the source, because such a hook writes the
        // tasks, the registry and the AI apps of the person who runs the tests.
        var hook = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI.Core", "Registration", "HookRegistration.cs"));

        await Assert.That(hook).Contains("elapsed: HookSteps.SinceTheProcessWasMade(ProcessLiveness.CreationTimeOfThisProcess(), TimeProvider.System));");
        await Assert.That(hook).Contains("RegistrationBudget.UninstallStopAfter(elapsed())");
    }

    /// <summary>
    /// The page's buttons and the status read give RegisterAI its own default budget, because
    /// nothing outside BrowserAI limits that wait. The values are written out on purpose: 30 s is
    /// the default of RegisterAI itself.
    /// </summary>
    [Test]
    public async Task ThePageAndTheStatusReadGiveRegisterAiItsOwnBudget()
    {
        using var install = await ScratchDirectory.CreateAsync("budget-page");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        // What the page's Register does.
        _ = await McpRegistrar.ApplyAsync([TestApps.ClaudeCode.Key], RegistrationIntent.Install, image, tool, NullLogger.Instance, replace: true);

        // What the status read does.
        _ = await RegistrationReader.ReadAsync(tool, install.Path, InstalledLayout.ServerIn(install.Path));

        var verbs = tool.Calls.Select(call => call[0]).ToList();

        await Assert.That(verbs).Contains("register");
        await Assert.That(verbs).Contains("status");
        await Assert.That(tool.Waits.Count).IsEqualTo(tool.Calls.Count);

        foreach (var call in tool.Calls)
        {
            await Assert.That(FakeRegisterAi.Option(call, "--timeout")).IsEqualTo("30").Because(string.Join(' ', call));
        }

        foreach (var wait in tool.Waits)
        {
            await Assert.That(wait).IsEqualTo(TimeSpan.FromSeconds(32));
        }
    }

    /// <summary>
    /// Every hook's longest path fits the limit Velopack kills it at, with each step at its bound
    /// and in the order the hook takes them.
    /// </summary>
    /// <remarks>
    /// The margin covers what is not counted here: the PATH entry, the record, the toast activator
    /// and the folder links' scheme, which are writes of milliseconds, and the end of the process. Its start
    /// is in what a hook has spent (<see cref="AHookCountsItsTimeFromTheCreationOfItsProcess"/>), and so is the first thing it
    /// does: it reads the copy of the sign-in task beside the install, and waits for a program that has that open. The
    /// uninstall's question about the data root is left out because it comes last and may wait for a person.
    /// </remarks>
    [Test]
    public async Task EveryHooksLongestPathFitsVelopacksLimitWithTheMargin()
    {
        var read = SessionTimes.TextRecordPatience;
        var margin = ProcessBounds.HookMargin;

        // An install and an update write that copy too, once the task itself is registered.
        var task = ProcessBounds.ScheduledTasksCallBound;
        var taskAndCopy = task + ProcessBounds.SavedTaskPatience;

        await Assert.That(RegistrationBudget.Install.Wait + task + margin).IsLessThanOrEqualTo(ProcessBounds.VelopackInstallHookLimit);
        await Assert.That(read + taskAndCopy + margin).IsLessThanOrEqualTo(ProcessBounds.VelopackUpdateHookLimit);

        // The update's wait for another pass, whatever the hook has spent before it.
        for (var spent = TimeSpan.Zero; spent + taskAndCopy + margin <= ProcessBounds.VelopackUpdateHookLimit; spent += TimeSpan.FromSeconds(1))
        {
            await Assert.That(spent + RegistrationBudget.UpdatePassWaitAfter(spent) + taskAndCopy + margin)
                .IsLessThanOrEqualTo(ProcessBounds.VelopackUpdateHookLimit)
                .Because(string.Create(CultureInfo.InvariantCulture, $"an update hook that took {spent.TotalSeconds:F0} s before the wait"));
        }

        await Assert.That(RegistrationBudget.UpdatePassWaitAfter(read)).IsGreaterThan(TimeSpan.Zero);
        await Assert.That(RegistrationBudget.UpdatePassWaitAfter(ProcessBounds.VelopackUpdateHookLimit)).IsEqualTo(TimeSpan.Zero);

        // The install's wait for another pass leaves room for the task, for a program that has the settings open and for the
        // least that a run is given.
        for (var spent = TimeSpan.Zero; spent + taskAndCopy + read + RegistrationBudget.Uninstall.Wait + margin <= ProcessBounds.VelopackInstallHookLimit; spent += TimeSpan.FromSeconds(1))
        {
            var before = spent + RegistrationBudget.InstallPassWaitAfter(spent) + taskAndCopy + read;

            await Assert.That(before + RegistrationBudget.ForInstallAfter(before).Wait + margin)
                .IsLessThanOrEqualTo(ProcessBounds.VelopackInstallHookLimit)
                .Because(string.Create(CultureInfo.InvariantCulture, $"an install hook that took {spent.TotalSeconds:F0} s before the wait for another pass"));
        }

        await Assert.That(RegistrationBudget.InstallPassWaitAfter(read)).IsGreaterThan(TimeSpan.Zero);
        await Assert.That(RegistrationBudget.InstallPassWaitAfter(ProcessBounds.VelopackInstallHookLimit)).IsEqualTo(TimeSpan.Zero);

        // What the install has spent before the run comes out of the run's budget, never on top of it.
        for (var spent = TimeSpan.Zero; spent + RegistrationBudget.Uninstall.Wait + margin <= ProcessBounds.VelopackInstallHookLimit; spent += TimeSpan.FromSeconds(1))
        {
            await Assert.That(spent + RegistrationBudget.ForInstallAfter(spent).Wait + margin)
                .IsLessThanOrEqualTo(ProcessBounds.VelopackInstallHookLimit)
                .Because(string.Create(CultureInfo.InvariantCulture, $"an install hook that took {spent.TotalSeconds:F0} s before the run"));
            await Assert.That(RegistrationBudget.ForInstallAfter(spent).Wait).IsGreaterThanOrEqualTo(RegistrationBudget.Uninstall.Wait);
        }

        // Settings that a program has open are waited for in what is left then, and are tried once when that is nothing.
        await Assert.That(RegistrationBudget.InstallFilePatienceAfter(TimeSpan.Zero)).IsEqualTo(ProcessBounds.VelopackInstallHookLimit - margin);
        await Assert.That(RegistrationBudget.InstallFilePatienceAfter(ProcessBounds.VelopackInstallHookLimit)).IsEqualTo(TimeSpan.Zero);

        // A task that takes its whole bound costs the run nothing.
        await Assert.That(RegistrationBudget.ForInstallAfter(TimeSpan.Zero)).IsEqualTo(RegistrationBudget.Install);
        await Assert.That(RegistrationBudget.ForInstallAfter(task)).IsEqualTo(RegistrationBudget.Install);

        // The uninstall's stop of the background, after a hook that began late too.
        for (var spent = TimeSpan.Zero; spent <= read; spent += TimeSpan.FromSeconds(1))
        {
            var stopped = spent + RegistrationBudget.UninstallStopAfter(spent);

            await Assert.That(stopped + RegistrationBudget.ForUninstallAfter(stopped).Wait + task + margin)
                .IsLessThanOrEqualTo(ProcessBounds.VelopackUninstallHookLimit)
                .Because(string.Create(CultureInfo.InvariantCulture, $"an uninstall hook that took {spent.TotalSeconds:F0} s before the stop"));
        }

        await Assert.That(RegistrationBudget.UninstallStopAfter(TimeSpan.Zero)).IsEqualTo(ProcessBounds.BackgroundStopBound);
        await Assert.That(RegistrationBudget.UninstallStopAfter(ProcessBounds.VelopackUninstallHookLimit)).IsEqualTo(margin);

        for (var stop = TimeSpan.Zero; stop <= ProcessBounds.BackgroundStopBound; stop += TimeSpan.FromSeconds(1))
        {
            await Assert.That(stop + RegistrationBudget.ForUninstallAfter(stop).Wait + task + margin)
                .IsLessThanOrEqualTo(ProcessBounds.VelopackUninstallHookLimit)
                .Because(string.Create(CultureInfo.InvariantCulture, $"a stop of {stop.TotalSeconds:F0} s"));

            var wait = RegistrationBudget.UninstallPassWaitAfter(stop);

            await Assert.That(stop + wait + RegistrationBudget.ForUninstallAfter(stop + wait).Wait + task + margin)
                .IsLessThanOrEqualTo(ProcessBounds.VelopackUninstallHookLimit)
                .Because(string.Create(CultureInfo.InvariantCulture, $"a stop of {stop.TotalSeconds:F0} s and the longest wait for another pass after it"));
        }

        // An uninstall whose background was not running outlasts any run of a background's.
        await Assert.That(RegistrationBudget.UninstallPassWaitAfter(TimeSpan.Zero)).IsGreaterThan(RegistrationBudget.Unbounded.Wait);

        // RegisterAI is always told to answer before BrowserAI stops waiting for it.
        foreach (var budget in new[] { RegistrationBudget.Unbounded, RegistrationBudget.Install, RegistrationBudget.Uninstall, RegistrationBudget.ForUninstallAfter(ProcessBounds.BackgroundStopBound / 2), RegistrationBudget.ForInstallAfter(ProcessBounds.VelopackInstallHookLimit / 3) })
        {
            await Assert.That(budget.Timeout).IsLessThan(budget.Wait).Because(budget.ToString());
        }
    }

    /// <summary>
    /// What Windows takes to start RegisterAI comes out of the run's budget: on a busy PC that is seconds, and Velopack ends
    /// the hook at the same moment whatever took so long.
    /// </summary>
    /// <param name="starting">How many seconds the start took, of a budget of 22.</param>
    /// <param name="left">How many seconds BrowserAI waits for the run after it.</param>
    [Test]
    [Arguments(0, 22)]
    [Arguments(19, 3)]
    [Arguments(25, 0)]
    public async Task WhatTheStartOfRegisterAiTakesIsNotThereForItsRun(int starting, int left)
    {
        var clock = new ManualClock();
        var waits = new List<TimeSpan>();

        var run = await StandInOn(clock, whenStarted: () => clock.Advance(TimeSpan.FromSeconds(starting)), whenEnded: waits.Add)
            .RunAsync(["say", "registered"], RegistrationBudget.Install.Wait);

        await Assert.That(run.Failure).IsNull();
        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(waits).IsEquivalentTo([TimeSpan.FromSeconds(left)])
            .Because("a hook that waits longer than that is ended by Velopack before its last steps");
    }

    /// <summary>
    /// The drain of RegisterAI's output is as long as what is left of the run's budget, and never longer
    /// than its own bound.
    /// </summary>
    [Test]
    public async Task TheDrainIsWhatIsLeftOfTheBudgetAndNeverMoreThanItsOwnBound()
    {
        var drain = ProcessBounds.RegisterAiOutputDrain;
        var budget = ProcessBounds.RegisterAiBudget;

        await Assert.That(RegisterAiTool.DrainFor(budget, TimeSpan.Zero)).IsEqualTo(drain);
        await Assert.That(RegisterAiTool.DrainFor(budget, budget - (drain / 2))).IsEqualTo(drain / 2);
        await Assert.That(RegisterAiTool.DrainFor(budget, budget)).IsEqualTo(TimeSpan.Zero);
        await Assert.That(RegisterAiTool.DrainFor(budget, budget + drain)).IsEqualTo(TimeSpan.Zero);
    }

    /// <summary>
    /// A run whose output is still held open after its exit ends when what is left of its budget is over,
    /// and not after the full drain on top of it.
    /// </summary>
    /// <param name="drainsLeft">How many times the drain's own bound was left of the budget when the run exited.</param>
    /// <remarks>
    /// The budget is counted on a clock the test moves, from the moment the run may start, so nothing here
    /// depends on how fast a process starts. The clock is moved to the run's exit once the run has ended, before
    /// anything reads it again.
    /// </remarks>
    [Test]
    [Arguments(2.0)]
    [Arguments(0.5)]
    [Arguments(0.0)]
    public async Task TheDrainTakesWhatIsLeftOfTheRunsBudget(double drainsLeft)
    {
        var drain = ProcessBounds.RegisterAiOutputDrain;
        var budget = TestDefaults.ProcessHang;
        var expected = drain * Math.Min(drainsLeft, 1);
        var clock = new ManualClock();

        using var scratch = await ScratchDirectory.CreateAsync("budget-drain");
        await using var holder = await OutputHolder.InAsync(scratch.Path, """{"tool":"registerai","schema":1,"verb":"status","exitCode":0,"error":null,"results":[]}""");

        var running = StandInOn(clock, whenEnded: _ => clock.Advance(budget - (drain * drainsLeft))).RunAsync(holder.Arguments, budget);

        // The one timer on this clock is the drain's. A drain with no time left makes none and ends the run.
        await WaitUntilAsync(() => clock.UntilTheNewestTimerFires() is not null || running.IsCompleted, "the run neither ended nor began its drain");
        await Assert.That(clock.UntilTheNewestTimerFires() ?? TimeSpan.Zero).IsEqualTo(expected).Because("what is left of the budget is all the drain may take");

        if (expected > TimeSpan.Zero)
        {
            clock.AdvanceTicks(expected.Ticks - ManualClock.OneTick);
            await Assert.That(running.IsCompleted).IsFalse().Because("the output is held open and the drain is not over");

            clock.AdvanceTicks(ManualClock.OneTick);
        }

        var run = await running.WaitAsync(TestDefaults.ProcessHang);

        // The probe really ran, and what it left behind still holds the output, so the clock ended the run.
        await Assert.That(run.Failure).IsNull();
        await Assert.That(run.TimedOut).IsFalse();
        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(await holder.HoldsAsync()).IsTrue();
    }

    /// <summary>
    /// A program that stands in for RegisterAI, its budget counted on a clock of the test. It gets all the time it needs to
    /// end, whatever the budget says.
    /// </summary>
    /// <param name="clock">The clock.</param>
    /// <param name="whenStarted">Happens once Windows has started the program.</param>
    /// <param name="whenEnded">Happens once the program has ended, handed how long BrowserAI would have waited for that.</param>
    private static RegisterAiTool StandInOn(ManualClock clock, Action? whenStarted = null, Action<TimeSpan>? whenEnded = null) =>
        new RegisterAiTool(OutputHolder.Program)
        {
            Clock = clock,
            BeforeListed = () =>
            {
                whenStarted?.Invoke();
                return Task.CompletedTask;
            },
            WaitForTheEnd = async (process, wait) =>
            {
                var ended = await process.WaitForExitAsync(TestDefaults.ProcessHang);

                whenEnded?.Invoke(wait);
                return ended;
            },
        };

    /// <summary>A duration as RegisterAI's <c>--timeout</c> spells it.</summary>
    private static string Seconds(TimeSpan duration) => duration.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);
}
