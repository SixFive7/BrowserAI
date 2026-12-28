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
/// <c>register</c> that names no app, and a person's switch on the page is followed the same way,
/// one pass at a time. Where a person switched an app off, the same one <c>register</c> leaves it out,
/// and what it still has of ours an <c>unregister</c> takes out after it.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's words of 2026-12-15, verbatim:</b> <i>"229 I want registration (if
/// enabled in the browserai settings and by default it is) to make sure the registration is
/// re-done if need be on every install, update and launch so that it follows the settings as set
/// in browserai."</i> <b>And of 2026-12-21, verbatim:</b> <i>"231 I want this true for everything
/// RegisterAI registers. All mcp servers all tools, all projects."</i> and <i>"232b - again, for
/// every tool from every mcp on every harness for every llm registerd by RegisterAI."</i>
/// </para>
/// <para>
/// <b>And of 2026-12-26, verbatim:</b> <i>"15 I want both browserai and outlookai to register the
/// default registerai way (all harnesses no specific timeouts) by default. Only if the user goes
/// into the gui of either browserai or outlookai and there specify a specific harness to be
/// enabled/disabled do I want these apps to use the advanced registerai options to set that."</i>
/// <i>Until that day every pass read all apps first, judged each one here, and remembered an
/// approval an app had not kept; the arms over that judgement and that memory went with them.</i>
/// </para>
/// <para>
/// <b>Every arm drives the product's <see cref="SettingsRegistration"/>,
/// <see cref="SettingsFollower"/> or install and uninstall hooks over <see cref="FakeRegisterAi"/></b>, which decides the
/// approval the way RegisterAI 1.0.0 does, against a scratch install and a scratch data root,
/// so no client and no RegisterAI is started. Each arm was watched red against the tree with
/// the behaviour it holds taken out; its remarks say how.
/// </para>
/// </remarks>
internal sealed class SettingsRegistrationTests
{
    /// <summary>The version every arm's passes run as.</summary>
    private const string Version = "9.9.9";

