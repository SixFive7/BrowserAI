// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// Every start of the background makes each app's entry what BrowserAI's settings say, with one
/// <c>register</c> that names no app. A switch that a person sets on the page is followed the same way, one
/// pass at a time. An app that is switched off is left out, and an <c>unregister</c> after it takes out what
/// that app still has of ours.
/// </summary>
/// <remarks>
/// Everything runs over <see cref="FakeRegisterAi"/>, which decides an approval the way RegisterAI 1.0.0
/// does, in a scratch install, so no app and no RegisterAI is started.
/// </remarks>
internal sealed class SettingsRegistrationTests
{
    private const string Version = "9.9.9";

    /// <summary>
    /// RegisterAI's own default approves the tools where it can, so a switch that was never used sends no
    /// approval option. An app that nobody here has heard of is set up too.
    /// </summary>
    [Test]
    public async Task AFreshStartSetsUpEveryAppInOneRunThatNamesNoneAndLeavesTheApprovalToRegisterAisDefault()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-fresh");
        using var data = await ScratchDirectory.CreateAsync("follow-fresh-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Knows.Add(TestApps.UnheardApp);

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(outcome.Wrote).IsTrue();

        // The whole command line, so that nothing else is in it.
        await Assert.That(string.Join(" | ", tool.Calls.Single()))
            .IsEqualTo($"register | --name | browserai | --owned-root | {install.Path} | --timeout | 30 | -- | {server} | {ScratchLogonTasks.RelayArguments}");

        foreach (var app in TestApps.All.Append(TestApps.Unheard))
        {
            await Assert.That(tool.UserEntry(app.Key)).IsEqualTo(server).Because(app.DisplayName);
            await Assert.That(outcome.For(app.Key)!.DisplayName).IsEqualTo(app.DisplayName);
        }

        await Assert.That(tool.Approvals.GetValueOrDefault("codex")).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Approve);

        var written = await File.ReadAllTextAsync(RegistrationRecord.PathFor(data.Path));

