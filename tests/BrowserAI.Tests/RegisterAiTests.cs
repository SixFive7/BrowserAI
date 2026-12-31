// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// BrowserAI's side of RegisterAI: the command lines it builds, what it makes of every answer, what it
/// does when there is no answer, and the schema the shipped tool writes.
/// </summary>
/// <remarks>
/// The tests drive <see cref="FakeRegisterAi"/>, which decides as RegisterAI does, and the last one runs
/// the RegisterAI of the payload.
/// </remarks>
internal sealed class RegisterAiTests
{
    /// <summary>The top-level keys the reader takes out of every document.</summary>
    private static readonly string[] EnvelopeKeys = ["tool", "version", "schema", "verb", "exitCode", "error", "results"];

    /// <summary>The action words the registrar matches on.</summary>
    private static readonly string[] ActionWords = ["none", "added", "replaced", "updated", "removed", "refused-foreign", "refused-unreadable", "harness-not-found", "failed", McpRegistrar.LeftOutAction];

    private static readonly string[] VersionOnly = ["--version"];

    /// <summary>The state words the reader matches on.</summary>
    private static readonly string[] StateWords = ["absent", "ours", "ours-stale", "foreign", "unreadable", "unknown"];

    /// <summary>
    /// An install or an update leaves an entry of ours that already names this server exactly as it is, so
    /// that an argument a person added to it stays. Only the page's own register rewrites it.
    /// </summary>
    [Test]
    public async Task AnInstallOverAnEntryOfOursThatMatchesLeavesItAsItIs()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-matching");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();
        var (logger, _) = Capture();

        tool.Register("claude-code", server);

        // Its approval is there too: RegisterAI writes one where there is none.
        tool.Claude.Allows = true;

        foreach (var intent in new[] { RegistrationIntent.Install, RegistrationIntent.Update })
        {
            var report = await TestApps.ApplyAsync(TestApps.ClaudeCode, intent, image, tool, logger);

            await Assert.That(report.Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
            await Assert.That(report.Detail).Contains("left exactly as it is");
            await Assert.That(tool.Calls[^1].Contains("--replace")).IsFalse();
        }

        // A person asks for exactly the rewrite.
        var again = await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Install, image, tool, logger, replace: true);