    /// <summary>
    /// A first start with nothing set up sets up every app RegisterAI knows, one nobody has heard
    /// of included, in one run that names no app and gives none a time limit; and with the approval
    /// switch never used it hands RegisterAI no approval option, so RegisterAI's own default
    /// approves the tools where it can.
    /// </summary>
    /// <remarks>
    /// Red against the pass as it was, which read every app first and then named the ones that
    /// differed: a <c>status</c> ran before the <c>register</c>. <i>Corrected 2026-12-26 (previously
    /// <c>AFreshStartSetsUpEveryClientAndLeavesTheApprovalToRegisterAisDefault</c>, "in one run of
    /// RegisterAI, after one read")</i>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFreshStartSetsUpEveryAppInOneRunThatNamesNoneAndLeavesTheApprovalToRegisterAisDefault()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-fresh");
        using var data = await ScratchDirectory.CreateAsync("follow-fresh-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Knows.Add(TestApps.UnheardHarness);

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(outcome.Wrote).IsTrue();

        // The whole command line, so that nothing is in it that this does not say.
        await Assert.That(string.Join(" | ", tool.Calls.Single()))
            .IsEqualTo($"register | --name | browserai | --owned-root | {install.Path} | --timeout | 30 | -- | {server} | {Program.McpArgument}");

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

    /// <summary>
    /// A start that changed nothing says nothing: one run of RegisterAI and one line in the log,
    /// and no record, no settings and no client's entry written.
    /// </summary>
    /// <remarks>
    /// Red against the pass with its early return taken out: the second start wrote the record
    /// again, with nothing changed. <i>Corrected 2026-12-26 (previously one <c>status</c> and no
    /// <c>register</c>)</i>: RegisterAI writes only what differs, so the register is the look.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>
    /// A PC with none of the apps is no problem either: nothing is written, and the log says it
    /// once, as a warning, in the place of the line for a start that changed nothing.
    /// </summary>
    /// <remarks>Red against a pass that took RegisterAI's exit code 5 for something to say: the record was written at every start.</remarks>
    /// <returns>The assertion task.</returns>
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
    /// An entry that names a program that is not there is said, although RegisterAI kept it and
    /// ended with exit code 0: at the start, in the record, and as something that is not as asked.
    /// </summary>
    /// <remarks>
    /// RegisterAI's own rule for a caller at every start, since 1.0.0. Red against a pass that
    /// judged by the exit code and the action alone: it wrote nothing.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// The approval switched on is asked for on every register and replaces a stricter word the
    /// entry holds; never used leaves a word a person wrote as it is.
    /// </summary>
    /// <remarks>
    /// Red against a registrar that handed RegisterAI no word for the switch on: an entry of
    /// ours reading <c>prompt</c> was left as it was. <i>Added 2026-12-25 by
    /// addition</i>: Claude Code with an ask rule of a person's for BrowserAI alone, which
    /// RegisterAI 1.0.0 reads as <c>ask</c> and takes out under <c>approve</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// The switch reaches Claude Code on its own, on and off, at an install, at a launch and at
    /// the first start of a newer BrowserAI, whose update hook sets nothing up: each register
    /// carries the option, and the approval in Claude Code's settings reads as the switch says.
    /// </summary>
    /// <param name="on">Whether the switch is on.</param>
    /// <remarks>
    /// <b>Added 2026-12-25 for RegisterAI 1.0.0</b>, the first that sets an approval for Claude
    /// Code; until it the option had nothing to do there. Codex is switched off, so that every
    /// register names the other apps. Red against a registrar that handed the option on only in a run
    /// that names Codex: the install's register carried none.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>
    /// The approval switched off is taken away with <c>unset</c>, and the next start finds the
    /// entry as the settings say and does not bring it back.
    /// </summary>
    /// <remarks>
    /// Red against the pass handing RegisterAI no word for the switch off: its register carried
    /// no approval option.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // An app with no setting for it runs the tools without asking all the same, and says so:
        // no problem of its own, since RegisterAI ended with exit code 0.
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
    /// The switch turned off takes BrowserAI's rule out of Claude Code's settings also where a
    /// rule of the person's hides it, so that Claude Code asks again once theirs goes; a start
    /// under the switch off then changes nothing for either rule.
    /// </summary>
    /// <param name="denied">Whether the person's rule is a deny rule, or an ask rule for every server.</param>
    /// <remarks>
    /// <b>Added 2026-12-25 for RegisterAI 1.0.0</b>, whose one word names the rule that wins and
    /// never a rule behind it. Red against the pass that took <c>deny</c> and <c>ask</c> under the
    /// switch off for settings that follow it: the change left the rule in.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A settings.json of Claude Code's that could not be written, or not read, is asked for again
    /// at every start until it can, and each pass says why in RegisterAI's words, in its report,
    /// its record and one line of the log.
    /// </summary>
    /// <param name="readable">Whether the file could be read, and only a write failed.</param>
    /// <remarks>
    /// <b>Added 2026-12-25 for RegisterAI 1.0.0</b>, whose advice <c>settings-not-set</c>
    /// says it, and since 2026-12-26 its exit code 6 and its <c>error</c> as well, so it is not
    /// what was asked for (<i>previously it was, with the advice beside it</i>). Red against a
    /// report that took the entry for the whole of what was asked: the pass read as done.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// An approval that could not be taken out of Claude Code's settings with BrowserAI's entry is
    /// said, by an app switched off and by an uninstall that found no entry any more, in the report
    /// and as a warning in the log.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-25 for RegisterAI 1.0.0</b>: while the rule stays, Claude Code runs the
    /// tools of any server named browserai without asking. Red against the registrar that said
    /// only that the entry was removed, and that there was none.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The control: once the file can be written, an uninstall takes the rule out and says nothing of it.
        tool.Claude.WriteProblem = null;

        uninstalled = await HookAsync(RegistrationIntent.Uninstall, image, tool, data.Path);

        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(uninstalled.For("claude-code").Detail).DoesNotContain("could not be taken out");
    }

