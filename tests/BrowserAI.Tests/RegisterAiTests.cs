// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.App;
using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// BrowserAI's side of RegisterAI: the command lines it builds, what it makes of every
/// answer, what it does when there is no answer, and the schema the shipped tool
/// writes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Q332, decided 2026-10-01 by the maintainer, verbatim: <i>"Go for only the small
/// command line program."</i></b> Registration is RegisterAI's, run as a program, and
/// these arms drive it through <see cref="FakeRegisterAi"/>, which decides the way
/// RegisterAI does, except the last, which runs the RegisterAI the payload carries.
/// </para>
/// <para>
/// <b>Q350, verbatim: <i>"Q350 a"</i></b>: one test that fails when the tool's output
/// schema is not the one this build reads. That is
/// <see cref="ThePayloadsRegisterAiWritesTheSchemaThisReaderReads"/>.
/// </para>
/// </remarks>
internal sealed class RegisterAiTests
{
    /// <summary>The top-level keys the reader takes out of every document.</summary>
    private static readonly string[] EnvelopeKeys = ["tool", "version", "schema", "verb", "exitCode", "error", "results"];

    /// <summary>The action words the registrar matches on.</summary>
    private static readonly string[] ActionWords = ["none", "added", "replaced", "updated", "removed", "refused-foreign", "refused-unreadable", "harness-not-found", "failed", McpRegistrar.LeftOutAction];

    /// <summary>The one argument that asks a RegisterAI for its version.</summary>
    private static readonly string[] VersionOnly = ["--version"];

    /// <summary>The state words the reader matches on.</summary>
    private static readonly string[] StateWords = ["absent", "ours", "ours-stale", "foreign", "unreadable", "unknown"];

