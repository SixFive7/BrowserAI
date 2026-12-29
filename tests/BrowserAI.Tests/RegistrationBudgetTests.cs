// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What each place that runs RegisterAI gives it, and that every Velopack hook's longest path
/// ends before Velopack kills it. Velopack 1.2 kills <c>--veloapp-install</c> after 30 s,
/// <c>--veloapp-updated</c> after 15 s and <c>--veloapp-uninstall</c> after 60 s, and has no
/// option to change that.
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

    [Test]
    public async Task TheInstallHookGivesRegisterAiTheInstallsBudget()
    {
        using var install = await ScratchDirectory.CreateAsync("budget-install-hook");
        using var data = await ScratchDirectory.CreateAsync("budget-install-hook-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        _ = await HookRegistration.RunAsync(
            RegistrationIntent.Install,
            "9.9.9",
            image,
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId);

        await Assert.That(FakeRegisterAi.Option(tool.Calls.Single(), "--timeout")).IsEqualTo(Seconds(ProcessBounds.RegisterAiInstallTimeout));
        await Assert.That(tool.Waits.Single()).IsEqualTo(ProcessBounds.RegisterAiInstallBudget);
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
    /// and the folder links' scheme, which are writes of milliseconds, and the start and end of the
    /// process. The uninstall's question about the data root is left out because it comes last and
    /// may wait for a person.
    /// </remarks>
    [Test]
    public async Task EveryHooksLongestPathFitsVelopacksLimitWithTheMargin()
    {
        var task = ProcessBounds.ScheduledTasksCallBound;
        var margin = ProcessBounds.HookMargin;

        await Assert.That(RegistrationBudget.Install.Wait + task + margin).IsLessThanOrEqualTo(ProcessBounds.VelopackInstallHookLimit);
        await Assert.That(task + margin).IsLessThanOrEqualTo(ProcessBounds.VelopackUpdateHookLimit);

        // The update's wait for another pass, whatever the hook has spent before it.
        for (var spent = TimeSpan.Zero; spent + task + margin <= ProcessBounds.VelopackUpdateHookLimit; spent += TimeSpan.FromSeconds(1))
        {
            await Assert.That(spent + RegistrationBudget.UpdatePassWaitAfter(spent) + task + margin)
                .IsLessThanOrEqualTo(ProcessBounds.VelopackUpdateHookLimit)
                .Because(string.Create(CultureInfo.InvariantCulture, $"an update hook that took {spent.TotalSeconds:F0} s before the wait"));
        }

        await Assert.That(RegistrationBudget.UpdatePassWaitAfter(TimeSpan.Zero)).IsGreaterThan(TimeSpan.Zero);
        await Assert.That(RegistrationBudget.UpdatePassWaitAfter(ProcessBounds.VelopackUpdateHookLimit)).IsEqualTo(TimeSpan.Zero);

        // A wait for another pass comes out of the run's budget, never on top of it.
        for (var waited = TimeSpan.Zero; waited <= RegistrationBudget.InstallPassWait; waited += TimeSpan.FromSeconds(1))
        {
            await Assert.That(waited + RegistrationBudget.ForInstallAfter(waited).Wait + task + margin)
                .IsLessThanOrEqualTo(ProcessBounds.VelopackInstallHookLimit)
                .Because(string.Create(CultureInfo.InvariantCulture, $"a wait of {waited.TotalSeconds:F0} s"));
            await Assert.That(RegistrationBudget.ForInstallAfter(waited).Wait).IsGreaterThanOrEqualTo(RegistrationBudget.Uninstall.Wait);
        }

        await Assert.That(RegistrationBudget.ForInstallAfter(TimeSpan.Zero)).IsEqualTo(RegistrationBudget.Install);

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
        foreach (var budget in new[] { RegistrationBudget.Unbounded, RegistrationBudget.Install, RegistrationBudget.Uninstall, RegistrationBudget.ForUninstallAfter(ProcessBounds.BackgroundStopBound / 2), RegistrationBudget.ForInstallAfter(RegistrationBudget.InstallPassWait / 2) })
        {
            await Assert.That(budget.Timeout).IsLessThan(budget.Wait).Because(budget.ToString());
        }
    }

    /// <summary>
    /// The drain of RegisterAI's output after a run takes what is left of the run's budget, never
    /// the full drain on top of it.
    /// </summary>
    /// <remarks>
    /// The probe's <c>registerai-lingering</c> shape writes a document, starts a copy of itself that
    /// holds the output open for twice the drain, and exits. The test runs beside nothing, because a
    /// run of this process waits for the start of another before its own budget begins, and the
    /// stopwatch here would count that wait.
    /// </remarks>
    [Test]
    [NotInParallel]
    public async Task TheDrainTakesWhatIsLeftOfTheRunsBudget()
    {
        var drain = ProcessBounds.RegisterAiOutputDrain;
        var budget = ProcessBounds.RegisterAiBudget;

        await Assert.That(RegisterAiTool.DrainFor(budget, TimeSpan.Zero)).IsEqualTo(drain);
        await Assert.That(RegisterAiTool.DrainFor(budget, budget - (drain / 2))).IsEqualTo(drain / 2);
        await Assert.That(RegisterAiTool.DrainFor(budget, budget)).IsEqualTo(TimeSpan.Zero);
        await Assert.That(RegisterAiTool.DrainFor(budget, budget + drain)).IsEqualTo(TimeSpan.Zero);

        using var scratch = await ScratchDirectory.CreateAsync("budget-drain");

        var documentPath = Path.Combine(scratch.Path, "document.json");
        await File.WriteAllTextAsync(documentPath, """{"tool":"registerai","schema":1,"verb":"status","exitCode":0,"error":null,"results":[]}""");

        var probe = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");
        var hold = (drain * 2).TotalSeconds.ToString(CultureInfo.InvariantCulture);
        var clock = Stopwatch.StartNew();

        _ = await new RegisterAiTool(probe).RunAsync(["registerai-lingering", documentPath, hold], drain / 2);

        clock.Stop();

        await Assert.That(clock.Elapsed).IsLessThan(drain).Because("a run given half the drain as its budget took the whole drain after it");
    }

    /// <summary>A duration as RegisterAI's <c>--timeout</c> spells it.</summary>
    private static string Seconds(TimeSpan duration) => duration.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);
}