    /// <summary>
    /// An app switched off is left out of the one register, which names no other app, and loses
    /// BrowserAI's own entry after it; the next start leaves it out again and says nothing; switched
    /// on again, it is set up again in the call that names no app.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's words of 2026-12-27, verbatim:</b> <i>"16b"</i>: a register never removes
    /// anything, and BrowserAI takes the entry out itself. Red against a register without the option,
    /// which set the app up again, against a pass that made no <c>unregister</c>, which left the
    /// entry, and against one that counted an app left out as a change, whose next start wrote.
    /// <i>Corrected 2026-12-27 (previously a <c>status</c>, then a register that named every app that
    /// is on)</i>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnAppSwitchedOffLosesItsEntryAndTheNextStartLeavesItOut()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off");
        using var data = await ScratchDirectory.CreateAsync("follow-off-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Knows.Add(TestApps.UnheardHarness);

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        var file = RegistrationSettingsFile.In(data.Path);

        await file.WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        var calls = tool.Calls.Count;
        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        // The three command lines whole, so that nothing is in them that this does not say.
        await Assert.That(string.Join(" || ", tool.Calls.Skip(calls).Select(static call => string.Join(" | ", call)))).IsEqualTo(
            "describe"
            + $" || register | --name | browserai | --except-harness | codex | --owned-root | {install.Path} | --timeout | 30 | -- | {server} | {Program.McpArgument}"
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

    /// <summary>
    /// With every app switched off, the one register leaves every one of them out and writes nothing,
    /// and one <c>unregister</c> that names them takes each entry of ours out, one whose program is
    /// gone included.
    /// </summary>
    /// <remarks>
    /// <i>Corrected 2026-12-27 (previously <c>WithEveryAppSwitchedOffNoRegisterRunsAtAll</c>)</i>: the
    /// register says of each app whether an entry of ours is there. Red against a register that left
    /// the first one out alone: the others were set up again. The registrar's own half stays: a list
    /// of no apps is never the call that names none, which is the call for all of them.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The registrar's own half: no apps is no run, and never a success of everything.
        var nothing = await McpRegistrar.ApplyAsync([], RegistrationIntent.Settings, image, tool, NullLogger.Instance);

        await Assert.That(nothing.Clients).IsEmpty();
        await Assert.That(tool.Calls.Count).IsEqualTo(3);
    }

    /// <summary>
    /// Where an app is switched off and RegisterAI does not say which apps it knows, nothing is
    /// changed and that is said: the call that leaves nothing out would set up the one that is off.
    /// </summary>
    /// <param name="exitCode">How the run that was asked ended, or <see langword="null"/> when it did not.</param>
    /// <param name="output">What it printed.</param>
    /// <param name="failure">Why it did not start, or <see langword="null"/>.</param>
    /// <param name="reason">What is said of it.</param>
    /// <remarks>
    /// Red against runs that fell back to the default call: every app was set up, the one that is
    /// off included. The stand-in answers every other run, so that such a call would have written.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The removal the switch asked for is still to be made.
        await Assert.That(string.Join(" ", (await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.ToTakeOut)).IsEqualTo("codex");

        using var record = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(RegistrationRecord.PathFor(data.Path)));

        await Assert.That(record.RootElement.GetProperty("problem").GetString()).IsEqualTo(outcome.Problem);
    }