    /// <summary>
    /// Q347 a: an install or an update over an entry of ours that already names this
    /// server leaves it exactly as it is, and only the window's explicit register
    /// passes <c>--replace</c>.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's decision, verbatim: <i>"Q347 a"</i>.</b> Until 2026-10-03 an
    /// install removed and re-added the entry, which also dropped any argument a person
    /// had added to it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnInstallOverAnEntryOfOursThatMatchesLeavesItAsItIs()
    {
        using var install = await ScratchDirectory.CreateAsync("registerai-matching");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();
        var (logger, _) = Capture();

        tool.Register("claude-code", server);

        // Its approval is there too, since 2026-12-25: RegisterAI 1.0.0 writes one where there is none.
        tool.Claude.Allows = true;

        foreach (var intent in new[] { RegistrationIntent.Install, RegistrationIntent.Update })
        {
            var report = await TestApps.ApplyAsync(TestApps.ClaudeCode, intent, image, tool, logger);

            await Assert.That(report.Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
            await Assert.That(report.Detail).Contains("left exactly as it is");
            await Assert.That(tool.Calls[^1].Contains("--replace")).IsFalse();
        }

        // The window's register is a person asking for exactly the rewrite.
        var again = await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Install, image, tool, logger, replace: true);

        await Assert.That(again.Status).IsEqualTo(RegistrationStatus.Registered);
        await Assert.That(tool.Calls[^1].Contains("--replace")).IsTrue();
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);
    }

    /// <summary>
    /// Every action RegisterAI reports reads as the status and the sentence BrowserAI
    /// has always given for it, and a refusal or a failure carries the line a person
    /// can run.
    /// </summary>
    /// <returns>The assertion task.</returns>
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

        // Ours and stale: an older file under this root, repaired. Since 2026-10-08
        // the older file is the retired server's, which is the entry every
        // install written before that day carries (previously the configuration
        // app's own file, which was another file until the two became one).
        tool.Register("claude-code", Path.Combine(install.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.RetiredServerFileName));

        await Assert.That((await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Update, image, tool, logger)).Status)
            .IsEqualTo(RegistrationStatus.Registered);
        await Assert.That(log.Logged("Repaired the MCP registration")).IsTrue();

        // Another install's: refused, for an install and an uninstall alike, and kept.
        foreach (var intent in new[] { RegistrationIntent.Install, RegistrationIntent.Uninstall })
        {
            tool.Register("claude-code", theirs);

            // An uninstall names no app: a run that names one takes BrowserAI out of an app a person switched off.
            var refused = (await McpRegistrar.ApplyAsync(apps: null, intent, image, tool, logger)).For(TestApps.ClaudeCode);

            await Assert.That(refused.Status).IsEqualTo(RegistrationStatus.Refused);
            await Assert.That(refused.Detail).Contains("Another BrowserAI is registered with Claude Code at");
            await Assert.That(refused.Error).IsNotNull();
            await Assert.That(refused.Detail).Contains(theirs);
            await Assert.That(refused.Command).IsEqualTo(theirs);
            await Assert.That(refused.IsWhatWasAskedFor).IsFalse();
            await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(theirs);
        }

        // A configuration nobody could read: refused, never read as empty.
        var blind = new FakeRegisterAi { Unreadable = { "claude-code" } };
        var unreadable = await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Install, image, blind, logger);

        await Assert.That(unreadable.Status).IsEqualTo(RegistrationStatus.Refused);
        await Assert.That(unreadable.Detail).IsEqualTo($"{unreadable.Error} BrowserAI acts on nothing it could not read.");
        await Assert.That(unreadable.Error).EndsWith("so what is registered there is not known. Nothing was changed.");

        // No app: reported, and nothing is wrong with any of them.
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

        // What it printed stands there once: in RegisterAI's sentence, which holds 300 characters of
        // it, and whole beside that where it was longer.
        await Assert.That(failed.Detail.Split("the fake client failed").Length - 1).IsEqualTo(1);

        failing.Printed = $"Two lines of it.\n{new string('x', 400)}, and its end.";

        var longer = await TestApps.ApplyAsync(TestApps.ClaudeCode, RegistrationIntent.Install, image, failing, logger);

        await Assert.That(longer.Error).EndsWith("xxx (cut).");
        await Assert.That(longer.Detail).Contains($" What Claude Code printed: {failing.Printed}");
    }

    /// <summary>
    /// The line a person can run by hand is RegisterAI's own, it stands only where a change failed,
    /// and an app that has no command for it gets none; the arguments an install was made with, the
    /// data root included, reach RegisterAI.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's point 6 of the design of 2026-12-26</b>: RegisterAI's <c>manual</c>, when a
    /// change failed and it is not null. <i>Corrected 2026-12-26 (previously
    /// <c>EveryLineAPersonRunsByHandCarriesTheArgumentsTheRegistrationWasGiven</c>, over the lines
    /// BrowserAI itself kept for its two clients since 2026-10-10, the texts review's #138 and
    /// #139)</i>: BrowserAI has no line of its own any more, so what is held is that it passes the
    /// arguments on and shows what comes back.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A write that did not hold, in every app, one with no command of its own among them.
        var failing = new FakeRegisterAi { Failing = { "claude-code", "codex", "deepseek-harness" } };
        var failed = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Install, image, failing, logger, commandArguments: arguments);

        await Assert.That(failed.For(TestApps.ClaudeCode).Manual).IsEqualTo($"claude mcp add browserai '--' '{server}'");
        await Assert.That(failed.For(TestApps.Codex).Manual).IsEqualTo($"codex mcp add browserai '--' '{server}'");
        await Assert.That(failed.For(TestApps.DeepSeek).Manual).IsNull();
        await Assert.That(failed.For(TestApps.Codex).Detail).EndsWith($"To do it by hand, run: codex mcp add browserai '--' '{server}'");
        await Assert.That(failed.For(TestApps.DeepSeek).Detail).DoesNotContain("by hand");

        // The arguments go to RegisterAI, which writes them and its line from them.
        await Assert.That(string.Join('|', failing.Calls.Single().SkipWhile(static argument => argument is not "--"))).IsEqualTo($"--|{server}|--mcp|--data-root|{DataRoot}");

        // Nothing failed: no line, though RegisterAI gives one with every change.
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
    /// An unregister that is not done offers the line that removes the entry, and never one
    /// that adds it; a run that says nothing about any app names the entry to take out; and an app
    /// that is not there is told to be nothing to remove BrowserAI from.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Round 2 of the texts review, 2026-10-10, the plain defect in the item the
    /// maintainer decides.</b> The dashboard's Unregister and the uninstall hook take this
    /// path, and every way it can fail ended with the line that registers BrowserAI: a
    /// person who followed it put back the entry they had asked to remove. Since 2026-12-26 the
    /// line is RegisterAI's, which gives the one that removes for a removal.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against the add line in each of the four.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A RegisterAI that gives no answer, and a pass that throws: no app is known, so the entry is named.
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
    /// RegisterAI's line to run by hand is offered only where it does what was asked and no more:
    /// the one that adds where the app has no entry after the change that failed, and the one that
    /// removes where one of ours is there or may be. Nothing is said of the entry that is not so.
    /// </summary>
    /// <param name="intent">What was asked.</param>
    /// <param name="state">What the app reads after the change that failed.</param>
    /// <param name="line">The line that is offered, or <see langword="null"/> for none.</param>
    /// <param name="says">What is said of the entry, or <see langword="null"/> for nothing.</param>
    /// <remarks>
    /// <b>Added 2026-12-27, for RegisterAI's own guide</b>: it gives the line with every change,
    /// whatever it found, and over an entry that is there the one that adds writes another, so what a
    /// person set in the old one is lost. Red against the registrar that passed the line on with every
    /// change that failed, in the three rows with no line, and against the sentences that said that
    /// the entry is missing where it stands and that the app may still point here where it is gone.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The answer to a change that failed, with what the app reads afterwards as this row has it.
        var answered = await tool.RunAsync(McpRegistrar.Arguments(asked is RegistrationIntent.Uninstall ? "unregister" : "register", apps: null, install.Path, replace: true, InstalledLayout.ServerIn(install.Path)), McpRegistrar.ToolBudget);
        var document = JsonNode.Parse(answered.Output)!;
        var result = document["results"]![0]!;

        await Assert.That(result["action"]!.GetValue<string>()).IsEqualTo("failed");
        await Assert.That(result["manual"]).IsNotNull();
        result["after"]!["state"] = state;

        var pass = await McpRegistrar.ApplyAsync(apps: null, asked, image, new FakeRegisterAi { Answer = answered with { Output = document.ToJsonString() } }, logger);
        var report = pass.For(TestApps.ClaudeCode);

        await Assert.That(report.Status).IsEqualTo(RegistrationStatus.Failed);
        await Assert.That(report.IsWhatWasAskedFor).IsFalse();

        // The report, its whole text, the log and the record, all four.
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
    /// The record holds RegisterAI's reason once: an advice whose text the error carries already is
    /// left out of it, and every other stays, the one about when the change is seen included.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-27, from RegisterAI's own guide</b>: a setting that could not be written is in
    /// both, in the same words. Red against the record that wrote every advice.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A document RegisterAI wrote whole before it exited is read whole while a process it
    /// left behind still holds its output open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The red of the gate at <c>a557aa0f</c> on 2026-10-10</b> (the hazard index):
    /// RegisterAI exited 0, its entry was written, and BrowserAI read no document, because
    /// both pipes were read to their end and kept only if they ended within
    /// <see cref="ProcessBounds.RegisterAiOutputDrain"/>. Each pipe is read on a thread of
    /// its own since that day, and what it read is kept. The stand-in is the suite's probe,
    /// which writes a document, starts a copy of itself that inherits the pipe and holds it
    /// for twice the drain bound, and exits.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against the reads as they were: <i>"it exited 0 and
    /// printed no document BrowserAI could read"</i>. The other way a document was lost, a
    /// test host too busy to run the reads' continuations, is held by construction and not
    /// by this arm: a thread of its own needs nothing from the thread pool.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADocumentRegisterAiWroteBeforeItExitedIsReadWhileAProcessItLeftHoldsItsOutput()
    {
        using var scratch = await ScratchDirectory.CreateAsync("registerai-lingering");

        var documentPath = Path.Combine(scratch.Path, "document.json");
        await File.WriteAllTextAsync(documentPath, """{"tool":"registerai","version":"1.0.0","schema":1,"verb":"status","exitCode":0,"error":null,"results":[]}""");

        var probe = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");
        var hold = (ProcessBounds.RegisterAiOutputDrain * 2).TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var run = await new RegisterAiTool(probe).RunAsync(["registerai-lingering", documentPath, hold], McpRegistrar.ToolBudget);

        await Assert.That(run.TimedOut).IsFalse();
        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(ToolDocuments.TryRead(run, out var document, out var problem)).IsTrue().Because(problem);
        await Assert.That(document!.Verb).IsEqualTo("status");
    }

    /// <summary>
    /// A RegisterAI that is missing, hangs, prints something else, speaks another schema, is older
    /// than the contract or does not understand its command line is a pass that says why once, that
    /// is never taken for one in which nothing is wrong, and never the install's failure.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The empty list is the danger, added 2026-12-26</b> (previously
    /// <c>ARegisterAiThatGivesNoAnswerFailsEveryClientAndNeverTheInstall</c>, over the two clients
    /// BrowserAI knew itself): with no list of its own BrowserAI has no app to report a failure on, so
    /// a pass with nothing in it has to carry the reason, in the outcome, in the record and in the log.
    /// </para>
    /// <para>
    /// <b>RegisterAI 0.4.0 wrote schema 1 as well</b>, with other keys: its document is refused by the
    /// key it lacks and by its version, and never read as an app with nothing registered.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// An image with no folder of its own gives a RegisterAI path that is not fully
    /// qualified, and such a path is refused before anything starts, so the tool is never
    /// looked for in a working directory, on PATH or beside the host running this code.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-03, when the ordinary gate found the fallback.</b>
    /// <c>UpdateTests.NoProductPathIsResolvedFromAppContextBaseDirectory</c> went red on
    /// <c>Beside</c> falling back to <c>AppContext.BaseDirectory</c>, which is inside
    /// <c>current\</c>. Red against that fallback, which gave a fully qualified path.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnImageWithNoFolderGivesARegisterAiThatIsRefusedBeforeItStarts()
    {
        string?[] images = [null, string.Empty, "BrowserAI.exe"];

        foreach (var image in images)
        {
            var tool = RegisterAiTool.Beside(image);

            await Assert.That(Path.IsPathFullyQualified(tool.Executable)).IsFalse().Because(tool.Executable);

            var run = await tool.RunAsync(VersionOnly, McpRegistrar.ToolBudget);

            await Assert.That(run.Failure).IsNotNull();
            await Assert.That(run.Failure!).Contains("is not there");
        }
    }

    /// <summary>
    /// A tool that throws is caught and reported; a path that is not an install is
    /// refused and the tool is never started.
    /// </summary>
    /// <returns>The assertion task.</returns>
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
    /// The state the page and the report show: one status run for every client's user scope,
    /// and each answer read as BrowserAI names its states.
    /// </summary>
    /// <remarks>
    /// <i>Previously <c>TheStateIsReadWithOneRunAndOneMorePerProject</c></i>: until 2026-12-25
    /// the read also asked about the project file at or above the working folder, one run per
    /// client that had one, which went with the setup in one project (235).
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
        await Assert.That(ClientState.From(codex, serverComposed: true).StatusSentence()).Contains("Codex was not found on this machine");
    }

    /// <summary>
    /// A RegisterAI that cannot be asked leaves no app to show, and the state says why in its place:
    /// an empty list is never no app and never all well.
    /// </summary>
    /// <remarks>
    /// <i>Corrected 2026-12-26 (previously
    /// <c>ARegisterAiThatCannotBeAskedLeavesEveryClientUnknownAndOffersNothing</c>)</i>: which apps
    /// there are is RegisterAI's answer, so without one there is no app to call unknown.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>
    /// Q350 a: the RegisterAI the payload carries writes the schema this build reads,
    /// with every key the reader takes out of a document, and a real status document
    /// reads.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's decision, verbatim: <i>"Q350 a"</i></b> -- a full row in the
    /// drift check and the review file, and one test that fails when the tool's output
    /// schema is not the expected one. A new RegisterAI that renames a key or a word
    /// carries a new schema number, and this is where that becomes a red build and not
    /// a registration that silently reads nothing.
    /// </para>
    /// <para>
    /// <b>The status run reads scratch configurations</b>, of every app RegisterAI knows. <i>Corrected
    /// 2026-12-26 (previously it named Claude Code alone)</i>: BrowserAI's own read names none.
    /// </para>
    /// <para>
    /// <i>Added 2026-12-21 by addition, the maintainer's 231 b:</i> the reader takes RegisterAI
    /// 0.4.0's <c>toolApproval</c>, its document's <c>version</c> and the action <c>updated</c>.
    /// Red with RegisterAI 0.3.0 in the payload: its status result has no <c>toolApproval</c>. <i>And
    /// 2026-12-26, for 1.0.0</i>: red with 0.4.0 in the payload, which publishes no <c>harness</c>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ThePayloadsRegisterAiWritesTheSchemaThisReaderReads()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var exe = RepositoryPayload.RegisterAi;

        await Assert.That(File.Exists(exe))
            .IsTrue()
            .Because($"the payload holds no '{exe}'. Run: pwsh -File build/Get-RegisterAi.ps1, or build/Build-Payload.ps1");

        using var scratch = await ScratchDirectory.CreateAsync("registerai-schema");

        // Every app's folder for each of the two starts, `describe` included since
        // 2026-12-25, although it reads no app.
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

        // The words the adapter matches on are the ones RegisterAI publishes.
        var actions = root.GetProperty("actions").EnumerateArray().Select(word => word.GetProperty("name").GetString()).ToList();
        var states = root.GetProperty("states").EnumerateArray().Select(word => word.GetProperty("name").GetString()).ToList();

        await Assert.That(string.Join(", ", ActionWords.Except(actions))).IsEmpty();
        await Assert.That(string.Join(", ", StateWords.Except(states))).IsEmpty();

        // And the advice it acts on, since 2026-12-25 and RegisterAI 1.0.0.
        var codes = root.GetProperty("advice").EnumerateArray().Select(word => word.GetProperty("name").GetString()).ToList();

        await Assert.That(string.Join(", ", AdviceCodes.All.Except(codes))).IsEmpty();

        // The apps it knows, as the runs with an app switched off read them, and the option those
        // runs pass: one of `register` alone, since 2026-12-27 (16 b).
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

        // One result per harness it publishes, each with the name it publishes: what BrowserAI shows.
        await Assert.That(string.Join(", ", document.Results.Select(static result => $"{result.App.Key} {result.App.DisplayName}")))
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

    /// <summary>Runs the payload's tool once, with no window, reading both pipes as UTF-8.</summary>
    private static async Task<ToolRun> RunAsync(string exe, string[] arguments, Dictionary<string, string> environment)
    {
        // Through the product's launcher since 2026-10-11, decision 54, its input closed
        // at once as before, and both pipes read as UTF-8.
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