        await Assert.That(written).Contains("\"intent\": \"Start\"");
        await Assert.That(written.Split("\"toolApproval\": \"approve\"").Length - 1).IsEqualTo(4);
    }

    /// <summary>RegisterAI writes only what differs, so the register is the look as well.</summary>
    [Test]
    public async Task AStartThatFindsEveryEntryAsTheSettingsSayWritesNothing()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-in-step");
        using var data = await ScratchDirectory.CreateAsync("follow-in-step-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi { Missing = { "deepseek-harness" } };

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        var record = RegistrationRecord.PathFor(data.Path);
        var bytes = await File.ReadAllBytesAsync(record);
        var writtenAt = File.GetLastWriteTimeUtc(record);
        var calls = tool.Calls.Count;

        using var log = new CapturingLoggerProvider();

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

        await Assert.That(outcome.Wrote).IsFalse();
        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("register");
        await Assert.That(string.Join(Environment.NewLine, log.Records.Select(entry => entry.Message))).IsEqualTo(InStepLine);
        await Assert.That(Convert.ToHexString(await File.ReadAllBytesAsync(record))).IsEqualTo(Convert.ToHexString(bytes));
        await Assert.That(File.GetLastWriteTimeUtc(record)).IsEqualTo(writtenAt);
        await Assert.That(File.Exists(RegistrationSettingsFile.In(data.Path).Where)).IsFalse();
        await Assert.That(outcome.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
        await Assert.That(outcome.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
        await Assert.That(outcome.For("deepseek-harness")!.Report.Status).IsEqualTo(RegistrationStatus.ClientNotFound);
    }

    /// <summary>No app at all is no problem: one warning in the log, and nothing is written.</summary>
    [Test]
    public async Task AStartThatFindsNoAppAtAllSaysSoInTheLogAndWritesNothing()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-no-app");
        using var data = await ScratchDirectory.CreateAsync("follow-no-app-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi { Missing = { "claude-code", "codex", "deepseek-harness" } };

        using var log = new CapturingLoggerProvider();

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

        await Assert.That(outcome.Wrote).IsFalse();
        await Assert.That(outcome.Problem).IsNull();
        await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsFalse();
        await Assert.That(log.Records.Single().Level).IsEqualTo(LogLevel.Warning);
        await Assert.That(log.Logged("None of the AI apps RegisterAI knows was found (Start)")).IsTrue();
    }

    /// <summary>
    /// RegisterAI 1.0.0 keeps an entry whose program is gone and ends with exit code 0, so the exit code and the
    /// action alone do not show it.
    /// </summary>
    [Test]
    public async Task AnEntryWhoseProgramIsGoneIsSaidAtTheStart()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-gone");
        using var data = await ScratchDirectory.CreateAsync("follow-gone-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi { ProgramIsGone = { "codex" } };

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
        File.Delete(RegistrationRecord.PathFor(data.Path));

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(outcome.Wrote).IsTrue();
        await Assert.That(outcome.For("codex")!.Report.Error).Contains($"There is no program at '{InstalledLayout.ServerIn(install.Path)}'");
        await Assert.That(outcome.For("codex")!.Report.IsWhatWasAskedFor).IsFalse();
        await Assert.That(outcome.For("claude-code")!.Report.IsWhatWasAskedFor).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(RegistrationRecord.PathFor(data.Path))).Contains("There is no program at");
    }

    /// <summary>
    /// RegisterAI 1.0.0 reads an ask rule for BrowserAI alone in Claude Code as <c>ask</c>, and takes it out
    /// under <c>approve</c>.
    /// </summary>
    [Test]
    public async Task TheApprovalSwitchedOnReplacesAStricterWordAndNeverUsedLeavesAPersonsWord()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-approve");
        using var data = await ScratchDirectory.CreateAsync("follow-approve-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));

        tool.Approvals["codex"] = "prompt";
        tool.Claude.AsksForBrowserAi = true;

        // Never used: a person's own word stays, and nothing is written.
        var left = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(left.Wrote).IsFalse();
        await Assert.That(FakeRegisterAi.Option(tool.Calls.Single(), ApprovalWords.Option)).IsNull();
        await Assert.That(tool.Approvals["codex"]).IsEqualTo("prompt");
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Ask);

        // Switched on: the word is replaced in both.
        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults with { ToolsWithoutAsking = ToolsWithoutAsking.On });

        var followed = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("register register");

        var register = tool.Calls[^1];

        await Assert.That(FakeRegisterAi.Named(register)).IsEmpty();
        await Assert.That(FakeRegisterAi.Option(register, ApprovalWords.Option)).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(register).DoesNotContain("--replace");
        await Assert.That(tool.Approvals["codex"]).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(followed.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Updated);
        await Assert.That(followed.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.Updated);
    }

    /// <summary>
    /// Codex is switched off, so every register leaves an app out and still has to carry the approval option.
    /// The update hook sets nothing up; the first start after it does.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheSwitchReachesClaudeCodeAtAnInstallALaunchAndTheFirstStartAfterAnUpdate(bool on)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-claude-approval");
        using var data = await ScratchDirectory.CreateAsync("follow-claude-approval-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var word = on ? ApprovalWords.Approve : ApprovalWords.Unset;
        var reads = on ? ApprovalWords.Approve : ApprovalWords.None;

        await RegistrationSettingsFile.In(data.Path).WriteAsync(
            RegistrationSettings.Defaults.With("codex", on: false) with { ToTakeOut = [], ToolsWithoutAsking = on ? ToolsWithoutAsking.On : ToolsWithoutAsking.Off });

        // Each occasion meets settings that say the other thing.
        tool.Claude.Allows = !on;

        _ = await HookAsync(RegistrationIntent.Install, image, tool, data.Path);
        await registeredWithAsync("the install");

        tool.Claude.Allows = !on;

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
        await registeredWithAsync("a launch");

        tool.Claude.Allows = !on;

        var before = tool.Calls.Count;

        _ = await HookAsync(RegistrationIntent.Update, image, tool, data.Path);
        await Assert.That(tool.Calls.Count).IsEqualTo(before);

        _ = await SettingsRegistration.FollowAsync(RegistrationIntent.Start, image, tool, data.Path, ScratchLogonTasks.AppId, "9.9.10", NullLogger.Instance);
        await registeredWithAsync("the first start after an update");

        async Task registeredWithAsync(string occasion)
        {
            var register = tool.Calls[^1];

            await Assert.That(register[0]).IsEqualTo("register").Because(occasion);
            await Assert.That(FakeRegisterAi.Named(register)).IsEmpty().Because(occasion);
            await Assert.That(FakeRegisterAi.LeftOutOf(register)).IsEqualTo("codex").Because(occasion);
            await Assert.That(FakeRegisterAi.Option(register, ApprovalWords.Option)).IsEqualTo(word).Because(occasion);
            await Assert.That(tool.Claude.Word).IsEqualTo(reads).Because(occasion);
        }
    }

    [Test]
    public async Task TheApprovalSwitchedOffIsTakenAwayAndTheNextStartDoesNotBringItBack()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-unset");
        using var data = await ScratchDirectory.CreateAsync("follow-unset-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
        await Assert.That(tool.Approvals.GetValueOrDefault("codex")).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Approve);

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults with { ToolsWithoutAsking = ToolsWithoutAsking.Off });

        var calls = tool.Calls.Count;
        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        var register = tool.Calls.Skip(calls).Single();

        await Assert.That(register[0]).IsEqualTo("register");
        await Assert.That(FakeRegisterAi.Option(register, ApprovalWords.Option)).IsEqualTo(ApprovalWords.Unset);
        await Assert.That(FakeRegisterAi.Named(register)).IsEmpty();
        await Assert.That(tool.Approvals.ContainsKey("codex")).IsFalse();
        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(off.For("codex")!.Report.ToolApproval).IsEqualTo(ApprovalWords.None);
        await Assert.That(off.For("claude-code")!.Report.ToolApproval).IsEqualTo(ApprovalWords.None);

        // An app with no setting for it runs the tools without asking all the same, and says so. That is no
        // problem of its own.
        var none = off.For("deepseek-harness")!.Report;

        await Assert.That(none.ToolApproval).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(none.IsWhatWasAskedFor).IsTrue();
        await Assert.That(none.AdviceToShow.Single().Text).Contains("has no setting per server for that");

        calls = tool.Calls.Count;

        var next = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(next.Wrote).IsFalse();
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("register");
        await Assert.That(tool.Approvals.ContainsKey("codex")).IsFalse();
        await Assert.That(tool.Claude.Allows).IsFalse();
    }

    /// <summary>
    /// RegisterAI 1.0.0 names the one rule that wins and never a rule behind it, so <c>deny</c> or <c>ask</c>
    /// does not show that BrowserAI's own rule is gone.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheSwitchTurnedOffTakesBrowserAisRuleOutBehindARuleOfThePersons(bool denied)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-hidden-rule");
        using var data = await ScratchDirectory.CreateAsync("follow-hidden-rule-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Register("claude-code", server);
        tool.Register("codex", server);
        tool.Register("deepseek-harness", server);
        tool.Claude.Allows = true;
        tool.Claude.Denies = denied;
        tool.Claude.AsksForEveryServer = !denied;

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults with { ToolsWithoutAsking = ToolsWithoutAsking.Off });

        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("register");
        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(off.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.Updated);
        await Assert.That(off.For("claude-code")!.Report.ToolApproval).IsEqualTo(denied ? ApprovalWords.Deny : ApprovalWords.Ask);

        var next = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(next.Wrote).IsFalse();
    }

    /// <summary>
    /// The entry is right and the approval is not, so the pass is not done, and it says why in RegisterAI's words.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ASettingsFileOfClaudeCodesThatCouldNotBeUsedIsAskedForAgainAtEveryStart(bool readable)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-claude-file");
        using var data = await ScratchDirectory.CreateAsync("follow-claude-file-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));
        var why = readable
            ? "Claude Code's approval of this server's tools was not written: another program held the file for 2 s. The server's entry is not affected by that."
            : "RegisterAI cannot tell how Claude Code approves this server's tools, and wrote nothing: it is not strict JSON. The server's entry is not affected by that.";

        tool.Approvals["codex"] = ApprovalWords.Approve;

        if (readable)
        {
            tool.Claude.WriteProblem = "another program held the file for 2 s";
        }
        else
        {
            tool.Claude.Unreadable = "it is not strict JSON";
        }

        for (var start = 1; start <= 2; start++)
        {
            using var log = new CapturingLoggerProvider();

            var calls = tool.Calls.Count;
            var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));
            var report = outcome.For("claude-code")!.Report;

            await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("register").Because($"start {start}");
            await Assert.That(outcome.Wrote).IsTrue().Because($"start {start}");
            await Assert.That(report.IsWhatWasAskedFor).IsFalse();
            await Assert.That(report.Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
            await Assert.That(report.ToolApproval).IsEqualTo(readable ? ApprovalWords.None : null);
            await Assert.That(report.Error).IsEqualTo(why);

            // Once, and not again as the advice that says the same.
            await Assert.That(report.Detail.Split(why).Length - 1).IsEqualTo(1);
            await Assert.That((await File.ReadAllTextAsync(RegistrationRecord.PathFor(data.Path))).Replace("\\u0027", "'", StringComparison.Ordinal)).Contains(why);
            await Assert.That(log.Logged($"BrowserAI's entry in Claude Code was handled, and not all of it is as asked: {why}")).IsTrue();
        }

        // The file can be used again: the next start sets the approval, and the one after it changes nothing.
        (tool.Claude.WriteProblem, tool.Claude.Unreadable) = (null, null);

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Approve);

        await Assert.That((await FollowAsync(RegistrationIntent.Start, image, tool, data.Path)).Wrote).IsFalse();
    }

    /// <summary>
    /// While the rule stays, Claude Code runs the tools of any server named browserai without asking. So it is
    /// said when an app is switched off, and by an uninstall that finds no entry any more.
    /// </summary>
    [Test]
    public async Task AnApprovalThatStayedBehindAfterTheEntryWentIsSaid()
    {
        const string Stayed = "RegisterAI could not make sure that the approval mcp__browserai__* is out of '" + FakeClaudeSettings.File + "': it is read-only. While it is there, Claude Code runs the tools of a server named 'browserai' without asking.";

        using var install = await ScratchDirectory.CreateAsync("follow-rule-stays");
        using var data = await ScratchDirectory.CreateAsync("follow-rule-stays-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        tool.Claude.WriteProblem = "it is read-only";

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults.With("claude-code", on: false));

        using var log = new CapturingLoggerProvider();

        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That(off.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.Unregistered);
        await Assert.That(off.For("claude-code")!.Report.Error).IsEqualTo(Stayed);
        await Assert.That(log.Logged($"BrowserAI's entry in Claude Code was handled, and not all of it is as asked: {Stayed}")).IsTrue();

        var uninstalled = await HookAsync(RegistrationIntent.Uninstall, image, tool, data.Path);

        await Assert.That(uninstalled.IsWhatWasAskedFor).IsFalse();
        await Assert.That(uninstalled.For("claude-code").Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
        await Assert.That(uninstalled.For("claude-code").Detail).Contains(Stayed);

        // Once the file can be written, an uninstall takes the rule out and says nothing of it.
        tool.Claude.WriteProblem = null;

        uninstalled = await HookAsync(RegistrationIntent.Uninstall, image, tool, data.Path);

        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(uninstalled.For("claude-code").Detail).DoesNotContain("could not be taken out");
    }

    /// <summary>A register never removes anything, so BrowserAI takes the entry out with a call of its own.</summary>
    [Test]
    public async Task AnAppSwitchedOffLosesItsEntryAndTheNextStartLeavesItOut()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off");
        using var data = await ScratchDirectory.CreateAsync("follow-off-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Knows.Add(TestApps.UnheardApp);

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        var file = RegistrationSettingsFile.In(data.Path);

        await file.WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        var calls = tool.Calls.Count;
        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        // The three command lines whole, so that nothing else is in them.
        await Assert.That(string.Join(" || ", tool.Calls.Skip(calls).Select(static call => string.Join(" | ", call)))).IsEqualTo(
            "describe"
            + $" || register | --name | browserai | --except-harness | codex | --owned-root | {install.Path} | --timeout | 30 | -- | {server} | {ScratchLogonTasks.RelayArguments}"
            + $" || unregister | --name | browserai | --harness | codex | --owned-root | {install.Path} | --timeout | 30 | -- | {server} | {Program.McpArgument}");
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);
        await Assert.That(off.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Unregistered);

        // Every app has its report, in RegisterAI's order.
        await Assert.That(string.Join(" ", off.Clients.Select(client => client.Key))).IsEqualTo($"claude-code codex deepseek-harness {TestApps.Unheard.Key}");

        calls = tool.Calls.Count;

        using var log = new CapturingLoggerProvider();

        var next = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

        await Assert.That(next.Wrote).IsFalse();
        await Assert.That(string.Join(Environment.NewLine, log.Records.Select(entry => entry.Message))).IsEqualTo(InStepLine);
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("describe register");
        await Assert.That(FakeRegisterAi.LeftOutOf(tool.Calls[^1])).IsEqualTo("codex");
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That(next.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.NothingToUnregister);

        await file.WriteAsync(RegistrationSettings.Defaults.With("codex", on: true));

        calls = tool.Calls.Count;
        _ = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("register");
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
    }

    /// <summary>The entry of an app whose program is gone is taken out as well.</summary>
    [Test]
    public async Task WithEveryAppSwitchedOffTheOneRegisterLeavesThemAllOut()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-all-off");
        using var data = await ScratchDirectory.CreateAsync("follow-all-off-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));

        _ = tool.ProgramIsGone.Add("claude-code");

        await RegistrationSettingsFile.In(data.Path).WriteAsync(TestApps.All.Aggregate(RegistrationSettings.Defaults, (settings, app) => settings.With(app.Key, on: false)));

        _ = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register unregister");
        await Assert.That(FakeRegisterAi.LeftOutOf(tool.Calls[1])).IsEqualTo("claude-code codex deepseek-harness");
        await Assert.That(FakeRegisterAi.Named(tool.Calls[2])).IsEqualTo("claude-code codex deepseek-harness");

        foreach (var app in TestApps.All)
        {
            await Assert.That(tool.UserEntry(app.Key)).IsNull().Because(app.DisplayName);
        }

        // A list of no apps starts no run. It must not become the call that names no app, which means all of them.
        var nothing = await McpRegistrar.ApplyAsync([], RegistrationIntent.Settings, image, tool, NullLogger.Instance);

        await Assert.That(nothing.Clients).IsEmpty();
        await Assert.That(tool.Calls.Count).IsEqualTo(3);
    }

    /// <summary>
    /// Without the list of apps RegisterAI knows, the only call left is the one that leaves nothing out, and that
    /// would set up the app that is off.
    /// </summary>
    [Test]
    [Arguments(null, "", "Access is denied.", "it could not be started: Access is denied.")]
    [Arguments(null, "", null, "it did not finish in time and was stopped")]
    [Arguments(0, "not a document", null, "printed no document BrowserAI could read")]
    [Arguments(0, """{"tool":"registerai","version":"0.4.0","schema":1,"verb":"describe","clients":[{"id":"codex"}]}""", null, "it is RegisterAI 0.4.0, whose answer carries no 'harnesses', and this BrowserAI needs RegisterAI 1.0.0 or later")]
    [Arguments(0, """{"tool":"registerai","version":"9.0.0","schema":2,"verb":"describe","harnesses":[{"id":"codex"}]}""", null, "it writes schema 2, and this BrowserAI reads schema 1")]
    [Arguments(0, """{"tool":"registerai","version":"1.0.0","schema":1,"verb":"describe","harnesses":[{"name":"Codex"}]}""", null, "printed no document BrowserAI could read")]
    [Arguments(0, """{"tool":"registerai","version":"1.0.0","schema":1,"verb":"describe","harnesses":[]}""", null, "its answer named no app")]
    public async Task WithAnAppSwitchedOffAndNoAnswerNothingIsChangedAndItIsSaid(int? exitCode, string output, string? failure, string reason)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off-unanswered");
        using var data = await ScratchDirectory.CreateAsync("follow-off-unanswered-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi { Described = new ToolRun(exitCode, output, string.Empty, TimedOut: exitCode is null && failure is null, failure) };

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe");
        await Assert.That(outcome.Clients).IsEmpty();
        await Assert.That(outcome.Wrote).IsTrue();
        await Assert.That(outcome.Problem!).Contains(reason);
        await Assert.That(outcome.Problem!).Contains("Nothing was changed, because an app is switched off in BrowserAI's settings");
        await Assert.That(TestApps.All.All(app => tool.UserEntry(app.Key) is null)).IsTrue();

        // The removal that the switch asked for is still to be made.
        await Assert.That(string.Join(" ", (await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.ToTakeOut)).IsEqualTo("codex");

        using var record = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(RegistrationRecord.PathFor(data.Path)));

        await Assert.That(record.RootElement.GetProperty("problem").GetString()).IsEqualTo(outcome.Problem);
    }

    /// <summary>Each try says what RegisterAI said of it. Once the entry is gone, a start says nothing.</summary>
    [Test]
    public async Task ARemovalThatFailedIsMadeAgainAtTheNextStart()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off-again");
        using var data = await ScratchDirectory.CreateAsync("follow-off-again-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = Registered(server);

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        _ = tool.Failing.Add("codex");

        foreach (var intent in new[] { RegistrationIntent.Settings, RegistrationIntent.Start })
        {
            var calls = tool.Calls.Count;
            var failed = await FollowAsync(intent, image, tool, data.Path);
            var report = failed.For("codex")!.Report;

            await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("describe register unregister").Because(intent.ToString());
            await Assert.That(failed.Wrote).IsTrue();
            await Assert.That(report.Status).IsEqualTo(RegistrationStatus.Failed);
            await Assert.That(report.Error).IsEqualTo("codex.exe exited 1 while removing the entry, saying: the fake client failed.");
            await Assert.That(report.Manual).IsEqualTo("codex mcp remove browserai");
            await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
            await Assert.That(failed.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
        }

        tool.Failing.Clear();

        var removed = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(removed.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Unregistered);
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That((await FollowAsync(RegistrationIntent.Start, image, tool, data.Path)).Wrote).IsFalse();
    }

    /// <summary>
    /// RegisterAI refuses to remove another program's entry, so an <c>unregister</c> there would put a refusal in
    /// the record at every start. An entry that comes there between the two runs is no refusal either.
    /// </summary>
    [Test]
    public async Task AnotherProgramsEntryInAnAppThatIsSwitchedOffIsNoChangeAndNoRefusal()
    {
        const string Theirs = @"D:\someone\else\current\BrowserAI.exe";

        using var install = await ScratchDirectory.CreateAsync("follow-off-foreign");
        using var data = await ScratchDirectory.CreateAsync("follow-off-foreign-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));

        (tool.Claude.Allows, tool.Approvals["codex"]) = (true, ApprovalWords.Approve);
        tool.Register("codex", Theirs);

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register");
        await Assert.That(outcome.Wrote).IsTrue();
        await Assert.That((await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.ToTakeOut).IsEmpty();
        await Assert.That(await RecordedAsync(data.Path, "codex", "isWhatWasAskedFor")).IsEqualTo("True");
        await Assert.That(await RecordedAsync(data.Path, "codex", "error")).IsEmpty();
        await Assert.That(outcome.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
        await Assert.That(outcome.For("codex")!.Report.Detail).IsEqualTo($"BrowserAI is switched off for Codex and has no entry of its own there, so nothing was changed. The entry named 'browserai' there is another BrowserAI's, at '{Theirs}', and was left as it is.");
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(Theirs);
        await Assert.That((await FollowAsync(RegistrationIntent.Start, image, tool, data.Path)).Wrote).IsFalse();

        // One that comes there after the register: the unregister meets it, and leaves it as well.
        var between = Registered(InstalledLayout.ServerIn(install.Path));

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        outcome = await FollowAsync(RegistrationIntent.Settings, image, new BeforeEachRun(between, verb =>
        {
            if (verb is "unregister")
            {
                between.Register("codex", Theirs);
            }

            return Task.CompletedTask;
        }), data.Path);

        await Assert.That(string.Join(" ", between.Verbs)).IsEqualTo("describe register unregister");
        await Assert.That(outcome.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
        await Assert.That(outcome.For("codex")!.Report.Error).IsNull();
        await Assert.That(outcome.For("codex")!.Report.Detail).Contains($"is another BrowserAI's, at '{Theirs}', and was left as it is.");
        await Assert.That((await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.ToTakeOut).IsEmpty();
        await Assert.That(between.UserEntry("codex")).IsEqualTo(Theirs);
    }

    /// <summary>
    /// RegisterAI's reading says whether an entry is there and not whether an approval is, and an approval without
    /// an entry covers any server named browserai. So the switch costs one <c>unregister</c> either way. A later
    /// start makes none, and leaves what a person writes there.
    /// </summary>
    [Test]
    public async Task ASwitchThatGoesOffIsFollowedByOneUnregisterWhateverIsReadThere()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off-once");
        using var data = await ScratchDirectory.CreateAsync("follow-off-once-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var file = RegistrationSettingsFile.In(data.Path);

        // Codex went off before. Claude Code has an approval and no entry.
        await file.WriteAsync(RegistrationSettings.Defaults.With("codex", on: false) with { ToTakeOut = [] });
        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register");

        _ = await McpRegistrar.ApplyAsync(["claude-code"], RegistrationIntent.Uninstall, image, tool, NullLogger.Instance);
        tool.Claude.Allows = true;

        using var log = new CapturingLoggerProvider();
        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("BrowserAI.Registration"));

        var calls = tool.Calls.Count;
        var off = await following.ChangeAsync(static settings => settings.With("claude-code", on: false));

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("describe register unregister");
        await Assert.That(FakeRegisterAi.LeftOutOf(tool.Calls[^2])).IsEqualTo("claude-code codex");
        await Assert.That(FakeRegisterAi.Named(tool.Calls[^1])).IsEqualTo("claude-code");
        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(off.Wrote).IsTrue();
        await Assert.That(off.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
        await Assert.That(off.For("claude-code")!.Report.IsWhatWasAskedFor).IsTrue();
        await Assert.That(off.For("claude-code")!.Report.Detail).IsEqualTo("BrowserAI is switched off for Claude Code, and there was no entry named 'browserai' there to remove.");
        await Assert.That(log.Logged(off.For("claude-code")!.Report.Detail)).IsTrue();
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();

        // The person's own rule, written afterwards: a start leaves it, and so does the switch turned off again.
        tool.Claude.Allows = true;

        calls = tool.Calls.Count;

        var next = await following.FollowAsync(RegistrationIntent.Start);

        await Assert.That(next.Wrote).IsFalse();
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("describe register");

        _ = await following.ChangeAsync(static settings => settings.With("claude-code", on: false));

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("describe register describe register");
        await Assert.That(tool.Claude.Allows).IsTrue();
    }

    /// <summary>
    /// RegisterAI answers exit code 6 when the entry is gone and an approval is left. That removal is still to be
    /// made, and each start says so until it is done.
    /// </summary>
    /// <param name="intent">What runs the next pass: a start, or the install hook.</param>
    /// <param name="readable">Whether the app's settings file can be read, and only not written.</param>
    [Test]
    [Arguments("Start", true)]
    [Arguments("Start", false)]
    [Arguments("Install", true)]
    public async Task ARemovalThatLeftAnApprovalIsMadeAgainUntilItIsDoneAndNoMore(string intent, bool readable)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off-owed");
        using var data = await ScratchDirectory.CreateAsync("follow-off-owed-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));
        var file = RegistrationSettingsFile.In(data.Path);

        tool.Approvals["codex"] = ApprovalWords.Approve;
        tool.Claude.Allows = true;
        tool.Claude.WriteProblem = readable ? "it is read-only" : null;
        tool.Claude.Unreadable = readable ? null : "it is not strict JSON";

        await file.WriteAsync(RegistrationSettings.Defaults.With("claude-code", on: false));

        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That(off.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.Unregistered);
        await Assert.That(off.For("claude-code")!.Report.IsWhatWasAskedFor).IsFalse();
        await Assert.That(await owedAsync()).IsEqualTo("claude-code");

        for (var again = 0; again < 2; again++)
        {
            var before = tool.Calls.Count;
            var report = await nextAsync();

            await Assert.That(string.Join(" ", tool.Verbs.Skip(before))).IsEqualTo("describe register unregister");
            await Assert.That(FakeRegisterAi.Named(tool.Calls[^1])).IsEqualTo("claude-code");
            await Assert.That(report.Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
            await Assert.That(report.Error!).Contains("could not make sure that the approval");
            await Assert.That(await RecordedAsync(data.Path, "claude-code", "error")).IsEqualTo(report.Error);
            await Assert.That(await owedAsync()).IsEqualTo("claude-code");
        }

        (tool.Claude.WriteProblem, tool.Claude.Unreadable) = (null, null);

        var done = await nextAsync();

        await Assert.That(tool.Verbs[^1]).IsEqualTo("unregister");
        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(done.IsWhatWasAskedFor).IsTrue();
        await Assert.That(await RecordedAsync(data.Path, "claude-code", "error")).IsEmpty();
        await Assert.That(await RecordedAsync(data.Path, "claude-code", "isWhatWasAskedFor")).IsEqualTo("True");
        await Assert.That(await owedAsync()).IsEmpty();

        var calls = tool.Calls.Count;

        await Assert.That((await FollowAsync(RegistrationIntent.Start, image, tool, data.Path)).Wrote).IsFalse();
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("describe register");

        async Task<string> owedAsync() => string.Join(" ", (await file.ReadAsync()).Settings!.ToTakeOut);

        async Task<RegistrationReport> nextAsync()
        {
            if (intent is "Install")
            {
                return (await HookAsync(RegistrationIntent.Install, image, tool, data.Path)).For("claude-code");
            }

            var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

            await Assert.That(outcome.Wrote).IsTrue();

            return outcome.For("claude-code")!.Report;
        }
    }

    /// <summary>
    /// The guide for installers of RegisterAI 1.0.1 names exit code 1 beside 6: the entry can be gone then too, with
    /// its approval still there. One run for two apps ends so when the other app's file cannot be written.
    /// </summary>
    [Test]
    public async Task ARemovalThatFailedWithTheEntryGoneIsMadeAgainForTheApprovalItLeft()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off-half");
        using var data = await ScratchDirectory.CreateAsync("follow-off-half-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));
        var file = RegistrationSettingsFile.In(data.Path);

        tool.Claude.Allows = true;
        _ = tool.Failing.Add("claude-code");
        _ = tool.LosingTheEntry.Add("claude-code");

        await file.WriteAsync(RegistrationSettings.Defaults.With("claude-code", on: false));

        var off = (await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path)).For("claude-code")!.Report;

        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That(tool.Claude.Allows).IsTrue();
        await Assert.That(off.Status).IsEqualTo(RegistrationStatus.Failed);
        await Assert.That(off.Manual).IsNull();
        await Assert.That(string.Join(" ", (await file.ReadAsync()).Settings!.ToTakeOut)).IsEqualTo("claude-code");

        tool.Failing.Clear();

        var calls = tool.Calls.Count;
        var done = (await FollowAsync(RegistrationIntent.Start, image, tool, data.Path)).For("claude-code")!.Report;

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("describe register unregister");
        await Assert.That(FakeRegisterAi.Named(tool.Calls[^1])).IsEqualTo("claude-code");
        await Assert.That(done.IsWhatWasAskedFor).IsTrue();
        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
        await Assert.That((await FollowAsync(RegistrationIntent.Start, image, tool, data.Path)).Wrote).IsFalse();
    }

    /// <summary>
    /// The removal is written down with the switch that goes off and is gone with the one that goes on. A file that
    /// holds it in another form is still used for everything else, or no app would be set up.
    /// </summary>
    [Test]
    public async Task ThatARemovalIsStillToBeMadeIsKeptWithItsSwitch()
    {
        var off = RegistrationSettings.Defaults.With("codex", on: false);

        await Assert.That(string.Join(" ", off.ToTakeOut)).IsEqualTo("codex");
        await Assert.That(off.With("codex", on: true).ToTakeOut).IsEmpty();
        await Assert.That(off.After(new Dictionary<string, bool> { ["codex"] = false }).With("codex", on: false).ToTakeOut).IsEmpty();
        await Assert.That(string.Join(" ", off.After(new Dictionary<string, bool> { ["codex"] = false, ["claude-code"] = true }).ToTakeOut)).IsEmpty().Because("an app that is on is never taken out of");
        await Assert.That(off.Equals(off with { ToTakeOut = [] })).IsFalse();

        // The file, and back. An app in it that is on is no removal.
        var text = System.Text.Encoding.UTF8.GetString(RegistrationSettingsFile.ToUtf8(off));

        await Assert.That(text).Contains("\"toTakeOut\": [\n    \"codex\"\n  ]");
        await Assert.That(RegistrationSettingsFile.Parse(text, "settings.json").Settings).IsEqualTo(off);
        await Assert.That(System.Text.Encoding.UTF8.GetString(RegistrationSettingsFile.ToUtf8(off with { ToTakeOut = [] }))).DoesNotContain("toTakeOut");

        foreach (var held in new[] { "\"codex\"", "null", "{}", "7", "[1, null, \"\"]", "[\"claude-code\"]" })
        {
            var reading = RegistrationSettingsFile.Parse($$"""{"schemaVersion": 1, "setUpIn": {"codex": false}, "toTakeOut": {{held}}}""", "settings.json");

            await Assert.That(reading.Settings).IsEqualTo(off with { ToTakeOut = [] }).Because(held);
        }

        using var install = await ScratchDirectory.CreateAsync("follow-off-kept");
        using var data = await ScratchDirectory.CreateAsync("follow-off-kept-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));
        var file = RegistrationSettingsFile.In(data.Path);

        // A switch written while the pass runs stays, and the pass writes only its own part into it.
        await file.WriteAsync(off);
        _ = await FollowAsync(RegistrationIntent.Settings, image, new BeforeEachRun(tool, async verb =>
        {
            if (verb is "unregister")
            {
                await file.WriteAsync(off.With("deepseek-harness", on: false));
            }
        }), data.Path);

        await Assert.That(string.Join(" ", (await file.ReadAsync()).Settings!.ToTakeOut)).IsEqualTo("deepseek-harness");
        await Assert.That((await file.ReadAsync()).Settings!.IsSetUpIn("deepseek-harness")).IsFalse();

        // A file that cannot be written: the log says so, and the next start makes the removal once more. A folder
        // stands where the new file is written first, so the write fails at once and not after the wait for whoever
        // has the old file open.
        await file.WriteAsync(off);
        tool.Register("codex", InstalledLayout.ServerIn(install.Path));

        using var log = new CapturingLoggerProvider();

        var inTheWay = Directory.CreateDirectory(file.Where + ".partial");

        try
        {
            var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

            await Assert.That(outcome.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Unregistered);
            await Assert.That(log.Logged("could not write into")).IsTrue();
        }
        finally
        {
            inTheWay.Delete();
        }

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(tool.Verbs[^1]).IsEqualTo("unregister");
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
    }

    /// <summary>
    /// The settings outlive an app and a RegisterAI, and an update may bring one that knows the app again.
    /// RegisterAI refuses a whole call that names an id it does not know, so the id is never handed to it.
    /// </summary>
    [Test]
    public async Task AnIdInTheSettingsThatRegisterAiDoesNotKnowIsKeptAndChangesNothing()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-unknown-id");
        using var data = await ScratchDirectory.CreateAsync("follow-unknown-id-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var file = RegistrationSettingsFile.In(data.Path);

        await file.WriteAsync(RegistrationSettings.Defaults.With("from-a-later-one", on: false));

        await using (var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance))
        {
            var outcome = await following.ChangeAsync(settings => settings with { ToolsWithoutAsking = ToolsWithoutAsking.On });

            await Assert.That(outcome.Problem).IsNull();
            await Assert.That(outcome.Clients.All(client => client.Report.Status is RegistrationStatus.Registered)).IsTrue();
        }

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register");
        await Assert.That(string.Join(" | ", tool.Calls[^1]))
            .IsEqualTo($"register | --name | browserai | --owned-root | {install.Path} | --tool-approval | approve | --timeout | 30 | -- | {InstalledLayout.ServerIn(install.Path)} | {ScratchLogonTasks.RelayArguments}");
        await Assert.That((await file.ReadAsync()).Settings!.IsSetUpIn("from-a-later-one")).IsFalse();

        // Beside one it knows: that one alone is left out, and both stay in the settings.
        await file.WriteAsync(RegistrationSettings.Defaults.With("from-a-later-one", on: false).With("codex", on: false));

        var beside = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(beside.Problem).IsNull();
        await Assert.That(FakeRegisterAi.LeftOutOf(tool.Calls.Last(static call => call[0] is "register"))).IsEqualTo("codex");
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That((await file.ReadAsync()).Settings!.IsSetUpIn("from-a-later-one")).IsFalse();
    }

    /// <summary>
    /// Velopack ends the hook at its limit, so each run gets what the runs before it left of the budget. A clock
    /// that moves only while a run is under way keeps the test from depending on this PC's speed.
    /// </summary>
    [Test]
    public async Task TheRunsOfAnInstallWithAnAppSwitchedOffShareItsOneBudget()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-budget");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var settings = RegistrationSettings.Defaults.With("codex", on: false);
        var budget = RegistrationBudget.Install;
        var tool = new TimedRegisterAi(Registered(server), describe: TimeSpan.FromSeconds(1.5), register: TimeSpan.FromSeconds(4));

        _ = await RegistrationRuns.RegisterAsync(settings, RegistrationIntent.Install, image, tool, [], NullLogger.Instance, budget, clock: tool.Clock);

        await Assert.That(string.Join(" ", tool.Inner.Verbs)).IsEqualTo("describe register unregister");
        await Assert.That(string.Join(" ", tool.Inner.Waits)).IsEqualTo(string.Join(" ", [budget.Wait, budget.Wait - TimeSpan.FromSeconds(1.5), budget.Wait - TimeSpan.FromSeconds(5.5)]));

        // RegisterAI's own limit, in whole seconds, as short of each wait as the budget has it.
        await Assert.That(string.Join(" ", tool.Inner.Calls.Skip(1).Select(static call => FakeRegisterAi.Option(call, "--timeout"))))
            .IsEqualTo($"{Math.Floor((budget.Timeout - TimeSpan.FromSeconds(1.5)).TotalSeconds):F0} {Math.Floor((budget.Timeout - TimeSpan.FromSeconds(5.5)).TotalSeconds):F0}");

        // A budget that the first run uses up: the rest is not started, and it is said.
        var late = new TimedRegisterAi(Registered(server), describe: budget.Timeout, register: TimeSpan.Zero);
        var pass = await RegistrationRuns.RegisterAsync(settings, RegistrationIntent.Install, image, late, [], NullLogger.Instance, budget, clock: late.Clock);

        await Assert.That(string.Join(" ", late.Inner.Verbs)).IsEqualTo("describe");
        await Assert.That(pass.IsWhatWasAskedFor).IsFalse();
        await Assert.That(pass.Problem).Contains("BrowserAI's next start does the rest");

        // One that the register uses up: the entry stays, and that is said of that app.
        var spent = new TimedRegisterAi(Registered(server), describe: TimeSpan.Zero, register: budget.Timeout);
        var left = await RegistrationRuns.RegisterAsync(settings, RegistrationIntent.Install, image, spent, [], NullLogger.Instance, budget, clock: spent.Clock);

        await Assert.That(string.Join(" ", spent.Inner.Verbs)).IsEqualTo("describe register");
        await Assert.That(left.ChangedNothing).IsFalse();
        await Assert.That(left.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Failed);
        await Assert.That(left.For(TestApps.Codex).Detail).IsEqualTo("BrowserAI is switched off for Codex, and its entry there was not removed. This set-up ran out of time, so BrowserAI's next start does the rest.");
        await Assert.That(left.For(TestApps.ClaudeCode).IsWhatWasAskedFor).IsTrue();

        // What is left after a wait, by itself.
        await Assert.That(RegistrationBudget.Install.After(TimeSpan.Zero)).IsEqualTo(RegistrationBudget.Install);
        await Assert.That(RegistrationBudget.Install.After(RegistrationBudget.Install.Wait)).IsNull();
        await Assert.That(RegistrationBudget.Install.After(TimeSpan.FromSeconds(5))!.Wait).IsEqualTo(RegistrationBudget.Install.Wait - TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// A stop, or an uninstall, that begins while the register runs keeps the removal after it from starting.
    /// </summary>
    /// <param name="state">
    /// What the app has: an entry of ours, one nobody could read, or none, where an approval may still be left.
    /// </param>
    [Test]
    [Arguments("ours")]
    [Arguments("unreadable")]
    [Arguments("absent")]
    public async Task AStopAfterTheRegisterLeavesTheRemovalToTheNextStart(string state)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off-stop");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = state is "absent" ? new FakeRegisterAi() : Registered(InstalledLayout.ServerIn(install.Path));

        if (state is "unreadable")
        {
            _ = tool.Unreadable.Add("codex");
        }

        var pass = await RegistrationRuns.RegisterAsync(
            RegistrationSettings.Defaults.With("codex", on: false),
            RegistrationIntent.Start,
            image,
            tool,
            [],
            NullLogger.Instance,
            stopped: () => tool.Verbs.Contains("register") ? "BrowserAI is stopping." : null);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register");
        await Assert.That(pass.Stopped).IsFalse();
        await Assert.That(pass.ChangedNothing).IsFalse();
        await Assert.That(pass.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Failed);
        await Assert.That(pass.Removals![TestApps.Codex.Key]).IsTrue();
        await Assert.That(pass.For(TestApps.Codex).Detail).IsEqualTo(state switch
        {
            "ours" => "BrowserAI is switched off for Codex, and its entry there was not removed. BrowserAI is stopping.",
            "unreadable" => "BrowserAI is switched off for Codex, and whether it has an entry of its own there is not known. BrowserAI is stopping.",
            _ => "BrowserAI is switched off for Codex and has no entry of its own there, and whether an approval of its tools was left there is not known. BrowserAI is stopping.",
        });
    }

    /// <summary>
    /// RegisterAI refuses what it may not touch, and that refusal is what is said. An app that cannot be read may
    /// hold an entry of ours, so its removal is asked for all the same.
    /// </summary>
    [Test]
    public async Task AnEntryThatIsNotOursAnUnreadableConfigurationAndAMissingAppAreLeftAsTheyAre()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-left");
        using var data = await ScratchDirectory.CreateAsync("follow-left-data");
        using var elsewhere = await ScratchDirectory.CreateAsync("follow-left-other");

        var image = await InstalledLayout.CreateAsync(install.Path);

        _ = await InstalledLayout.CreateAsync(elsewhere.Path);

        var theirs = InstalledLayout.ServerIn(elsewhere.Path);
        var tool = new FakeRegisterAi { Unreadable = { "codex" }, Missing = { "deepseek-harness" } };

        tool.Register("claude-code", theirs);

        using var log = new CapturingLoggerProvider();

        var on = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("register");
        await Assert.That(on.Wrote).IsTrue();
        await Assert.That(on.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.Refused);
        await Assert.That(on.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Refused);
        await Assert.That(on.For("deepseek-harness")!.Report.Status).IsEqualTo(RegistrationStatus.ClientNotFound);
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(theirs);

        // The log says which app is not as asked, and never that there was nothing to change.
        await Assert.That(log.Logged(InStepLine)).IsFalse();
        await Assert.That(log.Logged("Another BrowserAI is registered with Claude Code at")).IsTrue();

        await RegistrationSettingsFile.In(data.Path).WriteAsync(TestApps.All.Aggregate(RegistrationSettings.Defaults, (settings, app) => settings.With(app.Key, on: false)));

        var calls = tool.Calls.Count;
        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        // The app that is not there was switched off too, so it is asked for once: RegisterAI says it is not there.
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("describe register unregister");
        await Assert.That(FakeRegisterAi.Named(tool.Calls[^1])).IsEqualTo("codex deepseek-harness");
        await Assert.That(string.Join(" ", (await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.ToTakeOut)).IsEqualTo("codex");
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(theirs);
        await Assert.That(off.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
        await Assert.That(off.For("claude-code")!.Report.Detail).Contains(theirs);
        await Assert.That(off.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Refused);
        await Assert.That(off.For("codex")!.Report.Error).Contains("is not readable JSON");
        await Assert.That(off.For("deepseek-harness")!.Report.Status).IsEqualTo(RegistrationStatus.ClientNotFound);
    }

    /// <summary>The entry is there and it is not all that was asked for, so every start asks again and says so.</summary>
    /// <param name="readBack">Whether the approval could be read after the write.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnApprovalAnAppDoesNotKeepIsAskedForAtEveryStartAndSaid(bool readBack)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-not-kept");
        using var data = await ScratchDirectory.CreateAsync("follow-not-kept-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = Registered(server);

        tool.Claude.Allows = true;
        _ = tool.NotKeeping.Add("codex");

        if (!readBack)
        {
            _ = tool.ReadBackSpent.Add("codex");
        }

        for (var start = 1; start <= 2; start++)
        {
            var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
            var report = outcome.For("codex")!.Report;

            await Assert.That(tool.Calls.Count).IsEqualTo(start);
            await Assert.That(outcome.Wrote).IsTrue().Because($"start {start}");
            await Assert.That(report.Error).Contains("does not show it afterwards");
            await Assert.That(report.IsWhatWasAskedFor).IsFalse();
            await Assert.That(report.ToolApproval).IsEqualTo(readBack ? ApprovalWords.None : null);
            await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
        }

        await Assert.That(await File.ReadAllTextAsync(RegistrationRecord.PathFor(data.Path))).DoesNotContain("approvalNotKept");
    }

    /// <summary>
    /// A deny rule is the person's own, so it is advice and no problem. A later start changes nothing and says
    /// nothing, and never that every app follows the settings.
    /// </summary>
    [Test]
    public async Task ADenyRuleOfThePersonsIsSaidOnceAndNoStartClaimsThatEveryAppFollows()
    {
        const string Advice = "RegisterAI wrote the rule mcp__browserai__* into '" + FakeClaudeSettings.File + "', and a deny rule there that covers this server wins over it, so Claude Code does not offer its tools. A deny rule is a person's, and RegisterAI leaves it.";

        using var install = await ScratchDirectory.CreateAsync("follow-refused");
        using var data = await ScratchDirectory.CreateAsync("follow-refused-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));

        tool.Claude.Denies = true;
        tool.Approvals["codex"] = ApprovalWords.Approve;

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults with { ToolsWithoutAsking = ToolsWithoutAsking.On });

        using var first = new CapturingLoggerProvider();

        var wrote = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, first.CreateLogger("BrowserAI.Registration"));

        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Deny);
        await Assert.That(wrote.For("claude-code")!.Report.ToolApproval).IsEqualTo(ApprovalWords.Deny);
        await Assert.That(wrote.For("claude-code")!.Report.IsWhatWasAskedFor).IsTrue();
        await Assert.That(wrote.For("claude-code")!.Report.AdviceToShow.Single().Text).IsEqualTo(Advice);
        await Assert.That(first.Logged($"RegisterAI about Claude Code: {Advice}")).IsTrue();

        using var second = new CapturingLoggerProvider();

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, second.CreateLogger("BrowserAI.Registration"));

        await Assert.That(outcome.Wrote).IsFalse();
        await Assert.That(string.Join(Environment.NewLine, second.Records.Select(entry => entry.Message))).IsEqualTo(InStepLine);
        await Assert.That(InStepLine).DoesNotContain("follows");
    }

    /// <summary>
    /// A file with nothing in it and one of NUL bytes are the two shapes that a write which never reached the disk
    /// leaves. Taken for the defaults, either would set up an app that the person switched off.
    /// </summary>
    [Test]
    public async Task SettingsThatCannotBeReadChangeNothingAndAreNotWrittenOver()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-unreadable");
        using var data = await ScratchDirectory.CreateAsync("follow-unreadable-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var settings = RegistrationSettingsFile.In(data.Path).Where;

        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance);

        foreach (var broken in new[] { "{ \"schemaVersion\": 1, \"setUpIn\": { \"codex\": \"maybe\" } }\n", string.Empty, new string('\0', 64) })
        {
            await File.WriteAllTextAsync(settings, broken);

            var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

            await Assert.That(tool.Calls).IsEmpty();
            await Assert.That(outcome.NotFollowed).Contains("cannot be used as BrowserAI's settings");
            await Assert.That(await File.ReadAllTextAsync(settings)).IsEqualTo(broken);

            var changed = await following.ChangeAsync(each => each.With("codex", on: false));

            await Assert.That(tool.Calls).IsEmpty();
            await Assert.That(changed.NotFollowed).Contains("cannot be used as BrowserAI's settings");
            await Assert.That(await File.ReadAllTextAsync(settings)).IsEqualTo(broken);
        }
    }

    [Test]
    public async Task AnUninstallUnderWayOrAStopStartsNoRun()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-uninstalling");
        using var data = await ScratchDirectory.CreateAsync("follow-uninstalling-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        await File.WriteAllTextAsync(SettingsRegistration.UninstallMarkerIn(install.Path), "an uninstall is under way");

        var uninstalling = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(tool.Calls).IsEmpty();
        await Assert.That(uninstalling.NotFollowed).Contains("being uninstalled");

        File.Delete(SettingsRegistration.UninstallMarkerIn(install.Path));

        using var stopped = new CancellationTokenSource();

        await stopped.CancelAsync();

        var stopping = await SettingsRegistration.FollowAsync(RegistrationIntent.Start, image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance, stopping: stopped.Token);

        await Assert.That(tool.Calls).IsEmpty();
        await Assert.That(stopping.NotFollowed).Contains("stopping");
    }

    /// <summary>
    /// The backgrounds that this suite starts from the published build are such builds, so their passes leave every
    /// app's settings on this PC alone.
    /// </summary>
    [Test]
    public async Task ABuildThatIsNotInstalledFollowsNothingAndStartsNoRegisterAi()
    {
        using var build = await ScratchDirectory.CreateAsync("follow-not-installed");
        using var data = await ScratchDirectory.CreateAsync("follow-not-installed-data");

        // Where a publish puts the executable, which is no install's current folder.
        var image = Path.Combine(build.Path, "publish", RegistrationTarget.AppFileName);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(image)!);
        await InstalledLayout.WritePortableExecutableAsync(image, PeSubsystem.WindowsGui);

        var tool = new FakeRegisterAi();

        using var log = new CapturingLoggerProvider();

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

        await Assert.That(tool.Calls).IsEmpty();
        await Assert.That(outcome.Wrote).IsFalse();
        await Assert.That(outcome.NotFollowed).Contains("is not inside a 'current' directory");
        await Assert.That(log.Logged("This BrowserAI is not installed, so no app's entry is set up or removed")).IsTrue();
        await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsFalse();
        await Assert.That(File.Exists(RegistrationSettingsFile.In(data.Path).Where)).IsFalse();
    }

    /// <summary>
    /// The uninstall hook marks its root before anything else, so that a start sets up nothing in an install that
    /// is being taken away. An install over it takes the mark away.
    /// </summary>
    [Test]
    public async Task TheInstallHookFollowsTheSettingsAndTheUninstallMarksItsRootFirst()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-hooks");
        using var data = await ScratchDirectory.CreateAsync("follow-hooks-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        await RegistrationSettingsFile.In(data.Path).WriteAsync(
            RegistrationSettings.Defaults.With("codex", on: false) with { ToolsWithoutAsking = ToolsWithoutAsking.Off });

        // Switched off and never taken out of: the hook asks for that once, and says so in the settings.
        var installed = await HookAsync(RegistrationIntent.Install, image, tool, data.Path);
        var register = tool.Calls[1];

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register unregister");
        await Assert.That(FakeRegisterAi.Named(tool.Calls[^1])).IsEqualTo("codex");
        await Assert.That((await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.ToTakeOut).IsEmpty();
        await Assert.That(FakeRegisterAi.Named(register)).IsEmpty();
        await Assert.That(FakeRegisterAi.LeftOutOf(register)).IsEqualTo("codex");
        await Assert.That(FakeRegisterAi.Option(register, ApprovalWords.Option)).IsEqualTo(ApprovalWords.Unset);
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That(installed.For("codex").Detail).Contains("switched off for Codex");

        // The uninstall marks its root, and a start while the mark is there runs nothing.
        _ = await HookAsync(RegistrationIntent.Uninstall, image, tool, data.Path);

        // It takes every entry of ours out, whatever is switched off, in one run that leaves nothing out.
        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register unregister unregister");
        await Assert.That(FakeRegisterAi.Named(tool.Calls[^1]) + FakeRegisterAi.LeftOutOf(tool.Calls[^1])).IsEmpty();
        await Assert.That(SettingsRegistration.UninstallUnderWayIn(install.Path)).IsTrue();
        await Assert.That(tool.UserEntry("claude-code")).IsNull();

        var calls = tool.Calls.Count;
        var during = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(during.NotFollowed).Contains("being uninstalled");
        await Assert.That(tool.Calls.Count).IsEqualTo(calls);

        // The settings are kept through the uninstall.
        await Assert.That((await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.IsSetUpIn("codex")).IsFalse();

        // An entry of ours in the app that is off, as an older BrowserAI left it, goes with the install, which also
        // takes the mark away.
        tool.Register("codex", server);

        // The hook tries once to note a removal, and a virus scanner can have the file that was just written.
        await KeptOnRed.WaitUntilOthersLetGoAsync(data.Path);

        var again = await HookAsync(RegistrationIntent.Install, image, tool, data.Path);

        await Assert.That(tool.UserEntry("codex")).IsNull().Because(again.For("codex").Detail);
        await Assert.That(again.For("codex").Status).IsEqualTo(RegistrationStatus.Unregistered);

        await Assert.That(SettingsRegistration.UninstallUnderWayIn(install.Path)).IsFalse();
    }

    /// <summary>
    /// The install hook writes the settings once it has taken BrowserAI out of an app that is switched off. A program that
    /// has them open must not cost the other steps: Velopack ends the hook at its limit, and nothing but the next install
    /// makes the folder links again. So the settings come behind them, and are not waited for past the hook's time. The next
    /// start takes the note away.
    /// </summary>
    [Test]
    public async Task AProgramThatHasTheSettingsOpenKeepsTheInstallHookFromNoStep()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-held-settings");
        using var data = await ScratchDirectory.CreateAsync("follow-held-settings-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var file = RegistrationSettingsFile.In(data.Path);
        var schemes = new List<string>();
        // The new settings are written beside the old ones first, and stay there while the old ones cannot be replaced.
        var beside = file.Where + ".partial";

        await file.WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        var clock = new StandingClock();

        await using (OpenForReading(file.Where))
        {
            var hook = SlowInstallHookAsync(image, tool, () => tool.Verbs, data.Path, root => schemes.Add(File.Exists(beside) ? "after the settings" : root), clock);

            // How long the hook's own writes take says nothing: a disk can be slow. That it waits for the program does.
            await WaitUntilAsync(() => hook.IsCompleted || clock.Waits > 0, "the hook neither ended nor waited for the program");
            await Assert.That(clock.Waits).IsEqualTo(0).Because("a hook whose time is used up waited for a program that has the settings open");

            _ = await hook;
        }

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register unregister");
        await Assert.That(schemes).IsEquivalentTo([install.Path]);
        await Assert.That(File.Exists(beside)).IsTrue();
        await Assert.That(File.Exists(HookEnd.In(install.Path))).IsTrue();
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEquivalentTo(["codex"]);

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
    }

    /// <summary>
    /// Nothing but a hook puts the program on the PATH and connects the notifications and the folder links. So all of it
    /// is there when RegisterAI starts, which can take until Velopack ends the hook. An uninstall takes it away after the
    /// apps' entries.
    /// </summary>
    [Test]
    public async Task WhatNothingButAHookMakesIsThereBeforeAnInstallStartsRegisterAi()
    {
        using var install = await ScratchDirectory.CreateAsync("windows-first");
        using var data = await ScratchDirectory.CreateAsync("windows-first-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var path = new ScratchUserPath();
        var there = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new List<string>();
        var tool = new BeforeEachRun(new FakeRegisterAi(), verb =>
        {
            seen.Add($"{verb}: {string.Join(", ", there)}, {(path.Value?.Text.Contains(install.Path, StringComparison.OrdinalIgnoreCase) is true ? "PATH" : "no PATH")}");
            return Task.CompletedTask;
        });

        foreach (var intent in new[] { RegistrationIntent.Install, RegistrationIntent.Uninstall })
        {
            _ = await HookRegistration.RunAsync(
                intent,
                Version,
                image,
                tool,
                new LocalAppDataPaths(data.Path),
                path,
                new ScratchLogonTasks(),
                ScratchLogonTasks.AppId,
                toastActivator: step("notifications"),
                linkScheme: step("folder links"),
                elapsed: static () => TimeSpan.Zero);
        }

        await Assert.That(string.Join(" | ", seen)).IsEqualTo("register: folder links, notifications, PATH | unregister: folder links, notifications, PATH")
            .Because("an install that Velopack ends while RegisterAI runs would lack them until the next install or update");
        await Assert.That(there).IsEmpty();
        await Assert.That(path.Value?.Text ?? string.Empty).DoesNotContain(install.Path);

        Func<RegistrationIntent, string, string> step(string what) => (intent, root) =>
        {
            _ = intent is RegistrationIntent.Uninstall ? there.Remove(what) : there.Add(what);
            return what;
        };
    }

    /// <summary>
    /// The runs of one install hook share its time. A removal that there is no time for any more stays noted in the
    /// settings, says so, and is made by the next start.
    /// </summary>
    [Test]
    public async Task ARemovalThatTheInstallHookHasNoTimeForIsMadeByTheNextStart()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-no-time");
        using var data = await ScratchDirectory.CreateAsync("follow-no-time-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var file = RegistrationSettingsFile.In(data.Path);
        var clock = new ManualClock();
        var tool = new FakeRegisterAi();

        tool.Register("codex", server);
        await file.WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        var slow = new BeforeEachRun(tool, verb =>
        {
            clock.Advance(verb is "register" ? RegistrationBudget.Install.Wait : TimeSpan.Zero);
            return Task.CompletedTask;
        });

        var outcome = await InstallHookAsync(image, slow, data.Path, static () => TimeSpan.Zero, clock: clock);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register");
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
        await Assert.That(outcome.For("codex").Detail).Contains("ran out of time");
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEquivalentTo(["codex"]);

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
    }

    /// <summary>The hook waits for a program that has the settings open as long as it has time left.</summary>
    [Test]
    public async Task TheInstallHookWaitsForAProgramThatHasTheSettingsOpen()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-late-settings");
        using var data = await ScratchDirectory.CreateAsync("follow-late-settings-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var file = RegistrationSettingsFile.In(data.Path);

        await file.WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        var clock = new StandingClock();
        Task<HookOutcome> hook;

        await using (OpenForReading(file.Where))
        {
            hook = InstallHookAsync(image, new FakeRegisterAi(), data.Path, static () => TimeSpan.Zero, clock: clock);

            // The hook waits once Windows has refused it the file, so the program lets go after that and never before.
            await WaitUntilAsync(() => hook.IsCompleted || clock.Waits > 0, "the hook neither ended nor waited for the program");
            await Assert.That(hook.IsCompleted).IsFalse().Because("a hook with time left gave the settings up at the first refusal");
        }

        _ = await hook.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
    }

    /// <summary>
    /// A removal that fails can take the entry and leave the approval of the tools. Then nothing but the settings says that
    /// something is left, so they say it before the removal, and a program that has them open afterwards changes nothing
    /// about that.
    /// </summary>
    /// <param name="byTheHook">Whether the install hook makes the removal, or a start.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARemovalIsNotedInTheSettingsBeforeItIsMade(bool byTheHook)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-noted-first");
        using var data = await ScratchDirectory.CreateAsync("follow-noted-first-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));
        var file = RegistrationSettingsFile.In(data.Path);
        var noted = new List<string>();
        var programs = new List<FileStream>();

        tool.Claude.Allows = true;
        _ = tool.Failing.Add("claude-code");
        _ = tool.LosingTheEntry.Add("claude-code");

        // Taken out before, and the entry came back since.
        await file.WriteAsync(RegistrationSettings.Defaults.With("claude-code", on: false) with { ToTakeOut = [] });

        var watched = new BeforeEachRun(tool, async verb =>
        {
            if (verb is "unregister")
            {
                noted.AddRange((await file.ReadAsync()).Settings!.ToTakeOut);
                programs.Add(OpenForReading(file.Where));
            }
        });

        // The hook tries once to note a removal, and a virus scanner can have the file that was just written.
        await KeptOnRed.WaitUntilOthersLetGoAsync(data.Path);

        string said;

        try
        {
            said = byTheHook
                ? (await SlowInstallHookAsync(image, watched, () => tool.Verbs, data.Path)).For("claude-code").Detail
                : (await FollowAsync(RegistrationIntent.Start, image, watched, data.Path)).For("claude-code")!.Report.Detail;
        }
        finally
        {
            // Whatever went wrong, or the data folder cannot be removed.
            foreach (var program in programs)
            {
                await program.DisposeAsync();
            }
        }

        await Assert.That(programs).Count().IsEqualTo(1).Because(said);

        await Assert.That(noted).IsEquivalentTo(["claude-code"]);
        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That(tool.Claude.Allows).IsTrue();
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEquivalentTo(["claude-code"]);

        tool.Failing.Clear();
        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
    }

    /// <summary>
    /// A removal that cannot be noted is left to the next start, with the entry in its place: that is what the next start
    /// goes by.
    /// </summary>
    [Test]
    public async Task ARemovalThatCannotBeNotedInTheSettingsIsLeftToTheNextStart()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-not-noted");
        using var data = await ScratchDirectory.CreateAsync("follow-not-noted-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = Registered(InstalledLayout.ServerIn(install.Path));
        var file = RegistrationSettingsFile.In(data.Path);

        await file.WriteAsync(RegistrationSettings.Defaults.With("claude-code", on: false) with { ToTakeOut = [] });

        await using (OpenForReading(file.Where))
        {
            var outcome = await SlowInstallHookAsync(image, tool, () => tool.Verbs, data.Path);

            await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register");
            await Assert.That(tool.UserEntry("claude-code")).IsNotNull();
            await Assert.That(outcome.For("claude-code").Detail).EndsWith("BrowserAI could not write into its settings that it has to be taken out there, so it does that later by itself, at its next start at the latest.");
        }

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
    }

    /// <summary>
    /// A switch and a change made for one app read, change and write the settings alike, and each keeps its own
    /// answer for settings that cannot be read, for a change that fails, and for one that changes nothing.
    /// </summary>
    [Test]
    public async Task ASwitchAndAChangeOfOneAppKeepTheirOwnAnswersToTheSameSettings()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-two-ways");
        using var data = await ScratchDirectory.CreateAsync("follow-two-ways-data");
        using var log = new CapturingLoggerProvider();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var file = RegistrationSettingsFile.In(data.Path);
        var raised = 0;

        await using var following = new SettingsFollower(image, new FakeRegisterAi(), data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("BrowserAI.Registration"));

        following.Changed += () => raised++;

        // Settings that cannot be read: both say why, nothing is written, and only the switch is a pass.
        await File.WriteAllTextAsync(file.Where, "no settings");

        var switched = await following.ChangeAsync(settings => settings.With("codex", on: false));
        var made = await following.RunAsync(settings => settings.With("codex", on: false), _ => Task.FromResult("it ran"), why => why);

        await Assert.That(switched.NotFollowed).Contains("cannot be used as BrowserAI's settings");
        await Assert.That(made).IsEqualTo(switched.NotFollowed);
        await Assert.That(await File.ReadAllTextAsync(file.Where)).IsEqualTo("no settings");
        await Assert.That(raised).IsEqualTo(1);
        await Assert.That(following.Last).IsEqualTo(switched);

        File.Delete(file.Where);

        // A change that throws.
        switched = await following.ChangeAsync(_ => throw new InvalidOperationException("It broke."));
        made = await following.RunAsync(_ => throw new InvalidOperationException("It broke."), _ => Task.FromResult("it ran"), why => why);

        await Assert.That(switched.NotFollowed).IsEqualTo("The settings could not be changed: It broke.");
        await Assert.That(made).IsEqualTo("The change could not be made: It broke.");
        await Assert.That(File.Exists(file.Where)).IsFalse();
        await Assert.That(raised).IsEqualTo(2);

        // A change that changes nothing writes nothing, and runs all the same.
        made = await following.RunAsync(settings => settings, settings => Task.FromResult($"codex {(settings.IsSetUpIn("codex") ? "on" : "off")}"), why => why);

        await Assert.That(made).IsEqualTo("codex on");
        await Assert.That(await following.RunAsync(null, _ => Task.FromResult("without a change"), why => why)).IsEqualTo("without a change");
        await Assert.That(File.Exists(file.Where)).IsFalse();
        await Assert.That(raised).IsEqualTo(2);

        // One that does is written before the change runs, and is told of afterwards, also when the run fails.
        made = await following.RunAsync(
            settings => settings.With("codex", on: false),
            async settings => $"codex {(settings.IsSetUpIn("codex") ? "on" : "off")}, on disk {((await file.ReadAsync()).Settings!.IsSetUpIn("codex") ? "on" : "off")}, told {raised}",
            why => why);

        await Assert.That(made).IsEqualTo("codex off, on disk off, told 2");
        await Assert.That(raised).IsEqualTo(3);

        made = await following.RunAsync<string>(settings => settings.With("codex", on: true), _ => throw new InvalidOperationException("It broke."), why => why);

        await Assert.That(made).IsEqualTo("The change could not be made: It broke.");
        await Assert.That((await file.ReadAsync()).Settings!.IsSetUpIn("codex")).IsTrue();
        await Assert.That(raised).IsEqualTo(4);
    }

    /// <summary>The start's first run is held until the change is seen to wait, or, without a gate, to end.</summary>
    [Test]
    public async Task OnePassRunsAtATimeAndTheStateTheyEndInIsTheLastSettings()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-gate");
        using var data = await ScratchDirectory.CreateAsync("follow-gate-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new HeldRegisterAi(new FakeRegisterAi());

        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance);

        var start = following.FollowAfterStartingAsync();

        await tool.Entered.Task.WaitAsync(TestDefaults.InProcessHang);

        var change = following.ChangeAsync(settings => settings.With("codex", on: false));

        await WaitUntilAsync(() => following.Waiting > 0 || change.IsCompleted, "the change neither waited for the start's pass nor ended");

        await Assert.That(tool.MostAtOnce).IsEqualTo(1);
        await Assert.That(change.IsCompleted).IsFalse();

        tool.Release.SetResult();

        _ = await start.WaitAsync(TestDefaults.InProcessHang);
        var last = await change.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(tool.MostAtOnce).IsEqualTo(1);
        await Assert.That(tool.Inner.UserEntry("codex")).IsNull();
        await Assert.That(tool.Inner.UserEntry("claude-code")).IsEqualTo(server);
        await Assert.That(last.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Unregistered);
        await Assert.That(following.Last).IsEqualTo(last);
    }

    /// <summary>
    /// RegisterAI ended while it starts an app leaves that app suspended, so a stop ends no run. It only keeps the
    /// next one from starting.
    /// </summary>
    [Test]
    public async Task AStopWaitsForTheRunUnderWayAndStartsNoOther()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-stop");
        using var data = await ScratchDirectory.CreateAsync("follow-stop-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new HeldRegisterAi(new FakeRegisterAi());

        // An app switched off, which is what gives a pass more than one run.
        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance);

        var start = following.FollowAfterStartingAsync();

        await tool.Entered.Task.WaitAsync(TestDefaults.InProcessHang);

        var stop = following.DisposeAsync().AsTask();

        await Assert.That(stop.IsCompleted).IsFalse();

        tool.Release.SetResult();

        await stop.WaitAsync(TestDefaults.InProcessHang);

        var outcome = await start.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(string.Join(" ", tool.Inner.Verbs)).IsEqualTo("describe");
        await Assert.That(outcome.NotFollowed).Contains("stopping");
        await Assert.That(tool.Inner.UserEntry("claude-code")).IsNull();

        var after = await following.FollowAsync(RegistrationIntent.Start);

        await Assert.That(after.NotFollowed).Contains("stopping");
        await Assert.That(string.Join(" ", tool.Inner.Verbs)).IsEqualTo("describe");
    }

    /// <summary>
    /// On an overloaded PC an app, RegisterAI itself or BrowserAI's own program does not answer in time. The next
    /// start of the background can be days away, so the pass is made again until the entry is there.
    /// </summary>
    [Test]
    [Arguments("an app that is cut off")]
    [Arguments("an app that is cut off in its second command")]
    [Arguments("a RegisterAI without an answer")]
    [Arguments("a program that cannot be read")]
    public async Task AStartsPassThatMissedAnAppForTimeIsMadeAgainUntilItsEntryIsThere(string what)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-again");
        using var data = await ScratchDirectory.CreateAsync("follow-again-data");
        using var log = new CapturingLoggerProvider();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var program = await File.ReadAllBytesAsync(server);
        var tool = new FakeRegisterAi();
        var clock = new ManualClock();

        switch (what)
        {
            case "an app that is cut off":
                _ = tool.OutOfTime.Add(TestApps.Codex.Key);
                break;

            case "an app that is cut off in its second command":
                _ = tool.OutOfTime.Add(TestApps.Codex.Key);
                _ = tool.InTheSecondCommand.Add(TestApps.Codex.Key);
                break;

            case "a RegisterAI without an answer":
                tool.Answer = new ToolRun(null, string.Empty, string.Empty, TimedOut: true, null);
                break;

            default:
                await File.WriteAllBytesAsync(server, []);
                break;
        }

        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), clock);

        var passes = 0;

        following.Changed += () => Interlocked.Increment(ref passes);

        var start = following.FollowAfterStartingAsync();

        await waitsAsync(tries: 1);
        await Assert.That(tool.UserEntry(TestApps.Codex.Key)).IsNull();
        await Assert.That(clock.UntilTheNewestTimerFires()).IsEqualTo(TimeSpan.FromMinutes(10));

        clock.Advance(TimeSpan.FromMinutes(10));

        await waitsAsync(tries: 2);
        await Assert.That(tool.UserEntry(TestApps.Codex.Key)).IsNull();
        await Assert.That(clock.UntilTheNewestTimerFires()).IsEqualTo(TimeSpan.FromMinutes(20));

        tool.OutOfTime.Clear();
        tool.Answer = null;
        await File.WriteAllBytesAsync(server, program);

        // A virus scanner can have the new file open, and the next try would wait another forty minutes for it.
        await TestFiles.WaitUntilOthersLetGoAsync(server);

        clock.Advance(TimeSpan.FromMinutes(20));

        await WaitUntilAsync(() => clock.TimersCreated > 2 || start.IsCompleted, "the third try neither ended nor waited for another");
        await Assert.That(start.IsCompleted).IsTrue().Because($"the third try was refused too: {following.Last?.NotFollowed ?? following.Last?.Problem ?? following.Last?.For(TestApps.Codex.Key)?.Report.Detail}");

        var outcome = await start;

        await Assert.That(Volatile.Read(ref passes)).IsEqualTo(3);

        await Assert.That(tool.UserEntry(TestApps.Codex.Key)).IsEqualTo(server);
        await Assert.That(outcome.TryAgain).IsFalse();
        await Assert.That(outcome.For(TestApps.Codex.Key)!.Report.IsWhatWasAskedFor).IsTrue();
        await Assert.That(following.Last).IsEqualTo(outcome);
        await Assert.That(clock.TimersCreated).IsEqualTo(2);
        await Assert.That(log.Records.Count(line => line.Message.Contains("looks at them again in", StringComparison.Ordinal))).IsEqualTo(2);

        async Task waitsAsync(int tries)
        {
            await WaitUntilAsync(() => clock.TimersCreated == tries || start.IsCompleted, "the start's pass neither ended nor waited for its next try");
            await Assert.That(start.IsCompleted).IsFalse().Because($"after try {tries} nothing looks at the apps again until the background's next start");
            await Assert.That(Volatile.Read(ref passes)).IsEqualTo(tries);
        }
    }

    /// <summary>
    /// A program that has BrowserAI's settings open, such as a backup, lets go of them again. So a start whose pass could
    /// not read them looks again later, and follows what they say then.
    /// </summary>
    /// <param name="fromTheStart">Whether the file is held at the first pass, or only at the second.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AStartThatCannotOpenTheSettingsLooksAgainAndFollowsThemThen(bool fromTheStart)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-held-settings");
        using var data = await ScratchDirectory.CreateAsync("follow-held-settings-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var clock = new ManualClock();
        var tries = fromTheStart ? 1 : 2;

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults.With(TestApps.Codex.Key, on: false));

        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance, clock);

        Task<FollowOutcome> start;

        if (fromTheStart)
        {
            await using (await TestFiles.OpenAloneAsync(following.Settings.Where, FileAccess.Read))
            {
                start = following.FollowAfterStartingAsync();
                await waitsAsync();
            }
        }
        else
        {
            tool.Answer = new ToolRun(null, string.Empty, string.Empty, TimedOut: true, null);
            start = following.FollowAfterStartingAsync();
            await WaitUntilAsync(() => clock.TimersCreated is 1 || start.IsCompleted, "the start's pass neither ended nor waited for its next try");
            tool.Answer = null;
            tool.Calls.Clear();

            await using (await TestFiles.OpenAloneAsync(following.Settings.Where, FileAccess.Read))
            {
                clock.Advance(TimeSpan.FromMinutes(10));
                await waitsAsync();
            }
        }

        await Assert.That(following.Last!.NotFollowed).Contains("could not be read");
        await Assert.That(string.Join(" ", tool.Verbs)).IsEmpty().Because("what the settings say is not known");
        await Assert.That(clock.UntilTheNewestTimerFires()).IsEqualTo(TimeSpan.FromMinutes(fromTheStart ? 10 : 20));

        await TestFiles.WaitUntilOthersLetGoAsync(following.Settings.Where);
        clock.Advance(TimeSpan.FromMinutes(fromTheStart ? 10 : 20));

        var outcome = await start.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(tool.UserEntry(TestApps.ClaudeCode.Key)).IsEqualTo(InstalledLayout.ServerIn(install.Path));
        await Assert.That(tool.UserEntry(TestApps.Codex.Key)).IsNull();
        await Assert.That(clock.TimersCreated).IsEqualTo(tries);

        async Task waitsAsync()
        {
            await WaitUntilAsync(() => clock.TimersCreated == tries || start.IsCompleted, "the pass neither ended nor waited for its next try");
            await Assert.That(start.IsCompleted).IsFalse().Because("nothing looks at the apps again until the background's next start");
        }
    }

    /// <summary>Settings that hold no settings stay that way until a person resets them, so no start looks at them twice.</summary>
    [Test]
    public async Task AStartThatFindsNoSettingsInTheirFileDoesNotLookAgain()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-broken-settings");
        using var data = await ScratchDirectory.CreateAsync("follow-broken-settings-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var clock = new ManualClock();

        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance, clock);

        await File.WriteAllTextAsync(following.Settings.Where, "{ \"apps\": ");

        var start = following.FollowAfterStartingAsync();

        await WaitUntilAsync(() => clock.TimersCreated > 0 || start.IsCompleted, "the start's pass neither ended nor waited for another try");
        await Assert.That(clock.TimersCreated).IsEqualTo(0);
        await Assert.That((await start).NotFollowed).IsNotNull();
        await Assert.That(string.Join(" ", tool.Verbs)).IsEmpty();
    }

    /// <summary>
    /// A change on the page is saved also when an app does not answer in time. The app is looked at again after ten
    /// minutes, because the next start can be days away, and what is saved by then decides.
    /// </summary>
    /// <param name="turnedBack">Whether the person turns the switch back before that.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AChangeThatAnAppMissedIsMadeAgainAndANewerChoiceWins(bool turnedBack)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-change-again");
        using var data = await ScratchDirectory.CreateAsync("follow-change-again-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();
        var clock = new ManualClock();

        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance, clock);

        _ = await following.FollowAfterStartingAsync().WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(tool.UserEntry(TestApps.Codex.Key)).IsEqualTo(server);

        _ = tool.OutOfTime.Add(TestApps.Codex.Key);

        var changed = await following.ChangeAsync(static settings => settings.With(TestApps.Codex.Key, on: false));

        await Assert.That(changed.TryAgain).IsTrue();
        await Assert.That(tool.UserEntry(TestApps.Codex.Key)).IsEqualTo(server);
        await Assert.That((await following.Settings.ReadAsync()).Settings!.ToTakeOut.Contains(TestApps.Codex.Key)).IsTrue();
        await Assert.That(clock.TimersCreated).IsEqualTo(1).Because("nothing looks at the app again until the background's next start");
        await Assert.That(clock.UntilTheNewestTimerFires()).IsEqualTo(TimeSpan.FromMinutes(10));

        tool.OutOfTime.Clear();

        if (turnedBack)
        {
            _ = await following.ChangeAsync(static settings => settings.With(TestApps.Codex.Key, on: true));
        }

        var before = following.Last;

        await TestFiles.WaitUntilOthersLetGoAsync(following.Settings.Where);
        clock.Advance(TimeSpan.FromMinutes(10));

        await WaitUntilAsync(() => !ReferenceEquals(following.Last, before), "no later look was made");
        await Assert.That(following.Last!.TryAgain).IsFalse();
        await Assert.That(tool.UserEntry(TestApps.Codex.Key)).IsEqualTo(turnedBack ? server : null);
        await Assert.That((await following.Settings.ReadAsync()).Settings!.ToTakeOut.Count).IsEqualTo(0);
        await Assert.That(clock.TimersCreated).IsEqualTo(1);
    }

    /// <summary>
    /// A stop can come while BrowserAI writes down that an entry still has to be taken out, or while it reads its own
    /// program before a run. No run starts after it, because the stop would wait for that run.
    /// </summary>
    [Test]
    public async Task AStopRightBeforeARunKeepsThatRunFromStarting()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-stop-between");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var noCodex = RegistrationSettings.Defaults.With(TestApps.Codex.Key, on: false);

        // While the removal is written down: what the register did counts, and the removal is still owed.
        var tool = new FakeRegisterAi();
        var isStopping = false;

        tool.Register(TestApps.Codex.Key, server);

        var pass = await runAsync(tool, noCodex with { ToTakeOut = noCodex.ToTakeOut.Clear() }, () => isStopping ? "stop" : null, _ =>
        {
            isStopping = true;
            return Task.FromResult(true);
        });

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe register");
        await Assert.That(tool.UserEntry(TestApps.Codex.Key)).IsEqualTo(server);
        await Assert.That(pass.Removals![TestApps.Codex.Key]).IsTrue();
        await Assert.That(pass.ChangedNothing).IsFalse();
        await Assert.That(pass.Clients.Single(static client => client.Key == TestApps.ClaudeCode.Key).Report.IsWhatWasAskedFor).IsTrue();

        // Between the first look at a stop and the run after it.
        var asked = 0;

        tool = new FakeRegisterAi();
        pass = await runAsync(tool, noCodex, () => asked++ is 0 ? null : "stop");

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("describe");
        await Assert.That(pass.Stopped).IsTrue();

        // Where one run does it all.
        tool = new FakeRegisterAi();
        pass = await runAsync(tool, RegistrationSettings.Defaults, static () => "stop");

        await Assert.That(string.Join(" ", tool.Verbs)).IsEmpty();
        await Assert.That(pass.Stopped).IsTrue();

        // Where the reading of the program came before the first run.
        tool = new FakeRegisterAi();
        pass = await runAsync(tool, noCodex, static () => "stop");

        await Assert.That(string.Join(" ", tool.Verbs)).IsEmpty();
        await Assert.That(pass.Stopped).IsTrue();

        // While another program has BrowserAI's own open, so that the reading of it takes a while. The stop comes after
        // the run was asked for and before that program lets go.
        var mayRun = true;
        Task<RegistrationPass> reading;

        tool = new FakeRegisterAi();

        await using (await TestFiles.OpenAloneAsync(server, FileAccess.Read))
        {
            reading = runAsync(tool, RegistrationSettings.Defaults, () => mayRun ? null : "stop");
            mayRun = false;
        }

        pass = await reading;

        await Assert.That(string.Join(" ", tool.Verbs)).IsEmpty().Because("the stop came while the program was read");
        await Assert.That(pass.Stopped).IsTrue();

        Task<RegistrationPass> runAsync(FakeRegisterAi over, RegistrationSettings settings, Func<string?> stopped, Func<IReadOnlyList<string>, Task<bool>>? note = null) =>
            RegistrationRuns.RegisterAsync(settings, RegistrationIntent.Start, image, over, [], NullLogger.Instance, within: null, stopped, note: note);
    }

    /// <summary>
    /// A pass reads the arguments that the install saved with its sign-in task, and waits for a program that has that file
    /// open. A background that is stopped meanwhile starts no RegisterAI any more, because its stop would wait for that run.
    /// </summary>
    [Test]
    public async Task AStopWhileThePassWaitsForTheSavedTaskStartsNoRun()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-stop-saved-task");
        using var data = await ScratchDirectory.CreateAsync("follow-stop-saved-task-data");
        using var stop = new CancellationTokenSource();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var clock = new StandingClock();
        var saved = Path.Combine(install.Path, SignInTask.SavedDefinitionFileName);
        Task<FollowOutcome> pass;

        await File.WriteAllTextAsync(saved, "<Task />");

        await using (await TestFiles.OpenAloneAsync(saved, FileAccess.Read))
        {
            pass = SettingsRegistration.FollowAsync(RegistrationIntent.Start, image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance, clock, stop.Token);

            await WaitUntilAsync(() => clock.Waits > 0 || pass.IsCompleted, "the pass neither ended nor waited for the saved task");
            await stop.CancelAsync();
        }

        var outcome = await pass.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEmpty().Because("the stop came before the run");
        await Assert.That(outcome.NotFollowed).Contains("is stopping");
    }

    /// <summary>What an app answered itself it answers again, so a start asks it once.</summary>
    [Test]
    [Arguments("a program that refuses")]
    [Arguments("a program that refuses its second command")]
    [Arguments("an entry of another server")]
    [Arguments("settings that cannot be read")]
    public async Task AnAppThatRefusedIsNotAskedAgainByTheSameStart(string what)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-refused");
        using var data = await ScratchDirectory.CreateAsync("follow-refused-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var clock = new ManualClock();

        switch (what)
        {
            case "a program that refuses":
                _ = tool.Failing.Add(TestApps.Codex.Key);
                break;

            case "a program that refuses its second command":
                _ = tool.Failing.Add(TestApps.Codex.Key);
                _ = tool.InTheSecondCommand.Add(TestApps.Codex.Key);
                break;

            case "an entry of another server":
                tool.Register(TestApps.Codex.Key, @"D:\someone\else\server.exe");
                break;

            default:
                _ = tool.Unreadable.Add(TestApps.Codex.Key);
                break;
        }

        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance, clock);

        var start = following.FollowAfterStartingAsync();

        await WaitUntilAsync(() => clock.TimersCreated > 0 || start.IsCompleted, "the start's pass neither ended nor waited for another try");

        await Assert.That(clock.TimersCreated).IsEqualTo(0);
        await Assert.That((await start).For(TestApps.Codex.Key)!.Report.IsWhatWasAskedFor).IsFalse();
        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("register");
    }

    /// <summary>A stop does not wait for the next try, which can be hours away.</summary>
    [Test]
    public async Task AStopEndsTheWaitForTheNextTryAtOnce()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-again-stop");
        using var data = await ScratchDirectory.CreateAsync("follow-again-stop-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var clock = new ManualClock();

        _ = tool.OutOfTime.Add(TestApps.Codex.Key);

        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance, clock);

        var start = following.FollowAfterStartingAsync();

        await WaitUntilAsync(() => clock.TimersCreated is 1 || start.IsCompleted, "the start's pass neither ended nor waited for another try");
        await Assert.That(start.IsCompleted).IsFalse();

        await following.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);

        var outcome = await start.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.TryAgain).IsTrue();
        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("register");
    }

    /// <summary>What a pass logs that changed nothing.</summary>
    private const string InStepLine = "RegisterAI had nothing to change in any AI app (Start), so nothing was written.";

    /// <summary>A RegisterAI in which every app of the suite has an entry that names <paramref name="server"/>.</summary>
    private static FakeRegisterAi Registered(string server)
    {
        var tool = new FakeRegisterAi();

        foreach (var app in TestApps.All)
        {
            tool.Register(app.Key, server);
        }

        return tool;
    }

    /// <summary>Runs one pass the way the background does, against a scratch install.</summary>
    private static Task<FollowOutcome> FollowAsync(RegistrationIntent intent, string image, IRegisterAi tool, string dataRoot, ILogger? logger = null) =>
        SettingsRegistration.FollowAsync(intent, image, tool, dataRoot, ScratchLogonTasks.AppId, Version, logger ?? NullLogger.Instance);

    /// <summary>
    /// Runs one hook the way Velopack does, against a scratch install, a scratch PATH and a scratch scheduler, and with all
    /// the time it needs.
    /// </summary>
    private static Task<HookOutcome> HookAsync(RegistrationIntent intent, string image, IRegisterAi tool, string dataRoot) =>
        HookRegistration.RunAsync(
            intent,
            Version,
            image,
            tool,
            new LocalAppDataPaths(dataRoot),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            clock: new StandingClock()).WaitAsync(TestDefaults.InProcessHang);

    /// <summary>The install hook, with something that happens on the PC at its folder links.</summary>
    private static Task<HookOutcome> InstallHookAsync(string image, IRegisterAi tool, string dataRoot, Func<TimeSpan> elapsed, Action<string>? atTheFolderLinks = null, TimeProvider? clock = null) =>
        HookRegistration.RunAsync(
            RegistrationIntent.Install,
            Version,
            image,
            tool,
            new LocalAppDataPaths(dataRoot),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            linkScheme: (_, root) =>
            {
                atTheFolderLinks?.Invoke(root);
                return "made";
            },
            elapsed: elapsed,
            clock: clock ?? new StandingClock()).WaitAsync(TestDefaults.InProcessHang);

    /// <summary>The install hook whose registering took all of its time, so that it waits for nothing any more.</summary>
    private static Task<HookOutcome> SlowInstallHookAsync(string image, IRegisterAi tool, Func<List<string>> verbs, string dataRoot, Action<string>? atTheFolderLinks = null, TimeProvider? clock = null) =>
        InstallHookAsync(
            image,
            tool,
            dataRoot,
            () => verbs().Contains("register") ? ProcessBounds.VelopackInstallHookLimit - ProcessBounds.HookMargin : TimeSpan.Zero,
            atTheFolderLinks,
            clock);

    /// <summary>A program that reads a file and keeps others from replacing it meanwhile.</summary>
    private static FileStream OpenForReading(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, FileOptions.Asynchronous);

    /// <summary>What the record says of one app, as text; empty for nothing.</summary>
    private static async Task<string> RecordedAsync(string dataRoot, string app, string property)
    {
        using var record = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(RegistrationRecord.PathFor(dataRoot)));

        return record.RootElement.GetProperty("clients").EnumerateArray().Single(client => client.GetProperty("key").GetString() == app).GetProperty(property).ToString();
    }

    /// <summary>A RegisterAI before each of whose runs something happens on the PC.</summary>
    /// <param name="inner">The RegisterAI that answers.</param>
    /// <param name="happens">What happens, handed the verb of the run.</param>
    private sealed class BeforeEachRun(FakeRegisterAi inner, Func<string, Task> happens) : IRegisterAi
    {
        /// <inheritdoc/>
        public string Executable => inner.Executable;

        /// <inheritdoc/>
        public async Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
        {
            await happens(arguments[0]).ConfigureAwait(false);

            return await inner.RunAsync(arguments, budget).ConfigureAwait(false);
        }
    }

    /// <summary>A RegisterAI whose runs take a given time by a clock that nothing else moves.</summary>
    private sealed class TimedRegisterAi(FakeRegisterAi inner, TimeSpan describe, TimeSpan register) : IRegisterAi
    {
        public FakeRegisterAi Inner { get; } = inner;

        /// <summary>The clock that the runs move.</summary>
        public ManualClock Clock { get; } = new();

        /// <inheritdoc/>
        public string Executable => Inner.Executable;

        /// <inheritdoc/>
        public async Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
        {
            Clock.Advance(arguments[0] switch { "describe" => describe, "register" => register, _ => TimeSpan.Zero });

            return await Inner.RunAsync(arguments, budget).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A RegisterAI whose first run waits until it is released, and which counts the runs under way at once.
    /// </summary>
    private sealed class HeldRegisterAi(FakeRegisterAi inner) : IRegisterAi
    {
        private int _running;
        private int _mostAtOnce;
        private int _runs;

        public FakeRegisterAi Inner { get; } = inner;

        /// <summary>Set when the first run has begun.</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Lets the first run go on.</summary>
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

        /// <inheritdoc/>
        public string Executable => Inner.Executable;

        /// <inheritdoc/>
        public async Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
        {
            var now = Interlocked.Increment(ref _running);

            InterlockedMax(ref _mostAtOnce, now);

            try
            {
                if (Interlocked.Increment(ref _runs) is 1)
                {
                    Entered.SetResult();
                    await Release.Task.ConfigureAwait(false);
                }

                return await Inner.RunAsync(arguments, budget).ConfigureAwait(false);
            }
            finally
            {
                _ = Interlocked.Decrement(ref _running);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            var seen = Volatile.Read(ref target);

            while (value > seen)
            {
                var was = Interlocked.CompareExchange(ref target, value, seen);

                if (was == seen)
                {
                    return;
                }

                seen = was;
            }
        }
    }
}