    /// <summary>
    /// A removal that failed is made again at the next start, with what RegisterAI said of it each
    /// time, and once it is done a start says nothing.
    /// </summary>
    /// <remarks>
    /// Red against runs that made the <c>unregister</c> only when the switch was used, by a pass that
    /// left it out at a start: the entry stayed.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// An app that is switched off and holds another program's entry is left alone and said to do so:
    /// no <c>unregister</c> runs, no refusal is in the record, and the start after it has nothing to
    /// say. One that comes there between the two runs is no refusal either.
    /// </summary>
    /// <remarks>
    /// Red against runs that made the <c>unregister</c> for every app left out, whatever is there:
    /// RegisterAI refuses another program's entry, and that refusal stood in the record at every start.
    /// <i>Corrected 2026-12-27 (previously the first start wrote nothing)</i>: since that day a switch
    /// that goes off is owed one removal, and the pass that finds there is none to make says so, in the
    /// settings and the record. Red against that removal kept for ever, and against the refusal of
    /// the entry that came in between.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A switch that goes off is followed by one <c>unregister</c> that names that app alone,
    /// whatever is read there: an approval that stayed when an entry went goes with it. No later
    /// start makes one, and what a person writes there afterwards stays.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-27.</b> RegisterAI's reading says whether an entry is there and not whether an
    /// approval is, and an approval without an entry covers any server named browserai. Red against
    /// runs that made the <c>unregister</c> only where an entry was read: the approval stayed; against
    /// runs that made one for every app that is off: Codex was named too; and against one at every
    /// start: the rule the person wrote was taken out.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASwitchThatGoesOffIsFollowedByOneUnregisterWhateverIsReadThere()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off-once");
        using var data = await ScratchDirectory.CreateAsync("follow-off-once-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var file = RegistrationSettingsFile.In(data.Path);

        // Codex went off before; Claude Code has an approval, and an entry in no state but gone.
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

        // The person's own rule, written since: a start leaves it, and so does the switch turned off again.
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
    /// A removal RegisterAI answered with exit code 6, the entry gone and an approval left, is made
    /// again at every start and at an install until it is done, says so each time, and is made no
    /// more after that.
    /// </summary>
    /// <param name="intent">What runs the next pass: a start, or the install hook.</param>
    /// <param name="readable">Whether the app's settings file can be read, or only not written.</param>
    /// <remarks>
    /// <b>Added 2026-12-27.</b> Red against runs that made the <c>unregister</c> only where an entry
    /// was read, whose next start said that nothing was to be done; against a pass that did not write
    /// down that it was done, whose every later start made another; and against one that kept quiet
    /// about the repair, whose record still named it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A removal RegisterAI answered with exit code 1 although the entry is gone is made again at the
    /// next start too, and that one takes out the approval the first left.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-27</b>, from the guide for installers of RegisterAI 1.0.0, which names exit code 1
    /// beside 6: the entry can be gone then, and its approval still there. BrowserAI made it again
    /// before the guide said so, and nothing held that. Red against a pass that counted a removal
    /// answered with exit code 1 as made. <i>RegisterAI 1.0.1, the same day, answers 0 and takes the
    /// approval out where Claude Code was stopped after its write; its guide still names 1, which one
    /// run for two apps ends with when the other app's file cannot be written.</i>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// That a removal is still to be made is in the settings with its switch: written with the switch
    /// that goes off, gone with the one that goes on, kept by a file nobody could write, and read as
    /// nothing where the file holds it in another form.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-27.</b> Red against a reader that called such a file unusable, which kept every
    /// app from being set up for it, and against a pass that wrote back the settings it had read
    /// when it began.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A switch written while the pass runs stays, and the pass writes its own part into it.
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

        // A file that cannot be written: said in the log, and the next start makes the removal once more.
        await file.WriteAsync(off);
        tool.Register("codex", InstalledLayout.ServerIn(install.Path));

        using var log = new CapturingLoggerProvider();

        File.SetAttributes(file.Where, FileAttributes.ReadOnly);

        try
        {
            var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

            await Assert.That(outcome.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Unregistered);
            await Assert.That(log.Logged("could not write into")).IsTrue();
        }
        finally
        {
            File.SetAttributes(file.Where, FileAttributes.Normal);
        }

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(tool.Verbs[^1]).IsEqualTo("unregister");
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
    }

