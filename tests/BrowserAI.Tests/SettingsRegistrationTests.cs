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
/// Every start of the background makes each client's entry what BrowserAI's settings say: it
/// reads every client first, writes only where an entry differs, and a person's switch on the
/// page is followed the same way, one pass at a time.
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
    /// A first start with nothing set up sets up every client in one run of RegisterAI, after
    /// one read, and with the approval switch never used it hands RegisterAI no approval
    /// option, so RegisterAI's own default approves the tools where it can.
    /// </summary>
    /// <remarks>
    /// Red against a pass that took a missing entry for one that follows the settings: it ran
    /// one status and wrote nothing. Claude Code's approval, a rule in its user's settings.json,
    /// is held beside Codex's since 2026-12-25, RegisterAI 1.0.0.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFreshStartSetsUpEveryClientAndLeavesTheApprovalToRegisterAisDefault()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-fresh");
        using var data = await ScratchDirectory.CreateAsync("follow-fresh-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(outcome.Wrote).IsTrue();
        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("status register");

        var register = tool.Calls[1];

        await Assert.That(FakeRegisterAi.Option(register, "--client")).IsEqualTo("all");
        await Assert.That(FakeRegisterAi.Option(register, ApprovalWords.Option)).IsNull();
        await Assert.That(register).DoesNotContain("--replace");
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
        await Assert.That(tool.Approvals.GetValueOrDefault("codex")).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Approve);

        var written = await File.ReadAllTextAsync(RegistrationRecord.PathFor(data.Path));

        await Assert.That(written).Contains("\"intent\": \"Start\"");
        await Assert.That(written.Split("\"toolApproval\": \"approve\"").Length - 1).IsEqualTo(2);
    }

    /// <summary>
    /// A start that finds every entry as the settings say starts one read and nothing else, and
    /// writes nothing: not the record, not the settings, not a client's entry.
    /// </summary>
    /// <remarks>
    /// Red against the pass with its early return taken out: the second start wrote the record
    /// again, with nothing to change.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AStartThatFindsEveryEntryAsTheSettingsSayWritesNothing()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-in-step");
        using var data = await ScratchDirectory.CreateAsync("follow-in-step-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        var record = RegistrationRecord.PathFor(data.Path);
        var bytes = await File.ReadAllBytesAsync(record);
        var writtenAt = File.GetLastWriteTimeUtc(record);
        var calls = tool.Calls.Count;

        using var log = new CapturingLoggerProvider();

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

        await Assert.That(outcome.Wrote).IsFalse();
        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status");
        await Assert.That(log.Logged(InStepLine)).IsTrue();
        await Assert.That(Convert.ToHexString(await File.ReadAllBytesAsync(record))).IsEqualTo(Convert.ToHexString(bytes));
        await Assert.That(File.GetLastWriteTimeUtc(record)).IsEqualTo(writtenAt);
        await Assert.That(File.Exists(RegistrationSettingsFile.In(data.Path).Where)).IsFalse();

        foreach (var client in outcome.Clients)
        {
            await Assert.That(client.Report.Status).IsEqualTo(RegistrationStatus.AlreadyRegistered).Because(client.Report.Detail);
        }
    }

    /// <summary>
    /// The approval switched on is asked for on every register and replaces a stricter word the
    /// entry holds; never used leaves a word a person wrote as it is.
    /// </summary>
    /// <remarks>
    /// Red against the pass with the approval's reading taken out of its judgement: an entry of
    /// ours reading <c>prompt</c> under the switch on was left as it was. <i>Added 2026-12-25 by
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
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Register("claude-code", server);
        tool.Register("codex", server);
        tool.Approvals["codex"] = "prompt";
        tool.Claude.AsksForBrowserAi = true;

        // Never used: a person's own word stays, and nothing is written.
        var left = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(left.Wrote).IsFalse();
        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("status");
        await Assert.That(tool.Approvals["codex"]).IsEqualTo("prompt");
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Ask);

        // Switched on: the word is replaced in both.
        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults with { ToolsWithoutAsking = ToolsWithoutAsking.On });

        var followed = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("status status register");

        var register = tool.Calls.Single(call => call[0] is "register");

        await Assert.That(FakeRegisterAi.Option(register, "--client")).IsEqualTo("all");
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
    /// Code; until it the option had nothing to do there. Codex is switched off, so that every run
    /// is Claude Code's alone. Red against a registrar that handed the option on only in a run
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
            RegistrationSettings.Defaults.With(RegistrationClient.Codex, on: false) with { ToolsWithoutAsking = on ? ToolsWithoutAsking.On : ToolsWithoutAsking.Off });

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
            await Assert.That(FakeRegisterAi.Option(register, "--client")).IsEqualTo("claude-code").Because(occasion);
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

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status register");

        var register = tool.Calls.Skip(calls).Single(call => call[0] is "register");

        await Assert.That(FakeRegisterAi.Option(register, ApprovalWords.Option)).IsEqualTo(ApprovalWords.Unset);
        await Assert.That(FakeRegisterAi.Option(register, "--client")).IsEqualTo("all");
        await Assert.That(tool.Approvals.ContainsKey("codex")).IsFalse();
        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(off.For("codex")!.Report.ToolApproval).IsEqualTo(ApprovalWords.None);
        await Assert.That(off.For("claude-code")!.Report.ToolApproval).IsEqualTo(ApprovalWords.None);

        calls = tool.Calls.Count;

        var next = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(next.Wrote).IsFalse();
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status");
        await Assert.That(tool.Approvals.ContainsKey("codex")).IsFalse();
        await Assert.That(tool.Claude.Allows).IsFalse();
    }

    /// <summary>
    /// The switch turned off takes BrowserAI's rule out of Claude Code's settings also where a
    /// rule of the person's hides it, so that Claude Code asks again once theirs goes; a start
    /// under the switch off then runs nothing for either rule.
    /// </summary>
    /// <param name="denied">Whether the person's rule is a deny rule, or an ask rule for every server.</param>
    /// <remarks>
    /// <b>Added 2026-12-25 for RegisterAI 1.0.0</b>, whose one word names the rule that wins and
    /// never a rule behind it. Red against the pass that took <c>deny</c> and <c>ask</c> under the
    /// switch off for settings that follow it: the change ran one status and left the rule in.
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
        tool.Claude.Allows = true;
        tool.Claude.Denies = denied;
        tool.Claude.AsksForEveryServer = !denied;

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults with { ToolsWithoutAsking = ToolsWithoutAsking.Off });

        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("status register");
        await Assert.That(FakeRegisterAi.Option(tool.Calls[^1], "--client")).IsEqualTo("claude-code");
        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(off.For("claude-code")!.Report.ToolApproval).IsEqualTo(denied ? ApprovalWords.Deny : ApprovalWords.Ask);

        var calls = tool.Calls.Count;

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status");
    }

    /// <summary>
    /// A settings.json of Claude Code's that could not be written, or not read, is asked for again
    /// at every start until it can, and each pass says why in RegisterAI's words, in its report,
    /// its record and one line of the log.
    /// </summary>
    /// <param name="readable">Whether the file could be read, and only a write failed.</param>
    /// <remarks>
    /// <b>Added 2026-12-25 for RegisterAI 1.0.0</b>, whose advice <c>claude-settings-not-set</c>
    /// says it. The causes pass: another program holds the file, or a person repairs it; and
    /// asking again starts no client, where Codex's is remembered because it starts one. Red
    /// against the pass that remembered every approval not kept, whose line said that no start
    /// asks again until something changes, and against one that took an approval nobody could
    /// read for one that follows the settings, where the first start asked nothing.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ASettingsFileOfClaudeCodesThatCouldNotBeUsedIsAskedForAgainAtEveryStart(bool readable)
    {
        using var install = await ScratchDirectory.CreateAsync("follow-claude-file");
        using var data = await ScratchDirectory.CreateAsync("follow-claude-file-data");
        using var clients = await ScratchDirectory.CreateAsync("follow-claude-file-clients");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var claude = Path.Combine(clients.Path, "claude.txt");
        var tool = new FakeRegisterAi();
        var why = readable
            ? "Claude Code's approval of this server's tools was not written: another program held the file for 2 s. The entry is registered as it reads."
            : "RegisterAI cannot tell how Claude Code approves this server's tools, and wrote nothing: it is not strict JSON. The entry is registered as it reads.";

        // Never started: a memory of what was not kept reads its size and its time.
        await File.WriteAllTextAsync(claude, "a Claude Code");

        tool.ClientPaths["claude-code"] = claude;
        tool.Register("claude-code", server);
        tool.Register("codex", server);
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

            await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status register").Because($"start {start}");
            await Assert.That(FakeRegisterAi.Option(tool.Calls[^1], "--client")).IsEqualTo("claude-code");
            await Assert.That(report.IsWhatWasAskedFor).IsTrue();
            await Assert.That(report.ToolApproval).IsEqualTo(readable ? ApprovalWords.None : null);
            await Assert.That(report.Detail).Contains(why);
            await Assert.That((await File.ReadAllTextAsync(RegistrationRecord.PathFor(data.Path))).Replace("\\u0027", "'", StringComparison.Ordinal)).Contains(why);
            await Assert.That(log.Logged($"Claude Code's entry reads '{(readable ? "none" : "nothing")}' about its approval, which is not what BrowserAI asked for (the option left out). The next start asks again. RegisterAI said: {why}")).IsTrue();
        }

        // The file can be used again: the next start sets the approval, and the one after it runs nothing.
        (tool.Claude.WriteProblem, tool.Claude.Unreadable) = (null, null);

        var settled = tool.Calls.Count;

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Approve);

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
        await Assert.That(string.Join(" ", tool.Verbs.Skip(settled))).IsEqualTo("status register status");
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
        const string Stayed = "The approval mcp__browserai__* could not be taken out of '" + FakeClaudeSettings.File + "': it is read-only. Claude Code runs the tools of a server named 'browserai' without asking until it goes.";

        using var install = await ScratchDirectory.CreateAsync("follow-rule-stays");
        using var data = await ScratchDirectory.CreateAsync("follow-rule-stays-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        tool.Claude.WriteProblem = "it is read-only";

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults.With(RegistrationClient.ClaudeCode, on: false));

        using var log = new CapturingLoggerProvider();

        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That(off.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.Unregistered);
        await Assert.That(off.For("claude-code")!.Report.Detail).Contains(Stayed);
        await Assert.That(log.Logged($"BrowserAI's entry in Claude Code is gone, and its approval is still in Claude Code's settings. RegisterAI said: {Stayed}")).IsTrue();

        var uninstalled = await HookAsync(RegistrationIntent.Uninstall, image, tool, data.Path);

        await Assert.That(uninstalled.For("claude-code").Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
        await Assert.That(uninstalled.For("claude-code").Detail).Contains(Stayed);

        // The control: once the file can be written, an uninstall takes the rule out and says nothing of it.
        tool.Claude.WriteProblem = null;

        uninstalled = await HookAsync(RegistrationIntent.Uninstall, image, tool, data.Path);

        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(uninstalled.For("claude-code").Detail).DoesNotContain("could not be taken out");
    }

    /// <summary>
    /// A client switched off loses BrowserAI's own entry, the other client's is not touched, and
    /// the next start leaves it out; switched on again, it is set up again.
    /// </summary>
    /// <remarks>
    /// Red against the pass that read every client as switched on: the entry was left in place.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClientSwitchedOffLosesItsEntryAndTheNextStartLeavesItOut()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-off");
        using var data = await ScratchDirectory.CreateAsync("follow-off-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        var file = RegistrationSettingsFile.In(data.Path);

        await file.WriteAsync(RegistrationSettings.Defaults.With(RegistrationClient.Codex, on: false));

        var calls = tool.Calls.Count;
        var off = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status unregister");

        var unregister = tool.Calls.Skip(calls).Single(call => call[0] is "unregister");

        await Assert.That(FakeRegisterAi.Option(unregister, "--client")).IsEqualTo("codex");
        await Assert.That(FakeRegisterAi.Option(unregister, ApprovalWords.Option)).IsNull();
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);
        await Assert.That(off.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Unregistered);

        calls = tool.Calls.Count;

        var next = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(next.Wrote).IsFalse();
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status");
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That(next.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.NothingToUnregister);

        await file.WriteAsync(RegistrationSettings.Defaults.With(RegistrationClient.Codex, on: true));

        _ = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
    }

    /// <summary>
    /// An entry that is not this install's, a configuration that cannot be read and a client
    /// that is not found are left as they are, switched on or off, and with nothing else to do
    /// no run that can write is started.
    /// </summary>
    /// <remarks>
    /// Red against the pass that registered every client not read as ours: a register run was
    /// started over the other install's entry. And red against the log line a pass with nothing
    /// to write gave before 2026-12-21: with another install's entry in Claude Code, it said that
    /// every client's entry follows BrowserAI's settings.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnEntryThatIsNotOursAnUnreadableConfigurationAndAMissingClientAreLeftAsTheyAre()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-left");
        using var data = await ScratchDirectory.CreateAsync("follow-left-data");
        using var elsewhere = await ScratchDirectory.CreateAsync("follow-left-other");

        var image = await InstalledLayout.CreateAsync(install.Path);

        _ = await InstalledLayout.CreateAsync(elsewhere.Path);

        var theirs = InstalledLayout.ServerIn(elsewhere.Path);
        var tool = new FakeRegisterAi();

        tool.Register("claude-code", theirs);
        tool.Unreadable.Add("codex");

        foreach (var settings in new[] { RegistrationSettings.Defaults, RegistrationSettings.Defaults.With(RegistrationClient.ClaudeCode, on: false).With(RegistrationClient.Codex, on: false) })
        {
            await RegistrationSettingsFile.In(data.Path).WriteAsync(settings);

            var calls = tool.Calls.Count;
            var outcome = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

            await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status");
            await Assert.That(outcome.Wrote).IsFalse();
            await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(theirs);
            await Assert.That(outcome.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.Refused);
        }

        tool.Unreadable.Clear();
        tool.Missing.Add("codex");

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults);

        using var log = new CapturingLoggerProvider();

        var before = tool.Calls.Count;
        var missing = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, log.CreateLogger("BrowserAI.Registration"));

        await Assert.That(string.Join(" ", tool.Verbs.Skip(before))).IsEqualTo("status");
        await Assert.That(missing.For("codex")!.Report.Status).IsEqualTo(RegistrationStatus.ClientNotFound);
        await Assert.That(missing.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.Refused);

        // The log says which client does not follow the settings, and never that every one does.
        await Assert.That(log.Logged(InStepLine)).IsFalse();
        await Assert.That(log.Logged("BrowserAI could not make Claude Code follow its settings (Start), and nothing was written")).IsTrue();
    }

    /// <summary>
    /// An approval a client does not keep is asked for once and remembered: the next start of
    /// the same version asks nothing, a change on the page asks again, and so does a start after
    /// the client's executable changed.
    /// </summary>
    /// <remarks>
    /// <b>RegisterAI answers such a run with the advice <c>codex-settings-not-set</c></b>,
    /// and asking at every start would start the client's app-server at every start. Red against
    /// the pass that remembered nothing: the second start ran the register again.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnApprovalAClientDoesNotKeepIsAskedForOnceUntilTheClientChanges()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-not-kept");
        using var data = await ScratchDirectory.CreateAsync("follow-not-kept-data");
        using var clients = await ScratchDirectory.CreateAsync("follow-not-kept-clients");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var codex = Path.Combine(clients.Path, "codex.exe");
        var tool = new FakeRegisterAi();

        await File.WriteAllTextAsync(codex, "a Codex that keeps no approval");

        tool.ClientPaths["codex"] = codex;
        tool.Register("claude-code", server);
        tool.Register("codex", server);
        tool.Claude.Allows = true;
        tool.NotKeeping.Add("codex");

        var first = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("status register");
        await Assert.That(first.For("codex")!.Report.Advice!.Select(item => item.Code)).Contains("codex-settings-not-set");
        await Assert.That(first.For("codex")!.Report.IsWhatWasAskedFor).IsTrue();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);

        // The next start of the same BrowserAI asks nothing, and still writes nothing.
        var calls = tool.Calls.Count;
        var second = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status");
        await Assert.That(second.Wrote).IsFalse();

        // A change on the page asks again.
        calls = tool.Calls.Count;
        _ = await FollowAsync(RegistrationIntent.Settings, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status register");

        // A person who updates the client gets one more try with the new one.
        calls = tool.Calls.Count;
        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);
        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status");

        await File.WriteAllTextAsync(codex, "a Codex updated since, which is another file");

        calls = tool.Calls.Count;
        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status register");
    }

    /// <summary>
    /// A start after a client did not keep the approval says in its one line what that client's
    /// entry reads against what was asked, and never that every client's entry follows.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-21, from RegisterAI's candidate of 0.5.0</b>: with a deny rule of the
    /// person's in Claude Code's settings, a register that passes <c>approve</c> leaves the rule,
    /// reads <c>deny</c> and advises <c>claude-settings-not-set</c>, in the words below. Red
    /// against the pass that logged every client's entry as following the settings at each start
    /// after it. <i>Corrected 2026-12-25 (previously the advice "A deny rule in '...' covers this
    /// server, so ...", with nothing written)</i>: RegisterAI writes its own rule behind the
    /// person's, so the entry is updated and still reads <c>deny</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AStartAfterAnApprovalWasNotKeptSaysWhatTheEntryReadsAndNeverThatEveryEntryFollows()
    {
        const string Advice = "RegisterAI wrote the rule mcp__browserai__* into '" + FakeClaudeSettings.File + "', and a deny rule there that covers this server wins over it, so Claude Code does not offer its tools. A deny rule is a person's, and RegisterAI leaves it.";

        using var install = await ScratchDirectory.CreateAsync("follow-refused");
        using var data = await ScratchDirectory.CreateAsync("follow-refused-data");
        using var clients = await ScratchDirectory.CreateAsync("follow-refused-clients");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var claude = Path.Combine(clients.Path, "claude.exe");
        var tool = new FakeRegisterAi();

        // Never started: the fake reads its size and its time, as the memory does.
        await File.WriteAllTextAsync(claude, "a Claude Code whose settings refuse BrowserAI's tools");

        tool.ClientPaths["claude-code"] = claude;
        tool.Register("claude-code", server);
        tool.Register("codex", server);
        tool.Claude.Denies = true;
        tool.Approvals["codex"] = ApprovalWords.Approve;

        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults with { ToolsWithoutAsking = ToolsWithoutAsking.On });

        using var first = new CapturingLoggerProvider();

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, first.CreateLogger("BrowserAI.Registration"));

        await Assert.That(string.Join(" ", tool.Verbs)).IsEqualTo("status register");
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Deny);
        await Assert.That(first.Logged("did not keep the approval asked for (approve), and its entry reads 'deny'. A start does not ask again until the client, the setting or BrowserAI changes. RegisterAI said: " + Advice)).IsTrue();

        using var second = new CapturingLoggerProvider();
        var calls = tool.Calls.Count;
        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path, second.CreateLogger("BrowserAI.Registration"));

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status");
        await Assert.That(outcome.Wrote).IsFalse();
        await Assert.That(second.Logged(InStepLine)).IsFalse();
        await Assert.That(second.Logged("Nothing was written (Start): Claude Code did not keep the approval asked for (approve), and its entry reads 'deny'. A start does not ask again until the client, the setting or BrowserAI changes, and every other client's entry follows BrowserAI's settings.")).IsTrue();
    }

    /// <summary>
    /// An approval RegisterAI could not read back after its run is remembered by what the entry
    /// read before it, which is what the next start reads when the write did not take.
    /// </summary>
    /// <remarks>
    /// Red against the pass that remembered only a reading taken after the run: the next start
    /// ran the register again.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnApprovalThatCouldNotBeReadBackIsRememberedByWhatTheEntryReadBefore()
    {
        using var install = await ScratchDirectory.CreateAsync("follow-spent");
        using var data = await ScratchDirectory.CreateAsync("follow-spent-data");
        using var clients = await ScratchDirectory.CreateAsync("follow-spent-clients");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var codex = Path.Combine(clients.Path, "codex.exe");
        var tool = new FakeRegisterAi();

        await File.WriteAllTextAsync(codex, "a Codex whose settings could not be read back");

        tool.ClientPaths["codex"] = codex;
        tool.Register("claude-code", server);
        tool.Register("codex", server);
        tool.Claude.Allows = true;
        tool.NotKeeping.Add("codex");
        tool.ReadBackSpent.Add("codex");

        var first = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(first.For("codex")!.Report.ToolApproval).IsNull();

        var calls = tool.Calls.Count;

        _ = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(string.Join(" ", tool.Verbs.Skip(calls))).IsEqualTo("status");
    }

    /// <summary>
    /// Settings that cannot be read change nothing: no RegisterAI is started, the file is left
    /// as it is, and the outcome says why.
    /// </summary>
    /// <remarks>
    /// Red against a reader that took such a file for the defaults: the start ran RegisterAI.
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
        const string Broken = "{ \"schemaVersion\": 1, \"setUpIn\": { \"codex\": \"maybe\" } }\n";

        await File.WriteAllTextAsync(settings, Broken);

        var outcome = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(tool.Calls).IsEmpty();
        await Assert.That(outcome.NotFollowed).Contains("cannot be used as BrowserAI's settings");
        await Assert.That(await File.ReadAllTextAsync(settings)).IsEqualTo(Broken);

        await using var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance);

        var changed = await following.ChangeAsync(each => each.With(RegistrationClient.Codex, on: false));

        await Assert.That(tool.Calls).IsEmpty();
        await Assert.That(changed.NotFollowed).Contains("cannot be used as BrowserAI's settings");
        await Assert.That(await File.ReadAllTextAsync(settings)).IsEqualTo(Broken);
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
        await Assert.That(log.Logged("This BrowserAI is not installed, so no client's entry is set up or removed")).IsTrue();
        await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsFalse();
        await Assert.That(File.Exists(RegistrationSettingsFile.In(data.Path).Where)).IsFalse();
    }

    /// <summary>
    /// The install hook follows the settings in its one run: it sets up the apps they switch on,
    /// with the approval they ask for, and leaves an app switched off to the first start. The
    /// uninstall hook marks its root before anything else, a start then sets up and removes
    /// nothing, and an install over it takes the mark away.
    /// </summary>
    /// <remarks>
    /// Red against an install hook that registered every app with the option left out: its one
    /// register named them all; and against an uninstall hook that wrote no mark: its root had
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
            RegistrationSettings.Defaults.With(RegistrationClient.Codex, on: false) with { ToolsWithoutAsking = ToolsWithoutAsking.Off });

        var installed = await HookAsync(RegistrationIntent.Install, image, tool, data.Path);
        var register = tool.Calls.Single();

        await Assert.That(register[0]).IsEqualTo("register");
        await Assert.That(FakeRegisterAi.Option(register, "--client")).IsEqualTo("claude-code");
        await Assert.That(FakeRegisterAi.Option(register, ApprovalWords.Option)).IsEqualTo(ApprovalWords.Unset);
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That(installed.For("codex").Detail).Contains("switched off for Codex");

        // The uninstall marks its root, and a start while the mark is there runs nothing.
        _ = await HookAsync(RegistrationIntent.Uninstall, image, tool, data.Path);

        await Assert.That(SettingsRegistration.UninstallUnderWayIn(install.Path)).IsTrue();
        await Assert.That(tool.UserEntry("claude-code")).IsNull();

        var calls = tool.Calls.Count;
        var during = await FollowAsync(RegistrationIntent.Start, image, tool, data.Path);

        await Assert.That(during.NotFollowed).Contains("being uninstalled");
        await Assert.That(tool.Calls.Count).IsEqualTo(calls);

        // The settings are kept through the uninstall, and an install over it takes the mark away.
        await Assert.That((await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.IsSetUpIn(RegistrationClient.Codex)).IsFalse();

        _ = await HookAsync(RegistrationIntent.Install, image, tool, data.Path);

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

        var change = following.ChangeAsync(settings => settings.With(RegistrationClient.Codex, on: false));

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
        var following = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, NullLogger.Instance);

        var start = following.FollowAfterStartingAsync();

        await tool.Entered.Task.WaitAsync(TestDefaults.InProcessHang);

        var stop = following.DisposeAsync().AsTask();

        await Assert.That(stop.IsCompleted).IsFalse();

        tool.Release.SetResult();

        await stop.WaitAsync(TestDefaults.InProcessHang);

        var outcome = await start.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(string.Join(" ", tool.Inner.Verbs)).IsEqualTo("status");
        await Assert.That(outcome.NotFollowed).Contains("stopping");

        var after = await following.FollowAsync(RegistrationIntent.Start);

        await Assert.That(after.NotFollowed).Contains("stopping");
        await Assert.That(string.Join(" ", tool.Inner.Verbs)).IsEqualTo("status");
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

    /// <summary>What a pass with nothing to write logs when every client follows the settings.</summary>
    private const string InStepLine = "Every client's entry follows BrowserAI's settings (Start), so nothing was written.";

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
            ScratchLogonTasks.AppId,
            clients: RegistrationClient.All);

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