        await Assert.That(again.Status).IsEqualTo(RegistrationStatus.Registered);
        await Assert.That(tool.Calls[^1].Contains("--replace")).IsTrue();
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);
    }

    /// <summary>
    /// Every action RegisterAI reports has its own status and sentence, and a refusal or a failure is never
    /// what was asked for.
    /// </summary>
    [Test]
    public async Task EveryAnswerReadsAsTheStatusAndSentenceBrowserAiGives()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-answers");
        using var elsewhere = await ScratchDirectory.CreateAsync("registerai-answers-other");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var theirs = InstalledLayout.ServerIn(elsewhere.Path);
        var (logger, log) = Capture();

        _ = await InstalledLayout.CreateAsync(elsewhere.Path);

        // Nothing there: added.
        var tool = new FakeRegisterAi();
        var added = await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Install, image, tool, logger);

        await Assert.That(added.Status).IsEqualTo(RegistrationStatus.Registered);
        await Assert.That(added.Detail).Contains($"pointing at '{server}'");
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);

        // Removed, then nothing to remove.
        await Assert.That((await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Uninstall, image, tool, logger)).Status)
            .IsEqualTo(RegistrationStatus.Unregistered);

        var nothing = await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Uninstall, image, tool, logger);

        await Assert.That(nothing.Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
        await Assert.That(nothing.IsWhatWasAskedFor).IsTrue();

        // Ours and stale: the entry of an older install, whose server executable no longer exists. Repaired.
        tool.Register("claude-code", Path.Combine(install.Path, RegistrationTarget.CurrentDirectoryName, InstalledLayout.RetiredServerFileName));

        await Assert.That((await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Update, image, tool, logger)).Status)
            .IsEqualTo(RegistrationStatus.Registered);
        await Assert.That(log.Logged("Repaired the MCP registration")).IsTrue();

        // Another install's: refused, for an install and an uninstall alike, and kept.
        foreach (var intent in new[] { RegistrationIntent.Install, RegistrationIntent.Uninstall })
        {
            tool.Register("claude-code", theirs);

            // An uninstall names no app. A run that names one takes BrowserAI out of an app a person switched off.
            var refused = (await McpRegistrar.ApplyAsync(apps: null, intent, image, tool, logger)).For(TestApps.ClaudeCode);

            await Assert.That(refused.Status).IsEqualTo(RegistrationStatus.Refused);
            await Assert.That(refused.Detail).Contains("Another BrowserAI is registered with Claude Code at");
            await Assert.That(refused.Error).IsNotNull();
            await Assert.That(refused.Detail).Contains(theirs);
            await Assert.That(refused.Command).IsEqualTo(theirs);
            await Assert.That(refused.IsWhatWasAskedFor).IsFalse();
            await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(theirs);
        }

        // A configuration nobody could read is refused, and never read as empty.
        var blind = new FakeRegisterAi { Unreadable = { "claude-code" } };
        var unreadable = await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Install, image, blind, logger);

        await Assert.That(unreadable.Status).IsEqualTo(RegistrationStatus.Refused);
        await Assert.That(unreadable.Detail).IsEqualTo($"{unreadable.Error} BrowserAI acts on nothing it could not read.");
        await Assert.That(unreadable.Error).EndsWith("so what is registered there is not known. Nothing was changed.");

        // No app is there: reported, and nothing is wrong with any of them.
        var bare = new FakeRegisterAi { Missing = { "claude-code", "codex", "deepseek-harness" } };
        var notFound = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Install, image, bare, logger);

        await Assert.That(notFound.Clients.Count).IsEqualTo(3);
        await Assert.That(notFound.FoundNoApp).IsTrue();
        await Assert.That(notFound.ChangedNothing).IsTrue();

        foreach (var pass in notFound.Clients)
        {
            await Assert.That(pass.Report.Status).IsEqualTo(RegistrationStatus.ClientNotFound);
            await Assert.That(pass.Report.IsWhatWasAskedFor).IsTrue();
            await Assert.That(pass.Report.Error).IsNull();
            await Assert.That(pass.Report.Detail).Contains($"{pass.DisplayName}");
        }

        // An app whose write did not hold: failed, in its own words, with RegisterAI's line.
        var failing = new FakeRegisterAi { Failing = { "claude-code" } };
        var failed = await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Install, image, failing, logger);

        await Assert.That(failed.Status).IsEqualTo(RegistrationStatus.Failed);
        await Assert.That(failed.IsWhatWasAskedFor).IsFalse();
        await Assert.That(failed.Error).IsEqualTo("claude.exe exited 1 while writing the entry, saying: the fake client failed.");
        await Assert.That(failed.Detail).Contains("claude mcp add browserai");

        // What it printed stands there once: in RegisterAI's sentence, which holds 300 characters of it,
        // and whole beside that where it was longer.
        await Assert.That(failed.Detail.Split("the fake client failed").Length - 1).IsEqualTo(1);

        failing.Printed = $"Two lines of it.\n{new string('x', 400)}, and its end.";

        var longer = await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Install, image, failing, logger);

        await Assert.That(longer.Error).EndsWith("xxx (cut).");
        await Assert.That(longer.Detail).Contains($" What Claude Code printed: {failing.Printed}");
    }

    /// <summary>
    /// The line a person can run by hand is RegisterAI's own and stands only where a change failed, and an
    /// app that has no command for it gets none. RegisterAI gets the arguments an install was made with, the
    /// data root included.
    /// </summary>
    [Test]
    public async Task TheLineToRunByHandIsRegisterAisAndStandsOnlyWhereAChangeFailed()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-manual-lines");
        using var elsewhere = await ScratchDirectory.CreateAsync("registerai-manual-lines-other");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var (logger, _) = Capture();

        _ = await InstalledLayout.CreateAsync(elsewhere.Path);

        const string DataRoot = @"C:\Users\someone\a data root";
        string[] arguments = [RegistrationTarget.McpArgument, "--data-root", DataRoot];

        // A write that did not hold in every app, one of which has no command of its own.
        var failing = new FakeRegisterAi { Failing = { "claude-code", "codex", "deepseek-harness" } };
        var failed = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Install, image, failing, logger, commandArguments: arguments);

        await Assert.That(failed.For(TestApps.ClaudeCode).Manual).IsEqualTo($"claude mcp add browserai '--' '{server}'");
        await Assert.That(failed.For(TestApps.Codex).Manual).IsEqualTo($"codex mcp add browserai '--' '{server}'");
        await Assert.That(failed.For(TestApps.DeepSeek).Manual).IsNull();
        await Assert.That(failed.For(TestApps.Codex).Detail).EndsWith($"To do it by hand, run: codex mcp add browserai '--' '{server}'");
        await Assert.That(failed.For(TestApps.DeepSeek).Detail).DoesNotContain("by hand");

        // The arguments go to RegisterAI, which writes them and makes its line from them.
        await Assert.That(string.Join('|', failing.Calls.Single().SkipWhile(static argument => argument is not "--"))).IsEqualTo($"--|{server}|--mcp|--data-root|{DataRoot}");

        // Nothing failed: no line, although RegisterAI gives one with every change.
        var tool = new FakeRegisterAi { Missing = { "codex" } };

        tool.Register("deepseek-harness", InstalledLayout.ServerIn(elsewhere.Path));

        var done = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Install, image, tool, logger);

        await Assert.That(done.For(TestApps.ClaudeCode).Status).IsEqualTo(RegistrationStatus.Registered);
        await Assert.That(done.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.ClientNotFound);
        await Assert.That(done.For(TestApps.DeepSeek).Status).IsEqualTo(RegistrationStatus.Refused);

        foreach (var client in done.Clients)
        {
            await Assert.That(client.Report.Manual).IsNull().Because(client.Key);
            await Assert.That(client.Report.Detail).DoesNotContain("by hand").Because(client.Key);
        }
    }

    /// <summary>
    /// An unregister that is not done offers the line that removes the entry, and never one that adds it. A
    /// run that names no app says which entry to take out.
    /// </summary>
    [Test]
    public async Task AnUnregisterThatIsNotDoneOffersTheLineThatRemovesTheEntry()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-remove-lines");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var (logger, _) = Capture();
        var said = new List<(string What, string Detail)>();

        // Apps whose removal did not hold.
        var failing = new FakeRegisterAi { Failing = { "claude-code", "codex" }, Missing = { "deepseek-harness" } };
        failing.Register("claude-code", server);
        failing.Register("codex", server);

        var failed = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Uninstall, image, failing, logger);

        foreach (var (app, line) in new[] { (TestApps.ClaudeCode, "claude mcp remove browserai"), (TestApps.Codex, "codex mcp remove browserai") })
        {
            await Assert.That(failed.For(app).Status).IsEqualTo(RegistrationStatus.Failed);
            await Assert.That(failed.For(app).Manual).IsEqualTo(line);
            await Assert.That(failed.For(app).Detail).Contains(line);
            said.Add(($"{app.Key}, failed", failed.For(app).Detail));
        }

        // A RegisterAI that gives no answer, and one that throws: no app is known, so the entry is named.
        foreach (var broken in new[] { new FakeRegisterAi { Answer = new ToolRun(0, "not a document", string.Empty, TimedOut: false, null) }, new FakeRegisterAi { Throws = true } })
        {
            var silent = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Uninstall, image, broken, logger);

            await Assert.That(silent.Clients).IsEmpty();
            await Assert.That(silent.IsWhatWasAskedFor).IsFalse();
            await Assert.That(silent.Problem!).Contains("an entry named 'browserai' in that app's own settings is what to take out");
            said.Add(("no app known", silent.Problem!));
        }

        // An app that is not there: nothing to remove BrowserAI from, and no line.
        var bare = new FakeRegisterAi { Missing = { "claude-code", "codex", "deepseek-harness" } };
        bare.Register("claude-code", server);

        foreach (var pass in (await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Uninstall, image, bare, logger)).Clients)
        {
            await Assert.That(pass.Report.Status).IsEqualTo(RegistrationStatus.ClientNotFound);
            await Assert.That(pass.Report.Detail).DoesNotContain("mcp remove");
            said.Add(($"{pass.Key}, not there", pass.Report.Detail));
        }

        foreach (var (what, detail) in said)
        {
            await Assert.That(detail).DoesNotContain("mcp add").Because($"{what}: {detail}");
            await Assert.That(detail).DoesNotContain("next start").Because($"{what}: {detail}");
        }

        await Assert.That(said.Count).IsEqualTo(7);
    }

    /// <summary>
    /// RegisterAI's line to run by hand is offered only where it does what was asked and no more: the one
    /// that adds where the app has no entry after the change that failed, and the one that removes where one
    /// of ours is there or may be.
    /// </summary>
    /// <remarks>
    /// RegisterAI gives the line with every change. Over an entry that is there, the one that adds writes
    /// another, and what a person set in the old one is lost.
    /// </remarks>
    /// <param name="intent">What was asked.</param>
    /// <param name="state">What the app reads after the change that failed.</param>
    /// <param name="line">The line that is offered, or <see langword="null"/> for none.</param>
    /// <param name="says">What is said of the entry, or <see langword="null"/> for nothing.</param>
    [Test]
    [Arguments("Install", "absent", "claude mcp add browserai", "what is missing is Claude Code's pointer at it")]
    [Arguments("Install", "ours", null, null)]
    [Arguments("Install", "ours-stale", null, null)]
    [Arguments("Install", "unreadable", null, null)]
    [Arguments("Uninstall", "ours", "claude mcp remove browserai", "Claude Code may still point at BrowserAI.")]
    [Arguments("Uninstall", "ours-stale", "claude mcp remove browserai", "Claude Code may still point at BrowserAI.")]
    [Arguments("Uninstall", "unreadable", "claude mcp remove browserai", "Claude Code may still point at BrowserAI.")]
    [Arguments("Uninstall", "absent", null, "There is no entry named 'browserai' there now.")]
    public async Task TheLineToRunByHandIsOfferedOnlyWhereItDoesWhatWasAskedAndNoMore(string intent, string state, string? line, string? says)
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-manual-state");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var (logger, log) = Capture();
        var asked = Enum.Parse<RegistrationIntent>(intent);
        var tool = new FakeRegisterAi { Failing = { "claude-code" }, LosingTheEntry = { "claude-code" } };

        tool.Register("claude-code", InstalledLayout.ServerIn(install.Path));

        // The answer to a change that failed, with this row's state as what the app reads afterwards.
        var answered = await tool.RunAsync(McpRegistrar.Arguments(asked is RegistrationIntent.Uninstall ? "unregister" : "register", apps: null, install.Path, replace: true, InstalledLayout.ServerIn(install.Path)), ProcessBounds.RegisterAiBudget);
        var document = JsonNode.Parse(answered.Output)!;
        var result = document["results"]![0]!;

        await Assert.That(result["action"]!.GetValue<string>()).IsEqualTo("failed");
        await Assert.That(result["manual"]).IsNotNull();
        result["after"]!["state"] = state;

        var pass = await McpRegistrar.ApplyAsync(apps: null, asked, image, new FakeRegisterAi { Answer = answered with { Output = document.ToJsonString() } }, logger);
        var report = pass.For(TestApps.ClaudeCode);

        await Assert.That(report.Status).IsEqualTo(RegistrationStatus.Failed);
        await Assert.That(report.IsWhatWasAskedFor).IsFalse();

        // The report, its whole text, the log and the record.
        using var record = JsonDocument.Parse(RegistrationRecord.ToUtf8(pass.Clients, pass.Problem, asked, "9.9.9", DateTimeOffset.UnixEpoch));
        var written = record.RootElement.GetProperty("clients")[0].GetProperty("manual").GetString();
        var logged = string.Join(Environment.NewLine, log.Records.Select(static entry => entry.Message));

        foreach (var (where, text) in new[] { ("the report", report.Manual), ("the record", written), ("the text", report.Detail), ("the log", logged) })
        {
            if (line is null)
            {
                await Assert.That(text ?? string.Empty).DoesNotContain("claude mcp").Because(where);
                await Assert.That(text ?? string.Empty).DoesNotContain("by hand").Because(where);
            }
            else
            {
                await Assert.That(text ?? string.Empty).Contains(line).Because(where);
            }
        }

        foreach (var sentence in new[] { "what is missing is Claude Code's pointer at it", "Claude Code may still point at BrowserAI.", "There is no entry named 'browserai' there now." })
        {
            await Assert.That(report.Detail.Contains(sentence, StringComparison.Ordinal)).IsEqualTo(sentence == says).Because($"{sentence} in: {report.Detail}");
            await Assert.That(logged.Contains(sentence, StringComparison.Ordinal)).IsEqualTo(sentence == says).Because($"{sentence} in the log: {logged}");
        }
    }

    /// <summary>
    /// The record holds RegisterAI's reason once: an advice whose text the error already carries is left
    /// out of it, and every other stays. A setting that could not be written is in both, in the same words.
    /// </summary>
    [Test]
    public async Task TheRecordHoldsRegisterAisReasonOnce()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-record-once");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var (logger, _) = Capture();
        var tool = new FakeRegisterAi { NotKeeping = { "codex" }, Advises = { ["codex"] = [("said-by-a-later-one", "Something else about Codex.")] } };
        var pass = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Install, image, tool, logger);
        var report = pass.For(TestApps.Codex);

        await Assert.That(report.Error).IsNotNull();
        await Assert.That(string.Join(' ', report.Advice!.Select(static item => item.Code))).IsEqualTo($"{AdviceCodes.RestartSession} {AdviceCodes.SettingsNotSet} said-by-a-later-one");

        using var record = JsonDocument.Parse(RegistrationRecord.ToUtf8(pass.Clients, pass.Problem, RegistrationIntent.Install, "9.9.9", DateTimeOffset.UnixEpoch));
        var written = record.RootElement.GetProperty("clients").EnumerateArray().Single(static client => client.GetProperty("key").GetString() is "codex");

        await Assert.That(written.GetProperty("error").GetString()).IsEqualTo(report.Error);
        await Assert.That(string.Join(' ', written.GetProperty("advice").EnumerateArray().Select(static item => item.GetProperty("code").GetString()))).IsEqualTo($"{AdviceCodes.RestartSession} said-by-a-later-one");
        await Assert.That(report.Detail.Split(report.Error!).Length - 1).IsEqualTo(1);
    }

    /// <summary>
    /// A document RegisterAI wrote whole before it exited is read whole, also while a process it left behind
    /// still holds its output open.
    /// </summary>
    /// <remarks>
    /// So the end of a pipe is not waited for: what was read until the drain bound counts. The process left
    /// behind has to be there still when the answer comes, or its end could have been what gave the answer.
    /// </remarks>
    [Test]
    public async Task ADocumentRegisterAiWroteBeforeItExitedIsReadWhileAProcessItLeftHoldsItsOutput()
    {
        using var scratch = await ScratchDirectory.CreateAsync("registerai-lingering");

        await using var holder = await OutputHolder.InAsync(scratch.Path, """{"tool":"registerai","version":"1.0.0","schema":1,"verb":"status","exitCode":0,"error":null,"results":[]}""");

        // The clock stands until the document has been read, however long this process waits for its turn. The output is
        // still held open then, so it is the clock that ends the run.
        var clock = new ManualClock();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new RegisterAiTool(OutputHolder.Program) { Clock = clock, WhenRead = () => read.TrySetResult() }.RunAsync(holder.Arguments, TestDefaults.ProcessHang);

        _ = await Task.WhenAny(read.Task, running).WaitAsync(TestDefaults.ProcessHang);
        await WaitUntilAsync(() => clock.UntilTheNewestTimerFires() is not null || running.IsCompleted, "the run neither ended nor began its drain", TestDefaults.ProcessHang);
        clock.Advance(ProcessBounds.RegisterAiOutputDrain);

        var run = await running.WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(await holder.HoldsAsync()).IsTrue();
        await Assert.That(run.TimedOut).IsFalse();
        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(ToolDocuments.TryRead(run, out var document, out var problem)).IsTrue().Because(problem);
        await Assert.That(document!.Version).IsEqualTo("1.0.0");
    }

    /// <summary>
    /// A RegisterAI that is missing, hangs, prints something else, speaks another schema, is too old or does
    /// not understand its command line is a pass that says why once. It is never taken for a success, and it
    /// never stops the install.
    /// </summary>
    /// <remarks>
    /// Without an answer there is no app to report a failure on, so the empty list has to come with the
    /// reason, in the outcome, in the record and in the log. RegisterAI 0.4.0 also writes schema 1, with
    /// other keys, so it is refused by the key it lacks.
    /// </remarks>
    [Test]
    public async Task ARegisterAiThatGivesNoAnswerIsSaidOnceAndIsNeverASuccess()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-no-answer");
        using var data = await ScratchDirectory.CreateAsync("registerai-no-answer-data");

        var image = await InstalledLayout.CreateAsync(install.Path);

        // As 0.4.0 wrote it, reduced to one client.
        const string Older = """{"tool":"registerai","version":"0.4.0","schema":1,"verb":"register","dryRun":false,"exitCode":0,"error":null,"server":null,"results":[{"client":"codex","scope":"user","clientPath":null,"config":null,"project":null,"path":null,"before":{"state":"absent","command":null,"args":[],"env":[],"resolvesTo":null,"toolApproval":null},"action":"added","after":{"state":"ours","command":"x","args":[],"env":[],"resolvesTo":"x","toolApproval":"approve"},"ran":[],"said":null,"advice":[],"manual":"codex mcp add","error":null}]}""";

        (IRegisterAi Tool, string Reason)[] tools =
        [
            (new RegisterAiTool(Path.Combine(install.Path, "current", "payload", "registerai", "RegisterAI.exe")), "is not there"),
            (answering(new ToolRun(null, string.Empty, string.Empty, TimedOut: true, null)), "did not finish in time"),
            (answering(new ToolRun(0, "not a document", "a warning", TimedOut: false, null)), "printed no document BrowserAI could read"),
            (answering(new ToolRun(0, """{"tool":"registerai","schema":2,"exitCode":0,"results":[]}""", string.Empty, TimedOut: false, null)), "writes schema 2, and this BrowserAI reads schema 1"),
            (answering(new ToolRun(0, Older, string.Empty, TimedOut: false, null)), "it is RegisterAI 0.4.0, whose answer carries no 'harness', and this BrowserAI needs RegisterAI 1.0.0 or later"),
            (answering(new ToolRun(2, """{"tool":"registerai","schema":1,"verb":"register","exitCode":2,"error":"--frob is not an option.","results":[]}""", string.Empty, TimedOut: false, null)), "did not understand"),
            (answering(new ToolRun(1, """{"tool":"registerai","schema":1,"verb":"register","exitCode":1,"error":"Another call held the lock.","results":[]}""", string.Empty, TimedOut: false, null)), "it said Another call held the lock"),
            (answering(new ToolRun(0, """{"tool":"registerai","schema":1,"verb":"register","exitCode":0,"error":null,"results":[]}""", string.Empty, TimedOut: false, null)), "its answer named no app"),
        ];

        foreach (var (tool, reason) in tools)
        {
            var (logger, log) = Capture();
            var pass = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Install, image, tool, logger);

            await Assert.That(pass.Clients).IsEmpty().Because(reason);
            await Assert.That(pass.Problem!).Contains(reason);
            await Assert.That(pass.IsWhatWasAskedFor).IsFalse().Because(reason);
            await Assert.That(pass.ChangedNothing).IsFalse().Because(reason);
            await Assert.That(pass.FoundNoApp).IsFalse().Because(reason);
            await Assert.That(log.Records.Single(record => record.EventId.Id is 36).Level).IsEqualTo(LogLevel.Error).Because(reason);
        }

        // And through the hook, which writes its record and returns.
        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Install,
            "9.9.9",
            image,
            tools[0].Tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId);

        await Assert.That(outcome.IsWhatWasAskedFor).IsFalse();
        await Assert.That(outcome.Problem!).Contains("is not there");

        using var record = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(data.Path, RegistrationRecord.FileName)));

        await Assert.That(record.RootElement.GetProperty("problem").GetString()).IsEqualTo(outcome.Problem);
        await Assert.That(record.RootElement.GetProperty("isWhatWasAskedFor").GetBoolean()).IsFalse();
        await Assert.That(record.RootElement.GetProperty("clients").GetArrayLength()).IsEqualTo(0);

        static FakeRegisterAi answering(ToolRun run) => new() { Answer = run };
    }

    /// <summary>
    /// A text of another kind counts as not there: an app without its name is an answer of an older RegisterAI, and
    /// anything else of it is empty. Half of a surrogate pair makes the whole answer unreadable.
    /// </summary>
    [Test]
    public async Task AnOddMemberOfARegisterAiDocumentCountsAsNotThereOrMakesItUnreadable()
    {
        const string App = "\"harness\":\"codex\",\"harnessName\":\"Codex\"";
        const string Rest = "\"harnessPath\":\"p\",\"config\":\"c\",\"state\":\"ours\",\"command\":\"x\",\"resolvesTo\":\"y\",\"toolApproval\":\"approve\",\"enabled\":true,\"advice\":[],\"error\":null";

        (string Envelope, string Result, string Reads)[] table =
        [
            ("\"error\":null,\"version\":\"1.0.0\"", $"{App},{Rest}", "1.0.0 codex Codex p c ours x y approve True"),
            ("\"error\":7,\"version\":7", $"{App},{Rest},\"harnessPath\":7,\"config\":[],\"state\":null,\"command\":7,\"resolvesTo\":{{}},\"toolApproval\":true,\"enabled\":\"true\",\"error\":7", "codex Codex unknown"),
            ("\"error\":\"first\",\"error\":\"last\"", $"{App},{Rest},\"error\":\"it failed\"", "last codex Codex p c ours x y approve True it failed"),
            ("\"error\":null", $"{App},{Rest},\"advice\":[{{\"code\":7}},{{\"code\":\"a\",\"text\":null}}]", "codex Codex p c ours x y approve True [ ] [a ]"),
            ("\"error\":null", $"\"harness\":7,\"harnessName\":\"Codex\",{Rest}", "whose answer carries no 'harness'"),
            ("\"error\":null", $"\"harness\":\"codex\",\"harnessName\":\"\",{Rest}", "whose answer carries no 'harnessName'"),
            ("\"error\":\"\\ud83d\"", $"{App},{Rest}", "printed no document BrowserAI could read"),
            ("\"error\":null", $"{App},{Rest},\"command\":\"\\ud83d\"", "printed no document BrowserAI could read"),
            ("\"error\":null", $"{App},{Rest},\"advice\":[{{\"code\":\"\\ud83d\"}}]", "printed no document BrowserAI could read"),
        ];

        foreach (var (envelope, result, reads) in table)
        {
            var output = "{\"tool\":\"registerai\",\"schema\":1,\"exitCode\":0," + envelope + ",\"results\":[{" + result + "}]}";

            if (ToolDocuments.TryRead(new ToolRun(0, output, string.Empty, TimedOut: false, null), out var document, out var problem))
            {
                var only = document!.Results.Single();
                object?[] read =
                [
                    document.Version, document.Error, only.App.Key, only.App.DisplayName, only.ClientPath, only.Config,
                    only.Before.State, only.Before.Command, only.Before.ResolvesTo, only.Before.ToolApproval, only.Before.Enabled,
                    .. only.Advice.Select(static advice => $"[{advice.Code} {advice.Text}]"),
                    only.Error,
                ];

                await Assert.That(string.Join(' ', read.Where(static value => value is not null))).IsEqualTo(reads).Because(output);
            }
            else
            {
                await Assert.That(problem).Contains(reads).Because(output);
            }
        }
    }

    /// <summary>
    /// An image with no folder of its own gives a path that is not fully qualified, and that is refused
    /// before anything starts. So the tool is never looked for in a working directory, on PATH or beside the
    /// program that runs this code.
    /// </summary>
    [Test]
    public async Task AnImageWithNoFolderGivesARegisterAiThatIsRefusedBeforeItStarts()
    {
        string?[] images = [null, string.Empty, "BrowserAI.exe"];

        foreach (var image in images)
        {
            var tool = RegisterAiTool.Beside(image);

            await Assert.That(Path.IsPathFullyQualified(tool.Executable)).IsFalse().Because(tool.Executable);

            var run = await tool.RunAsync(VersionOnly, ProcessBounds.RegisterAiBudget);

            await Assert.That(run.Failure).IsNotNull();
            await Assert.That(run.Failure!).Contains("is not there");
        }
    }

    /// <summary>
    /// A tool that throws is caught and reported. A path that is not an install is refused, and the tool is
    /// never started.
    /// </summary>
    [Test]
    public async Task AThrowingToolIsCaughtAndARefusedPathStartsNothing()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-throwing");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var (logger, log) = Capture();

        var thrown = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Install, image, new FakeRegisterAi { Throws = true }, logger);

        await Assert.That(thrown.Clients).IsEmpty();
        await Assert.That(thrown.IsWhatWasAskedFor).IsFalse();
        await Assert.That(thrown.Problem!).Contains("asked to throw");
        await Assert.That(log.Records.Any(record => record.EventId.Id is 8)).IsTrue();

        var untouched = new FakeRegisterAi();
        var refused = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Install, @"C:\install\BrowserAI.exe", untouched, logger);

        await Assert.That(refused.Problem).IsNotNull();
        await Assert.That(refused.IsWhatWasAskedFor).IsFalse();
        await Assert.That(untouched.Calls).IsEmpty();
        await Assert.That(log.Records.Single(record => record.EventId.Id is 6).Level).IsEqualTo(LogLevel.Error);
    }

    /// <summary>
    /// The state the page and the report show comes from one status run for every client's user scope, and
    /// each answer is read as BrowserAI names its states.
    /// </summary>
    [Test]
    public async Task TheStateIsReadWithOneRunForEveryClient()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-state");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi { Missing = { "codex" } };

        tool.Register("claude-code", server);

        var readings = await RegistrationReader.ReadAsync(tool, install.Path, server);
        var asked = tool.Calls.Single();

        await Assert.That(asked[0]).IsEqualTo("status");
        await Assert.That(asked).DoesNotContain("--harness");
        await Assert.That(readings.Unanswered).IsNull();
        await Assert.That(string.Join(", ", readings.Clients.Select(static reading => reading.Client.DisplayName))).IsEqualTo("Claude Code, Codex, DeepSeek Harness");

        var claude = readings.Clients[0];

        await Assert.That(claude.ClientPath).IsNotNull();
        await Assert.That(claude.UserScope.Ownership).IsEqualTo(RegistrationOwnership.OursAndPresent);

        // Codex was not found: no program, and nothing read as registered.
        var codex = readings.Clients[1];

        await Assert.That(codex.ClientPath).IsNull();
        await Assert.That(codex.UserScope.Ownership).IsEqualTo(RegistrationOwnership.Absent);
        await Assert.That(ClientState.From(codex, serverComposed: true).StatusSentence()).Contains("Codex was not found on this PC");
    }

    /// <summary>
    /// A RegisterAI that cannot be asked leaves no app to show, and the state says why in its place, so that
    /// an empty list never looks as if all is well.
    /// </summary>
    [Test]
    public async Task ARegisterAiThatCannotBeAskedLeavesNoAppToShowAndSaysWhy()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-unknown");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var missing = new RegisterAiTool(Path.Combine(install.Path, "current", "payload", "registerai", "RegisterAI.exe"));
        var readings = await RegistrationReader.ReadAsync(missing, install.Path, InstalledLayout.ServerIn(install.Path));

        await Assert.That(readings.Clients).IsEmpty();
        await Assert.That(readings.Unanswered!).Contains("could not ask RegisterAI");
        await Assert.That(readings.Unanswered!).Contains("is not there");

        var state = await AppState.ReadAsync(missing, install.Path);

        await Assert.That(state.Clients).IsEmpty();
        await Assert.That(state.StatusSentence()).Contains("is not there");

        using var report = JsonDocument.Parse(StatusReport.ToUtf8(state, ApartmentState.STA));

        await Assert.That(report.RootElement.GetProperty("unanswered").GetString()!).Contains("is not there");
        await Assert.That(report.RootElement.GetProperty("status").GetString()!).Contains("is not there");
    }

    /// <summary>What the record has nothing to say about stands in it as null, and not as an empty text.</summary>
    [Test]
    public async Task TheRecordWritesNullForWhatItHasNothingToSayAbout()
    {
        var report = new RegistrationReport(RegistrationStatus.ClientNotFound, "It was not found.", null, null);
        var record = RegistrationRecord.ToUtf8([new ClientRegistration("codex", "Codex", report)], null, RegistrationIntent.Install, "9.9.9", DateTimeOffset.UnixEpoch);

        await Assert.That(Encoding.UTF8.GetString(record)).IsEqualTo(
            """
            {
              "schemaVersion": SCHEMA,
              "when": "1970-01-01T00:00:00.0000000+00:00",
              "intent": "Install",
              "isWhatWasAskedFor": true,
              "server": "browserai",
              "browserAiVersion": "9.9.9",
              "problem": null,
              "clients": [
                {
                  "key": "codex",
                  "displayName": "Codex",
                  "outcome": "ClientNotFound",
                  "isWhatWasAskedFor": true,
                  "client": null,
                  "command": null,
                  "toolApproval": null,
                  "error": null,
                  "advice": [],
                  "manual": null,
                  "detail": "It was not found."
                }
              ]
            }
            """.ReplaceLineEndings("\n").Replace("SCHEMA", RegistrationRecord.CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    /// <summary>
    /// The RegisterAI of the payload writes the schema this build reads, with every key and word the reader
    /// matches on, and a real status document reads.
    /// </summary>
    /// <remarks>
    /// A RegisterAI that renames a key or a word has to fail here, because a registration would read nothing
    /// and say nothing. The runs read scratch configurations of every app RegisterAI knows.
    /// </remarks>
    [Test]
    public async Task ThePayloadsRegisterAiWritesTheSchemaThisReaderReads()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var exe = RepositoryPayload.RegisterAi;

        await Assert.That(File.Exists(exe))
            .IsTrue()
            .Because($"the payload holds no '{exe}'. Run: pwsh -File build/payload/Build-Payload.ps1 -FromLock");

        using var scratch = await ScratchDirectory.CreateAsync("registerai-schema");

        // `describe` reads no app, and gets the scratch folders all the same.
        var homes = (await ScratchHomes.CreateAsync(scratch.Path)).In([]);

        var described = await RunAsync(exe, ["describe"], homes);

        using var describe = JsonDocument.Parse(described.Output);

        var root = describe.RootElement;
        var output = root.GetProperty("output");
        var definitions = output.GetProperty("$defs");

        await Assert.That(root.GetProperty("schema").GetInt32()).IsEqualTo(ToolDocuments.Schema);
        await Assert.That(output.GetProperty("properties").GetProperty("schema").GetProperty("const").GetInt32()).IsEqualTo(ToolDocuments.Schema);

        var envelope = Required(output);
        var place = Required(definitions.GetProperty("place"));
        var status = place.Concat(Required(definitions.GetProperty("statusResult"))).ToList();
        var change = place.Concat(Required(definitions.GetProperty("changeResult"))).ToList();
        var entry = Required(definitions.GetProperty("entry"));
        var advice = Required(definitions.GetProperty("advice"));

        await Assert.That(string.Join(", ", EnvelopeKeys.Except(envelope))).IsEmpty();
        await Assert.That(string.Join(", ", ToolDocuments.StatusResultKeys.Except(status))).IsEmpty();
        await Assert.That(string.Join(", ", ToolDocuments.ChangeResultKeys.Except(change))).IsEmpty();
        await Assert.That(string.Join(", ", ToolDocuments.EntryKeys.Except(entry))).IsEmpty();
        await Assert.That(string.Join(", ", ToolDocuments.AdviceKeys.Except(advice))).IsEmpty();

        // The words the reader matches on are the ones RegisterAI publishes.
        var actions = root.GetProperty("actions").EnumerateArray().Select(word => word.GetProperty("name").GetString()).ToList();
        var states = root.GetProperty("states").EnumerateArray().Select(word => word.GetProperty("name").GetString()).ToList();

        await Assert.That(string.Join(", ", ActionWords.Except(actions))).IsEmpty();
        await Assert.That(string.Join(", ", StateWords.Except(states))).IsEmpty();

        // So is the advice BrowserAI acts on.
        var codes = root.GetProperty("advice").EnumerateArray().Select(word => word.GetProperty("name").GetString()).ToList();

        await Assert.That(string.Join(", ", AdviceCodes.All.Except(codes))).IsEmpty();

        // The apps it knows, as a run with an app switched off reads them, and the option such a run
        // passes, which only `register` has.
        await Assert.That(ToolDocuments.TryReadKnown(described, out var ids, out var unknown)).IsTrue().Because(unknown);
        await Assert.That(string.Join(" ", ids)).IsEqualTo(string.Join(" ", root.GetProperty("harnesses").EnumerateArray().Select(static harness => harness.GetProperty("id").GetString())));
        await Assert.That(string.Join(" ", ids)).Contains(TestApps.Codex.Key);
        await Assert.That(string.Join(" ", root.GetProperty("verbs").EnumerateArray()
            .Where(static verb => verb.GetProperty("options").EnumerateArray().Any(static option => option.GetProperty("name").GetString() is McpRegistrar.LeaveOutOption))
            .Select(static verb => verb.GetProperty("name").GetString()))).IsEqualTo("register");

        // A real document reads.
        var run = await RunAsync(
            exe,
            ["status", "--name", McpRegistrar.ServerName, "--timeout", "10"],
            homes);

        await Assert.That(ToolDocuments.TryRead(run, out var document, out var problem)).IsTrue().Because(problem);
        await Assert.That(document!.For(TestApps.ClaudeCode.Key)!.Before.State).IsEqualTo("absent");

        // One result per app it publishes, with the name BrowserAI shows.
        await Assert.That(string.Join(", ", document!.Results.Select(static result => $"{result.App.Key} {result.App.DisplayName}")))
            .IsEqualTo(string.Join(", ", root.GetProperty("harnesses").EnumerateArray().Select(static harness => $"{harness.GetProperty("id").GetString()} {harness.GetProperty("name").GetString()}")));

        // The control: the same document under another schema number is refused.
        var bumped = run with { Output = run.Output.Replace($"\"schema\": {ToolDocuments.Schema}", $"\"schema\": {ToolDocuments.Schema + 1}", StringComparison.Ordinal) };

        await Assert.That(bumped.Output).IsNotEqualTo(run.Output);
        await Assert.That(ToolDocuments.TryRead(bumped, out _, out var refusal)).IsFalse();
        await Assert.That(refusal).Contains($"schema {ToolDocuments.Schema + 1}");
    }

    private static List<string> Required(JsonElement schema) =>
        [.. schema.GetProperty("required").EnumerateArray().Select(name => name.GetString()!)];

    private static (ILogger Logger, CapturingLoggerProvider Log) Capture()
    {
        var provider = new CapturingLoggerProvider();
        return (provider.CreateLogger("BrowserAI.Registration"), provider);
    }

    /// <summary>Runs the payload's tool once, reading both pipes as UTF-8.</summary>
    private static async Task<ToolRun> RunAsync(string exe, string[] arguments, Dictionary<string, string> environment)
    {
        var run = await ChildRunner.RunAsync(
            exe,
            arguments,
            Environment.CurrentDirectory,
            TestDefaults.ProcessHang,
            environment.ToDictionary(pair => pair.Key, string? (pair) => pair.Value),
            encoding: new UTF8Encoding(false));

        return new ToolRun(run.ExitCode ?? -1, run.StandardOutput, run.StandardError, TimedOut: !run.Exited, null);
    }
}