    /// <summary>
    /// An id in the settings that RegisterAI does not know is kept, is never handed to RegisterAI,
    /// and leaves the call the one that names no app; one it does know, beside it, is left out.
    /// </summary>
    /// <remarks>
    /// The settings outlive an app and a RegisterAI: an update may bring one that knows the app
    /// again. Red against runs that passed every switched-off id of the file: RegisterAI refuses an
    /// id it does not know, so no app was set up at all.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
            .IsEqualTo($"register | --name | browserai | --owned-root | {install.Path} | --tool-approval | approve | --timeout | 30 | -- | {InstalledLayout.ServerIn(install.Path)} | {Program.McpArgument}");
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
    /// The runs a switched-off app costs share the install hook's one budget: each is given what
    /// the runs before it left, and one with nothing left is not started and says so.
    /// </summary>
    /// <remarks>
    /// Red against runs that each got the whole budget: Velopack ends the hook at its limit,
    /// whatever its runs were promised. <i>By a clock that moves only while a run is under way, since
    /// 2026-12-27 (previously by runs that each took a tenth of a second)</i>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A budget the first run uses up: the rest is not started, and it is said.
        var late = new TimedRegisterAi(Registered(server), describe: budget.Timeout, register: TimeSpan.Zero);
        var pass = await RegistrationRuns.RegisterAsync(settings, RegistrationIntent.Install, image, late, [], NullLogger.Instance, budget, clock: late.Clock);

        await Assert.That(string.Join(" ", late.Inner.Verbs)).IsEqualTo("describe");
        await Assert.That(pass.IsWhatWasAskedFor).IsFalse();
        await Assert.That(pass.Problem).Contains("BrowserAI's next start does the rest");

        // One the register uses up: the entry stays, that is said of that app, and nothing of it is quiet.
        var spent = new TimedRegisterAi(Registered(server), describe: TimeSpan.Zero, register: budget.Timeout);
        var left = await RegistrationRuns.RegisterAsync(settings, RegistrationIntent.Install, image, spent, [], NullLogger.Instance, budget, clock: spent.Clock);

        await Assert.That(string.Join(" ", spent.Inner.Verbs)).IsEqualTo("describe register");
        await Assert.That(left.ChangedNothing).IsFalse();
        await Assert.That(left.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Failed);
        await Assert.That(left.For(TestApps.Codex).Detail).IsEqualTo("BrowserAI is switched off for Codex, and its entry there was not removed. This set-up ran out of time, so BrowserAI's next start does the rest.");
        await Assert.That(left.For(TestApps.ClaudeCode).IsWhatWasAskedFor).IsTrue();

        // And what is left after a wait, by itself.
        await Assert.That(RegistrationBudget.Install.After(TimeSpan.Zero)).IsEqualTo(RegistrationBudget.Install);
        await Assert.That(RegistrationBudget.Install.After(RegistrationBudget.Install.Wait)).IsNull();
        await Assert.That(RegistrationBudget.Install.After(TimeSpan.FromSeconds(5))!.Wait).IsEqualTo(RegistrationBudget.Install.Wait - TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// A stop, or an uninstall, that begins while the register runs keeps the removal after it from
    /// starting: the entry stays, that is said, and the next start takes it out.
    /// </summary>
    /// <param name="state">What the app has: an entry of ours, one nobody could read, or none, where an approval may still be left.</param>
    /// <remarks>
    /// Red against runs that asked only before the register: the <c>unregister</c> ran after the stop.
    /// Since 2026-12-27 it is also still to be made afterwards; red against runs that took every app
    /// they had looked at for done.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// An entry that is not this install's, a configuration that cannot be read and an app that is
    /// not found are left as they are, switched on or off, and the first two are said at every
    /// start while the app is on, in the record and the log.
    /// </summary>
    /// <remarks>
    /// Red against runs that took every app switched off for one with an entry of ours: the other
    /// install's entry was named in an <c>unregister</c>. <i>Corrected
    /// 2026-12-26 (previously nothing but a <c>status</c> ran, and nothing was written)</i>:
    /// RegisterAI refuses what it may not touch, and that refusal is what is said. <i>Corrected
    /// 2026-12-27 (previously an app that could not be read was not named in an <c>unregister</c>
    /// either)</i>: it may hold an entry of ours, so its removal is asked for, and refused with the reason.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The app that is not there was switched off as well, so it is asked for once: RegisterAI says that it is not there.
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

    /// <summary>
    /// An approval an app does not keep, or that cannot be read back, is asked for at every start
    /// and said each time: the entry is there, and it is not all that was asked for.
    /// </summary>
    /// <param name="readBack">Whether the approval could be read after the write.</param>
    /// <remarks>
    /// <i>Corrected 2026-12-26 (previously
    /// <c>AnApprovalAClientDoesNotKeepIsAskedForOnceUntilTheClientChanges</c> and
    /// <c>AnApprovalThatCouldNotBeReadBackIsRememberedByWhatTheEntryReadBefore</c>, over a memory in
    /// the record that kept the next start from asking)</i>. Asking cost a start of that app then;
    /// RegisterAI 1.0.0 answers a run that changes nothing in under a second. Red against a pass
    /// that did not say it: RegisterAI's exit code 6 read as done.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A deny rule of a person's that wins over the approval is RegisterAI's advice and no
    /// problem: the pass that wrote BrowserAI's rule behind it says so, and a later start, which
    /// changes nothing, says nothing and never that every app follows the settings.
    /// </summary>
    /// <remarks>
    /// <i>Corrected 2026-12-26 (previously
    /// <c>AStartAfterAnApprovalWasNotKeptSaysWhatTheEntryReadsAndNeverThatEveryEntryFollows</c>, whose
    /// second start named Claude Code and what its entry reads)</i>. What the entry reads is on the
    /// page, at every reading, and a start that changed nothing says nothing by RegisterAI's own
    /// rule. Red against the log line that said every app's entry follows BrowserAI's settings.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// Settings that cannot be read change nothing: no RegisterAI is started, the file is left
    /// as it is, and the outcome says why.
    /// </summary>
    /// <remarks>
    /// Red against a reader that took such a file for the defaults: the start ran RegisterAI.
    /// <i>Added 2026-12-28 by addition:</i> a file with nothing in it and one of NUL bytes, which
    /// are the two shapes a write that never reached the disk leaves. Both were refused before
    /// that day as well.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>
    /// A start while an uninstall is under way starts no RegisterAI at all, and nor does a pass
    /// asked for after the background began to stop.
    /// </summary>
    /// <remarks>
    /// Red against the pass that did not look for the uninstall's marker: it ran RegisterAI in
    /// an install being taken away.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A build that is not installed sets up and removes nothing at its start, and starts no
    /// RegisterAI to read either. A background the suite starts from the published slice is such
    /// a build, so its start's pass leaves every app's settings alone, the person's own included.
    /// </summary>
    /// <remarks>
    /// Red against a pass that read the apps before it judged the image: RegisterAI was asked
    /// for their status from a folder that is no install.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABuildThatIsNotInstalledFollowsNothingAndStartsNoRegisterAi()
    {
        using var build = await ScratchDirectory.CreateAsync("follow-not-installed");
        using var data = await ScratchDirectory.CreateAsync("follow-not-installed-data");

        // Where a publish puts the one executable, which is no install's current folder.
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
    /// The install hook follows the settings: it sets up the apps they switch on, with the
    /// approval they ask for, and takes the entry out of an app switched off. The
    /// uninstall hook marks its root before anything else, a start then sets up and removes
    /// nothing, and an install over it takes the mark away.
    /// </summary>
    /// <remarks>
    /// Red against an install hook that registered every app with the option left out: its one
    /// register named none, so the app switched off was set up; and against an uninstall hook that wrote no mark: its root had
    /// none after it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The settings are kept through the uninstall, and an install over it takes the mark away.
        await Assert.That((await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.IsSetUpIn("codex")).IsFalse();

        // An entry of ours in the app that is off, as an older BrowserAI left it, goes with the install.
        tool.Register("codex", server);

        var again = await HookAsync(RegistrationIntent.Install, image, tool, data.Path);

        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That(again.For("codex").Status).IsEqualTo(RegistrationStatus.Unregistered);

        await Assert.That(SettingsRegistration.UninstallUnderWayIn(install.Path)).IsFalse();
    }

    /// <summary>
    /// One pass runs at a time: a switch changed on the page while a start's pass reads waits
    /// for it, the two never run RegisterAI at once, and the state they end in is the last
    /// setting's.
    /// </summary>
    /// <remarks>
    /// Red against a follower without its gate: two runs of RegisterAI were under way at once.
    /// The start's first run is held until the change is seen to wait, or, with no gate, to end.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A stop ends no run of RegisterAI: it waits for the run under way, and starts no other run
    /// of the pass nor any pass after it.
    /// </summary>
    /// <remarks>
    /// <b>RegisterAI ended inside a client's start leaves that client suspended</b> (the hazard
    /// index), so a stop only keeps the next run from starting. Red against a follower whose stop
    /// did not reach the pass: the register ran after the stop.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>Waits for an event, bounded by the suite's in-process hang detector and by no number written here.</summary>
    /// <param name="condition">The event.</param>
    /// <param name="whatWentWrong">What it means when it never comes.</param>
    /// <returns>A task that completes once the event has happened.</returns>
    private static async Task WaitUntilAsync(Func<bool> condition, string whatWentWrong)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();

        while (!condition())
        {
            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new TimeoutException($"{whatWentWrong} -- after {waited.Elapsed.TotalSeconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} s.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>What a pass logs that changed nothing.</summary>
    private const string InStepLine = "RegisterAI had nothing to change in any AI app (Start), so nothing was written.";

    /// <summary>A RegisterAI in which every app of the suite's has an entry of this install's.</summary>
    /// <param name="server">The command each entry names.</param>
    /// <returns>The fake.</returns>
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

    /// <summary>Runs one hook the way Velopack does, against a scratch install, a scratch PATH and a scratch scheduler.</summary>
    private static Task<HookOutcome> HookAsync(RegistrationIntent intent, string image, IRegisterAi tool, string dataRoot) =>
        HookRegistration.RunAsync(
            intent,
            Version,
            image,
            tool,
            new LocalAppDataPaths(dataRoot),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId);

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
    /// <param name="inner">The RegisterAI that answers.</param>
    /// <param name="describe">What a <c>describe</c> takes.</param>
    /// <param name="register">What a <c>register</c> takes.</param>
    private sealed class TimedRegisterAi(FakeRegisterAi inner, TimeSpan describe, TimeSpan register) : IRegisterAi
    {
        /// <summary>The RegisterAI that answers.</summary>
        public FakeRegisterAi Inner { get; } = inner;

        /// <summary>The clock the runs move.</summary>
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
    /// A RegisterAI whose first run waits until it is released, and which counts the runs under
    /// way at once.
    /// </summary>
    /// <param name="inner">The RegisterAI that answers.</param>
    private sealed class HeldRegisterAi(FakeRegisterAi inner) : IRegisterAi
    {
        private int _running;
        private int _mostAtOnce;
        private int _runs;

        /// <summary>The RegisterAI that answers.</summary>
        public FakeRegisterAi Inner { get; } = inner;

        /// <summary>Set when the first run has begun.</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Lets the first run go on.</summary>
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The most runs that were under way at once.</summary>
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
